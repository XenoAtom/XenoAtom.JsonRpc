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

    // The CancellationTokenSource of the method, later the ServedStream that has taken it over. The source is not used again for another call and not disposed, because the service can keep its token.
    private object? _running;
    private readonly RequestId _id;
    private Activity? _activity;
    private bool _isAnswered;
    private byte _position;
    private bool _areParametersRead;
    private bool _hasReturned;

    /// <summary>Whether the call has returned an object, whose connection exists.</summary>
    internal bool HasObject;

    internal JsonRpcCall(JsonRpcConnection connection, JsonRpcMethodInfo method, bool hasId, in RequestId id, GroupAnswer? group)
    {
        _connection = connection;
        Group = group;
        _id = id;
        Method = method;
        HasId = hasId;
        IsForStream = method == EnumeratorMethods.Next || method == EnumeratorMethods.Abort;
        if (!IsForStream) _running = new CancellationTokenSource();
    }

    /// <summary>Gets the token for the method of the service. It is cancelled when the caller cancels the call and when the connection ends.</summary>
    public CancellationToken CancellationToken => _running is CancellationTokenSource source ? source.Token : default;

    internal JsonRpcMethodInfo Method { get; }

    /// <summary>Gets whether the caller waits for an answer.</summary>
    internal bool HasId { get; }

    internal RequestId Id => _id;

    /// <summary>Gets where the answer goes when the call is a part of a group, otherwise <see langword="null"/>.</summary>
    internal GroupAnswer? Group { get; }

    /// <summary>Gets whether this is one of <see cref="EnumeratorMethods"/>, and not a method of a contract.</summary>
    internal bool IsForStream { get; }

    /// <summary>Gets or sets the stream that the call opens or reads.</summary>
    internal ServedStream? Stream
    {
        get => _running as ServedStream;
        set => _running = value;
    }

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

                // The service can call other ones, whose messages have no part in these attachments.
                if (Method.MaxAttachments > 0) JsonRpcAttachments.SetReceived(null);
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
        _position = (byte)(index + 1);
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
    public void Return<T>(IAsyncEnumerable<T> values, JsonTypeInfo<T> type)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(type);
        if (!HasId) throw new JsonRpcException(JsonRpcErrorCodes.InvalidRequest, "A call for a stream needs an id");
        var enumerator = values.GetAsyncEnumerator(CancellationToken);
        _hasReturned = true;
        var stream = new ServedStream<T>(_connection, Method, (CancellationTokenSource)_running!, enumerator, type);
        Stream = stream;
        stream.Start(this);
    }

    /// <summary>Answers with an object, which gets a connection of its own.</summary>
    /// <typeparam name="T">The interface of the object.</typeparam>
    /// <param name="task">The task of the service. Its result can be <see langword="null"/> when the method has <see cref="JsonRpcMethodFlags.NullableResult"/>.</param>
    /// <param name="type">The methods of the object.</param>
    public void ReturnObject<T>(Task<T> task, JsonRpcContractInfo<T> type) where T : class, IAsyncDisposable
    {
        ArgumentNullException.ThrowIfNull(task);
        ReturnObject(new ValueTask<T>(task), type);
    }

    /// <summary>Answers with an object, which gets a connection of its own.</summary>
    /// <typeparam name="T">The interface of the object.</typeparam>
    /// <param name="task">The task of the service. Its result can be <see langword="null"/> when the method has <see cref="JsonRpcMethodFlags.NullableResult"/>.</param>
    /// <param name="type">The methods of the object.</param>
    public void ReturnObject<T>(ValueTask<T> task, JsonRpcContractInfo<T> type) where T : class, IAsyncDisposable
    {
        ArgumentNullException.ThrowIfNull(type);
        _hasReturned = true;
        _ = WaitForObjectAsync(task, type);
    }

    /// <summary>Answers <c>$/enumerator/next</c>.</summary>
    internal void ReturnNext(long token)
    {
        _hasReturned = true;
        var stream = _connection.FindStream(token);
        if (!HasId) Fail(new JsonRpcException(JsonRpcErrorCodes.InvalidRequest, "A call for the next values needs an id"));
        else if (stream is null) Fail(ServedStream.CreateUnknown());
        else stream.Next(this);
    }

    /// <summary>Answers <c>$/enumerator/abort</c>. A stream that is not known has ended while this message was on its way.</summary>
    internal void ReturnAbort(long token)
    {
        _hasReturned = true;
        _connection.FindStream(token)?.End();
        Complete();
    }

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
            JsonRpcAttachments.Received?.DisposeTaken();
            Fail(new JsonRpcException(JsonRpcErrorCodes.InvalidParams, exception.Message, exception));
        }
        catch (Exception exception) when (!_areParametersRead && exception is JsonException or FormatException or InvalidOperationException or OverflowException or NotSupportedException)
        {
            JsonRpcAttachments.Received?.DisposeTaken();

            // System.Text.Json throws NotSupportedException for an abstract type without "$type". The text of the exception can name types of the service, so it stays here.
            var name = _position > 0 ? $"The parameter '{Method.Parameters[_position - 1]}' has a wrong value" : "The parameters are not valid";
            Fail(new JsonRpcException(JsonRpcErrorCodes.InvalidParams, name, exception));
        }
        catch (Exception exception) when (!_hasReturned)
        {
            if (!_areParametersRead) JsonRpcAttachments.Received?.DisposeTaken();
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
            _ => new JsonRpcException(JsonRpcErrorCodes.InternalError, "Internal error", exception) { Reference = _connection.ReportFailure(Stream?.Method ?? Method, exception) },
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
        AnswerCancelled();
        CancelToken();
    }

    /// <summary>Answers that the call was cancelled, unless it was already answered. The method can still run.</summary>
    internal void AnswerCancelled()
    {
        if (TryAnswer()) _connection.PostError(_id, new JsonRpcException(JsonRpcErrorCodes.Cancelled, "Cancelled"), Group);
    }

    internal void CancelToken()
    {
        switch (Volatile.Read(ref _running))
        {
            case CancellationTokenSource source: _connection.Cancel(source, Method); break;
            case ServedStream stream: stream.End(); break;
        }
    }

    /// <summary>Answers and ends the call.</summary>
    /// <returns><see langword="false"/> when the call was already answered.</returns>
    internal bool TryComplete(MessageBuffer answer)
    {
        if (TryAnswer())
        {
            End(null, answer);
            return true;
        }
        answer.Release();
        End(null, null);
        return false;
    }

    private void Complete()
    {
        End(null, HasId && TryAnswer() ? MessageWriter.WriteResult(_id) : null);
    }

    private void Complete<T>(T result, JsonTypeInfo<T> type)
    {
        // Only the JSON tells which attachments a result has, so it is also written when nobody gets it. TryComplete disposes them then.
        if ((!HasId || Volatile.Read(ref _isAnswered)) && Method.MaxAttachments == 0)
        {
            End(null, null);
            return;
        }

        var attachments = _connection.CreateAttachments(Method);
        MessageBuffer answer;
        try
        {
            if (result is null && !Method.HasNullableResult) throw new InvalidOperationException($"The service returned null for {Method.Name}, whose result cannot be null.");
            answer = MessageWriter.WriteResult(_id, result, type, attachments);
        }
        catch (Exception exception)
        {
            attachments?.Release();
            Fail(exception);
            return;
        }

        if (!HasId)
        {
            answer.Release();
            End(null, null);
        }
        else if (answer.Length > _connection.Options.MaxMessageBytes)
        {
            answer.Release();
            Fail(new JsonRpcException(JsonRpcErrorCodes.Exhausted, $"The result of {Method.Name} is larger than {nameof(JsonRpcOptions.MaxMessageBytes)}"));
        }
        else if (answer.Attachments is { } results && results.Count > _connection.GetMaxAttachments(Method))
        {
            answer.Release();
            Fail(new JsonRpcException(JsonRpcErrorCodes.Exhausted, $"The result of {Method.Name} has more attachments than its contract or its transport allows"));
        }
        else
        {
            TryComplete(answer);
        }
    }

    private async Task WaitAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(_connection.IsOnContext);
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
            await task.ConfigureAwait(_connection.IsOnContext);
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
            result = await task.ConfigureAwait(_connection.IsOnContext);
        }
        catch (Exception exception)
        {
            Fail(exception);
            return;
        }
        Complete(result, type);
    }

    private async Task WaitForObjectAsync<T>(ValueTask<T> task, JsonRpcContractInfo<T> type) where T : class, IAsyncDisposable
    {
        T? instance = null;
        JsonRpcConnection? connection = null;
        IDisposable? forPeer = null;
        Exception? failure = null;
        try
        {
            instance = await task.ConfigureAwait(_connection.IsOnContext);
            if (instance is null)
            {
                if (!Method.HasNullableResult) throw new InvalidOperationException($"The service returned null for {Method.Name}, whose result cannot be null.");
            }
            else if (HasId && !Volatile.Read(ref _isAnswered) && !_connection.HasEnded)
            {
                connection = _connection.ServeObject(type, instance, out forPeer);
            }
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        if (connection is not null)
        {
            HasObject = true;
            var attachments = new MessageAttachments(_connection);
            attachments.Add(forPeer!);

            // When the call was cancelled at this moment, nobody opens the other end. The connection disposes the object in each case.
            if (!TryComplete(MessageWriter.WriteObject(_id, attachments))) _ = connection.CloseAsync();
            return;
        }

        // Nobody gets the object. The call ends after it, so that the connection waits for both.
        if (instance is not null) await _connection.DisposeInstanceAsync(instance).ConfigureAwait(_connection.IsOnContext);
        if (failure is not null) Fail(failure);
        else Complete();
    }

    /// <summary>Claims the right to answer, so that the caller gets exactly one answer.</summary>
    private bool TryAnswer() => !Interlocked.Exchange(ref _isAnswered, true);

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
