// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text.Json.Serialization.Metadata;
using XenoAtom.JsonRpc.Generated;

namespace XenoAtom.JsonRpc;

/// <summary>
/// A stream of a service that the other side reads. It produces values only while a call asks for them.
/// </summary>
/// <remarks>
/// One owner at a time uses the enumerator: the first call, a <c>$/enumerator/next</c>, or the end. So the enumerator is never disposed while its <c>MoveNextAsync</c> runs, and only once.
/// </remarks>
internal abstract class ServedStream(JsonRpcConnection connection, JsonRpcMethodInfo method, CancellationTokenSource source)
{
    private readonly Lock _gate = new();

    // The first call is the first owner.
    private bool _hasOwner = true;
    private bool _isEnding;
    private JsonRpcCall? _next;

    /// <summary>Gets the method that returned the stream.</summary>
    internal JsonRpcMethodInfo Method { get; } = method;

    /// <summary>Gets the number that the other side uses for the stream.</summary>
    internal long Token { get; } = connection.CreateToken();

    /// <summary>Whether the stream does not count anymore for <see cref="JsonRpcOptions.MaxStreams"/>. The connection sets it under its lock.</summary>
    internal bool IsPlaceFree;

    protected JsonRpcConnection Connection { get; } = connection;

    protected bool IsOnContext => Connection.IsOnContext;

    /// <summary>Answers the call that opened the stream, with the values that are there at once.</summary>
    internal void Start(JsonRpcCall call) => Answer(call, isFirst: true);

    /// <summary>Answers a <c>$/enumerator/next</c> as soon as there is a value.</summary>
    internal void Next(JsonRpcCall call)
    {
        JsonRpcException? error = null;
        lock (_gate)
        {
            if (_isEnding) error = CreateUnknown();
            else if (_hasOwner) error = new JsonRpcException(JsonRpcErrorCodes.InvalidRequest, "The stream is already asked for its next values");
            else
            {
                _hasOwner = true;
                _next = call;
            }
        }

        if (error is not null)
        {
            call.Fail(error);
            return;
        }

        call.Stream = this;
        if (HasValue) Answer(call, isFirst: false);
        else _ = WaitAsync(call);
    }

    internal static JsonRpcException CreateUnknown() => new(JsonRpcErrorCodes.UnknownStream, "Unknown stream");

    /// <summary>Ends the stream because nobody reads it anymore. The enumerator is disposed when its <c>MoveNextAsync</c> has ended.</summary>
    internal void End()
    {
        Connection.FreePlace(this);
        JsonRpcCall? next;
        bool isOwner;
        lock (_gate)
        {
            next = _next;
            isOwner = !_isEnding && !_hasOwner;
            _isEnding = true;
            if (isOwner) _hasOwner = true;
        }

        next?.AnswerCancelled();
        Connection.Cancel(source, Method);
        if (!isOwner) return;

        // This can be any thread, for example the one that closes the connection.
        var context = Connection.Options.Context;
        if (context is not null && SynchronizationContext.Current != context)
        {
            try
            {
                context.Post(static state => _ = ((ServedStream)state!).EndAsync(null, null, null), this);
                return;
            }
            catch (Exception)
            {
                // The context is dead.
            }
        }
        _ = EndAsync(null, null, null);
    }

    /// <summary>Gets whether there is a value that was not sent, because it did not fit into the last answer.</summary>
    protected abstract bool HasValue { get; }

    /// <summary>Gets whether a <c>MoveNextAsync</c> was started whose result is not known.</summary>
    protected abstract bool IsMoving { get; }

    /// <summary>Waits for the <c>MoveNextAsync</c> that runs, or for a new one after an answer that was full.</summary>
    /// <returns>Whether there is a value.</returns>
    protected abstract ValueTask<bool> WaitForValueAsync();

    /// <summary>Writes an answer with the values that are there at once.</summary>
    /// <returns>Whether these were the last ones.</returns>
    protected abstract bool Write(JsonRpcCall call, bool isFirst, out MessageBuffer answer);

