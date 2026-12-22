// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace XenoAtom.JsonRpc.Generated;

/// <summary>
/// For generated code: a call that a service received. The generated code reads the parameters with <see cref="NextParameter"/> until it returns <see langword="false"/>, calls the service, and gives its task to one of the <c>Return</c> methods.
/// </summary>
public sealed class JsonRpcCall
{
    private readonly JsonRpcConnection _connection;

    // It is not used again for another call and not disposed, because the service can keep its token.
    private readonly CancellationTokenSource _source = new();
    private readonly RequestId _id;
    private Activity? _activity;
    private int _isAnswered;
    private int _position;
    private bool _areParametersRead;
    private bool _hasReturned;

    internal JsonRpcCall(JsonRpcConnection connection, JsonRpcMethodInfo method, bool hasId, in RequestId id)
    {
        _connection = connection;
        _id = id;
        Method = method;
        HasId = hasId;
    }

    /// <summary>Gets the token for the method of the service. It is cancelled when the caller cancels the call and when the connection ends.</summary>
    public CancellationToken CancellationToken => _source.Token;

    internal JsonRpcMethodInfo Method { get; }

    /// <summary>Gets whether the caller waits for an answer.</summary>
    internal bool HasId { get; }

    internal RequestId Id => _id;

    // The connection keeps the calls that run in a list, under its lock.
    internal JsonRpcCall? Next;
    internal JsonRpcCall? Previous;

    /// <summary>
    /// Goes to the value of the next parameter, by name or by position.
    /// </summary>
    /// <param name="json">The reader. Before the first call it is before the first token of the parameters, later on the last token of a value.</param>
    /// <param name="seen">The parameters that were read, 0 before the first call.</param>
    /// <param name="index">The position of the parameter in the method.</param>
    /// <returns><see langword="false"/> after the last parameter. All those that are not optional were there.</returns>
    /// <exception cref="JsonException">A parameter is unknown, there twice or missing.</exception>
    public bool NextParameter(ref Utf8JsonReader json, ref uint seen, out int index)
    {
        var names = Method.ParametersUtf8;
        if (json.TokenType == JsonTokenType.None)
        {
            json.Read();
            if (json.TokenType is not (JsonTokenType.StartObject or JsonTokenType.StartArray)) throw new ParameterException("The parameters are not an object or an array");
        }

        json.Read();
        switch (json.TokenType)
        {
            case JsonTokenType.EndObject or JsonTokenType.EndArray when json.CurrentDepth == 0:
                var all = names.Length == 32 ? uint.MaxValue : (1u << names.Length) - 1;
                var missing = all & ~seen & ~Method.OptionalParameters;
                if (missing != 0) throw new ParameterException($"The parameter '{Method.Parameters[BitOperations.TrailingZeroCount(missing)]}' is missing");
                _areParametersRead = true;
                index = -1;
                return false;
            case JsonTokenType.PropertyName:
                index = FindParameter(ref json, names);
                if ((seen & (1u << index)) != 0) throw new ParameterException($"The parameter '{Method.Parameters[index]}' is there twice");
                json.Read();
                break;
            default:
                index = _position;
                if (index >= names.Length) throw new ParameterException("There are too many parameters");
                break;
        }

        seen |= 1u << index;
        _position = index + 1;
        return true;
    }

    /// <summary>Answers without a result when the task ends.</summary>
    /// <param name="task">The task of the service.</param>
    public void Return(Task task)
    {
        ArgumentNullException.ThrowIfNull(task);
        _hasReturned = true;
        if (task.IsCompletedSuccessfully) Complete();
        else _ = WaitAsync(task);
    }

    /// <summary>Answers without a result when the task ends.</summary>
    /// <param name="task">The task of the service.</param>
    public void Return(ValueTask task)
    {
        _hasReturned = true;
        if (task.IsCompletedSuccessfully)
        {
            // It can have a source, which is used again after this.
            task.GetAwaiter().GetResult();
            Complete();
        }
        else
        {
            _ = WaitAsync(task);
        }
    }

    /// <summary>Answers with the result of the task.</summary>
    /// <typeparam name="T">The type of the result.</typeparam>
    /// <param name="task">The task of the service.</param>
    /// <param name="type">Writes the result, from <see cref="JsonRpcTypes.ForAnswers"/>.</param>
    public void Return<T>(Task<T> task, JsonTypeInfo<T> type)
    {
        ArgumentNullException.ThrowIfNull(task);
        Return(new ValueTask<T>(task), type);
    }

    /// <summary>Answers with the result of the task.</summary>
    /// <typeparam name="T">The type of the result.</typeparam>
    /// <param name="task">The task of the service.</param>
    /// <param name="type">Writes the result, from <see cref="JsonRpcTypes.ForAnswers"/>.</param>
    public void Return<T>(ValueTask<T> task, JsonTypeInfo<T> type)
    {
        ArgumentNullException.ThrowIfNull(type);
        _hasReturned = true;
        if (task.IsCompletedSuccessfully) Complete(task.Result, type);
        else _ = WaitAsync(task, type);
    }

    /// <summary>Answers with the values of a stream, as the caller asks for them.</summary>
    /// <typeparam name="T">The type of a value.</typeparam>
    /// <param name="values">The stream of the service.</param>
    /// <param name="type">Writes a value, from <see cref="JsonRpcTypes.ForAnswers"/>.</param>
    public void Return<T>(IAsyncEnumerable<T> values, JsonTypeInfo<T> type) => throw new NotImplementedException();