    /// <summary>Disposes the enumerator, and the attachments of a value that was not sent.</summary>
    protected abstract ValueTask DisposeEnumeratorAsync();

    private async Task WaitAsync(JsonRpcCall call)
    {
        bool hasValue;
        try
        {
            hasValue = await WaitForValueAsync().ConfigureAwait(IsOnContext);
        }
        catch (Exception exception)
        {
            await EndAsync(call, null, exception).ConfigureAwait(false);
            return;
        }

        if (hasValue) Answer(call, isFirst: false);
        else await EndAsync(call, MessageWriter.WriteNoValues(call.Id), null).ConfigureAwait(false);
    }

    private void Answer(JsonRpcCall call, bool isFirst)
    {
        // It can have been stopped while its MoveNextAsync ran. Then no other one starts.
        bool isStopped;
        lock (_gate) isStopped = _isEnding;
        if (isStopped)
        {
            _ = EndAsync(call, null, null);
            return;
        }

        MessageBuffer answer;
        try
        {
            if (Write(call, isFirst, out answer))
            {
                _ = EndAsync(call, answer, null);
                return;
            }
        }
        catch (Exception exception)
        {
            _ = EndAsync(call, null, exception);
            return;
        }

        // Before the answer is sent, because the other side can ask for the next values at once.
        var isOpen = !isFirst || Connection.TryOpen(this);
        lock (_gate)
        {
            isOpen &= !_isEnding;
            if (isOpen)
            {
                _hasOwner = false;
                _next = null;
            }
        }

        if (!isOpen)
        {
            answer.Release();
            _ = EndAsync(call, null, null);
        }
        else if (!call.TryComplete(answer))
        {
            // It was cancelled meanwhile, so the other side does not learn of the stream or lost these values.
            End();
        }
    }

    /// <summary>Disposes the enumerator, forgets the stream and answers the call. Only the owner does this, and it stays the owner.</summary>
    /// <param name="call">The call that waits, or <see langword="null"/>.</param>
    /// <param name="answer">The last values, or <see langword="null"/>.</param>
    /// <param name="exception">The error. Without it and without an answer the call was cancelled.</param>
    private async Task EndAsync(JsonRpcCall? call, MessageBuffer? answer, Exception? exception)
    {
        lock (_gate)
        {
            _isEnding = true;
            _next = null;
        }

        // For the code of the service. It is restored when this method returns.
        JsonRpcConnection.SetCurrent(Connection);
        try
        {
            if (IsMoving) await WaitForValueAsync().ConfigureAwait(IsOnContext);
        }
        catch (Exception late)
        {
            ReportFailure(late);
        }

        try
        {
            await DisposeEnumeratorAsync().ConfigureAwait(IsOnContext);
        }
        catch (Exception late)
        {
            ReportFailure(late);
        }

        // Before the answer, so that the other side can open its next stream at once.
        Connection.Forget(this);
        if (call is null) return;
        if (answer is { } values) call.TryComplete(values);
        else call.Fail(exception ?? new OperationCanceledException());
    }

    /// <summary>Tells the application about an unexpected exception that the other side does not get.</summary>
    private void ReportFailure(Exception exception)
    {
        if (exception is not (OperationCanceledException or JsonRpcException { IsFromClient: false })) Connection.ReportFailure(Method, exception);
    }
}