    /// <summary>Reads the parameters and calls the method of the service. It never throws.</summary>
    internal void Invoke(ServedMethod method, ReadOnlySpan<byte> parameters, Activity? activity)
    {
        _activity = activity;
        try
        {
            var reader = ErrorReader.CreateReader(parameters.IsEmpty ? "{}"u8 : parameters);
            method.Invoke(ref reader, this);
            if (!_hasReturned) throw new InvalidOperationException($"The generated code of {Method.Name} returned no task.");
        }
        catch (ParameterException exception) when (!_areParametersRead)
        {
            Fail(new JsonRpcException(JsonRpcErrorCodes.InvalidParams, exception.Message, exception));
        }
        catch (Exception exception) when (!_areParametersRead && exception is JsonException or FormatException or InvalidOperationException or OverflowException or NotSupportedException)
        {
            // System.Text.Json throws NotSupportedException for an abstract type without "$type". The text of the exception can name types of the service, so it stays here.
            var name = _position > 0 ? $"The parameter '{Method.Parameters[_position - 1]}' has a wrong value" : "The parameters are not valid";
            Fail(new JsonRpcException(JsonRpcErrorCodes.InvalidParams, name, exception));
        }
        catch (Exception exception) when (!_hasReturned)
        {
            Fail(exception);
        }
    }

    /// <summary>Answers with an error, unless the call was already answered. The method has ended, or it never started.</summary>
    internal void Fail(Exception exception)
    {
        var error = exception switch
        {
            OperationCanceledException => new JsonRpcException(JsonRpcErrorCodes.Cancelled, "Cancelled"),
            JsonRpcException { IsFromClient: false } known => known,
            _ => new JsonRpcException(JsonRpcErrorCodes.InternalError, "Internal error", exception) { Reference = _connection.ReportFailure(Method, exception) },
        };

        if (HasId)
        {
            End(error, TryAnswer() ? _connection.WriteError(_id, error) : null);
        }
        else
        {
            // Nobody else would learn of it.
            if (error.Reference is null && error.Code != JsonRpcErrorCodes.Cancelled) _connection.ReportFailure(Method, exception);
            End(error, null);
        }
    }

    /// <summary>Answers that the call was cancelled, then cancels the method, which can still run.</summary>
    internal void Cancel()
    {
        if (TryAnswer()) _connection.Post(_connection.WriteError(_id, new JsonRpcException(JsonRpcErrorCodes.Cancelled, "Cancelled")));
        CancelToken();
    }

    internal void CancelToken()
    {
        try
        {
            _source.Cancel();
        }
        catch (Exception exception)
        {
            // From a callback of the service.
            _connection.ReportFailure(Method, exception);
        }
    }

    private void Complete()
    {
        End(null, HasId && TryAnswer() ? MessageWriter.WriteResult(_id) : null);
    }

    private void Complete<T>(T result, JsonTypeInfo<T> type)
    {
        if (!HasId || Volatile.Read(ref _isAnswered) != 0)
        {
            End(null, null);
            return;
        }

        MessageBuffer answer;
        try
        {
            if (result is null && !Method.HasNullableResult) throw new InvalidOperationException($"The service returned null for {Method.Name}, whose result cannot be null.");
            answer = MessageWriter.WriteResult(_id, result, type);
        }
        catch (Exception exception)
        {
            Fail(exception);
            return;
        }

        if (answer.Length > _connection.Options.MaxMessageBytes)
        {
            answer.Release();
            Fail(new JsonRpcException(JsonRpcErrorCodes.Exhausted, $"The result of {Method.Name} is larger than {nameof(JsonRpcOptions.MaxMessageBytes)}"));
        }
        else if (TryAnswer())
        {
            End(null, answer);
        }
        else
        {
            answer.Release();
            End(null, null);
        }
    }

    private async Task WaitAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Fail(exception);
            return;
        }
        Complete();
    }

    private async Task WaitAsync(ValueTask task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Fail(exception);
            return;
        }
        Complete();
    }

    private async Task WaitAsync<T>(ValueTask<T> task, JsonTypeInfo<T> type)
    {
        T result;
        try
        {
            result = await task.ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Fail(exception);
            return;
        }
        Complete(result, type);
    }

    /// <summary>Claims the right to answer, so that the caller gets exactly one answer.</summary>
    private bool TryAnswer() => Interlocked.Exchange(ref _isAnswered, 1) == 0;

    private void End(JsonRpcException? error, MessageBuffer? answer)
    {
        if (_activity is not null) Tracing.Stop(_activity, error);
        _connection.EndServiceCall(this, answer);
    }

    private int FindParameter(ref Utf8JsonReader json, byte[][] names)
    {
        // Our clients write them in their order.
        var next = _position;
        if ((uint)next < (uint)names.Length && Utf8Text.EqualsText(ref json, names[next])) return next;
        for (var i = 0; i < names.Length; i++)
        {
            if (Utf8Text.EqualsText(ref json, names[i])) return i;
        }

        var name = Utf8Text.GetText(ref json);
        throw new ParameterException(name is { Length: <= 64 } ? $"The parameter '{name}' is unknown" : "A parameter is unknown");
    }

    /// <summary>An error of a parameter whose message the caller can read.</summary>
    private sealed class ParameterException(string message) : JsonException(message);
}