/// <summary>A stream with values of the type <typeparamref name="T"/>.</summary>
internal sealed class ServedStream<T>(JsonRpcConnection connection, JsonRpcMethodInfo method, CancellationTokenSource source, IAsyncEnumerator<T> enumerator, JsonTypeInfo<T> type)
    : ServedStream(connection, method, source)
{
    /// <summary>The largest number of values in one answer.</summary>
    private const int MaxValues = 64;

    /// <summary>The largest size of the values in one answer. A single value can be larger.</summary>
    private const int MaxValueBytes = 32 * 1024;

    // Only the owner uses these.
    private ValueTask<bool> _moving;
    private bool _isMoving;

    /// <summary>Whether <c>Current</c> is a value that was not sent.</summary>
    private bool _hasValue;

    protected override bool HasValue => _hasValue;

    protected override bool IsMoving => _isMoving;

    protected override async ValueTask<bool> WaitForValueAsync()
    {
        if (!_isMoving) Move();
        try
        {
            _hasValue = await _moving.ConfigureAwait(IsOnContext);
            return _hasValue;
        }
        finally
        {
            _isMoving = false;
        }
    }

    protected override ValueTask DisposeEnumeratorAsync()
    {
        try
        {
            if (_hasValue && Connection.CreateAttachments(Method) is { } attachments)
            {
                // Only the JSON tells which attachments the value has.
                try
                {
                    MessageWriter.WriteResult(default, enumerator.Current, type, attachments).Release();
                }
                finally
                {
                    attachments.Release();
                }
            }
        }
        catch (Exception exception)
        {
            Connection.ReportFailure(Method, exception);
        }
        return enumerator.DisposeAsync();
    }

    protected override bool Write(JsonRpcCall call, bool isFirst, out MessageBuffer answer)
    {
        var writer = MessageWriter.BeginValues(call.Id, isFirst ? Token : null, Connection.CreateAttachments(Method));
        try
        {
            var start = writer.Length;
            var count = 0;
            var isLast = false;
            while (true)
            {
                if (!_hasValue)
                {
                    if (count == MaxValues || writer.Length - start >= MaxValueBytes || !TryMove(canThrow: count == 0)) break;
                    if (!_hasValue)
                    {
                        isLast = true;
                        break;
                    }
                }

                var length = writer.Length;
                var attachmentCount = writer.AttachmentCount;
                try
                {
                    WriteValue(writer, count == 0);
                }
                catch (Exception) when (count > 0)
                {
                    // The values before it are sent. The next answer has the error.
                    writer.Truncate(length, attachmentCount);
                    break;
                }

                if (count > 0 && writer.Length - start > MaxValueBytes)
                {
                    writer.Truncate(length, attachmentCount);
                    break;
                }
                _hasValue = false;
                count++;
            }

            answer = writer.EndValues(isFirst, isLast);
            return isLast;
        }
        catch (Exception)
        {
            // This disposes the attachments of the value.
            _hasValue = false;
            writer.Drop();
            throw;
        }
    }

    /// <summary>Goes to the next value when it is there at once.</summary>
    /// <param name="canThrow">Whether an exception is thrown. Otherwise it is kept for the next answer.</param>
    /// <returns><see langword="false"/> when nothing is known yet.</returns>
    private bool TryMove(bool canThrow)
    {
        if (!_isMoving) Move();
        if (!_moving.IsCompleted || (!_moving.IsCompletedSuccessfully && !canThrow)) return false;
        _isMoving = false;
        _hasValue = _moving.GetAwaiter().GetResult();
        return true;
    }

    private void Move()
    {
        try
        {
            _moving = enumerator.MoveNextAsync();
        }
        catch (Exception exception)
        {
            _moving = ValueTask.FromException<bool>(exception);
        }
        _isMoving = true;
    }

    private void WriteValue(MessageWriter writer, bool isFirst)
    {
        var value = enumerator.Current;
        if (value is null && !Method.HasNullableResult) throw new InvalidOperationException($"The service returned a null value for {Method.Name}, whose values cannot be null.");
        writer.AppendValue(value, type, isFirst);
        if (writer.Length + MessageWriter.MaxValuesTail > Connection.Options.MaxMessageBytes)
        {
            throw new JsonRpcException(JsonRpcErrorCodes.Exhausted, $"A value of {Method.Name} is larger than {nameof(JsonRpcOptions.MaxMessageBytes)}");
        }
        if (writer.AttachmentCount > 0 && writer.AttachmentCount > Connection.GetMaxAttachments(Method))
        {
            throw new JsonRpcException(JsonRpcErrorCodes.Exhausted, $"A value of {Method.Name} has more attachments than its contract or its transport allows");
        }
    }
}
