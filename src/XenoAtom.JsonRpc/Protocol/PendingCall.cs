// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace XenoAtom.JsonRpc;

/// <summary>
/// A call of a client that has not ended. <see cref="TryEnd"/> decides who ends it: its answer, its cancellation, its deadline or the end of its connection. Only the winner sets the task.
/// </summary>
internal abstract class PendingCall(IJsonRpcConnectionProvider provider, JsonRpcMethodInfo method, MessageBuffer message, CancellationToken cancellationToken)
{
    // The buffer goes back to the pool when it was sent and the call has ended, whichever comes last.
    private const int BufferInUse = 0;
    private const int BufferSent = 1;
    private const int BufferEnded = 2;
    private const int BufferNotPooled = 3;

    private int _bufferState;
    private int _hasEnded;
    private bool _hasMoved;
    private bool _mayHaveRun;
    private bool _isTraced;
    private TimeSpan _remaining = TimeSpan.MinValue;
    private CancellationTokenRegistration _registration;

    internal JsonRpcMethodInfo Method { get; } = method;

    internal bool HasEnded => Volatile.Read(ref _hasEnded) != 0;

    /// <summary>Gets whether the call counts for <see cref="JsonRpcOptions.MaxCalls"/>. Waiting for the next values of a stream does not, because the stream can be idle for ever.</summary>
    internal bool IsCounted { get; } = !method.IsOneWay && method != EnumeratorMethods.Next;

    /// <summary>Gets whether the other side answered with an error.</summary>
    internal bool HasErrorAnswer { get; private set; }

    /// <summary>Gets or sets whether the call cannot change its connection anymore.</summary>
    internal bool HasMoved { get => _hasMoved; init => _hasMoved = value; }

    /// <summary>Gets whether the call waits on a connection whose send has failed, when there is no other connection.</summary>
    internal bool CanWait { get; init; } = true;

    /// <summary>Sets whether the method can have run before this call.</summary>
    internal bool MayHaveRun { init => _mayHaveRun = value; }

    /// <summary>Gets how many attachments the answer can have.</summary>
    internal virtual int MaxAttachments => Method.MaxAttachments;

    /// <summary>Gets the name of the method for exceptions.</summary>
    protected virtual string Name => Method.Name;

    internal bool CanBeCancelled => cancellationToken.CanBeCanceled;

    /// <summary>Gets the message. The connection adds the id.</summary>
    internal MessageBuffer Message { get; private set; } = message;

    /// <summary>Gets how long the call can still take after it has left a connection, or <see langword="null"/> before.</summary>
    internal TimeSpan? Remaining => _remaining == TimeSpan.MinValue ? null : _remaining;

    // The connection sets these members under its lock.

    /// <summary>The connection of the call.</summary>
    internal JsonRpcConnection? Connection;

    /// <summary>The id in the connection. A one-way call also has one, but does not send it.</summary>
    internal long Id;

    /// <summary>When the deadline is, as a timestamp of the connection.</summary>
    internal long Due;

    /// <summary>Whether the message was given to the transport.</summary>
    internal bool IsSent;

    /// <summary>Lets a call that has to wait keep only the memory that its message needs. Under the lock, and before the call has a connection: only a cancellation can read the message at the same time, and only its attachments, which stay.</summary>
    internal void FitMessage() => Message = Message.FitCall();

    /// <summary>Sends the call. When this is not possible, the task fails.</summary>
    internal void Start()
    {
        // Nobody else knows the call yet, so only the cancellation can end it before the field is set, and it does not need the field.
        if (cancellationToken.CanBeCanceled) _registration = cancellationToken.UnsafeRegister(static state => ((PendingCall)state!).Cancel(), this);

        // The other answers of a group would wait for the next value of a stream.
        if (OpenGroup.Current is not { } group || Method == EnumeratorMethods.Next || !TryJoin(group)) Send();
    }

    /// <summary>Sends a call of a group that could not be added with the other ones, because the connection has ended. It goes to the next one, or waits as any other call.</summary>
    internal void SendAlone() => Send();

    /// <summary>Gives the message of a call back that ended before it was sent.</summary>
    /// <returns><see langword="false"/> when the call has not ended.</returns>
    internal bool TryDrop()
    {
        if (!HasEnded) return false;
        OnMessageSent(Message);
        return true;
    }

    /// <summary>Claims the right to end the call.</summary>
    /// <returns><see langword="false"/> when it has already ended.</returns>
    internal bool TryEnd()
    {
        if (Interlocked.CompareExchange(ref _hasEnded, 1, 0) != 0) return false;

        // Dispose would wait for a callback that runs.
        _registration.Unregister();
        if (Interlocked.CompareExchange(ref _bufferState, BufferEnded, BufferInUse) == BufferSent
            && Interlocked.CompareExchange(ref _bufferState, BufferNotPooled, BufferSent) == BufferSent)
        {
            Message.Release();
        }
        return true;
    }

    /// <summary>Tells that nobody reads the message anymore for sending it. When sending fails this is not certain, and the buffer is left to the garbage collector.</summary>
    internal void OnMessageSent(in MessageBuffer sent)
    {
        if (Interlocked.CompareExchange(ref _bufferState, BufferSent, BufferInUse) == BufferEnded
            && Interlocked.CompareExchange(ref _bufferState, BufferNotPooled, BufferEnded) == BufferEnded)
        {
            sent.Release();
        }
    }

    internal void Fail(JsonRpcException exception)
    {
        if (TryEnd()) CompleteWith(exception);
    }

    private void CompleteWith(JsonRpcException exception)
    {
        if (Message.Attachments is null) SetException(exception);
        else EndAfterHold(() => SetException(exception));
    }

    /// <summary>Ends the call with the error that the other side sent.</summary>
    internal void FailByAnswer(JsonRpcException exception)
    {
        HasErrorAnswer = true;
        Fail(exception);
    }

    /// <summary>Ends the call with its answer.</summary>
    /// <param name="json">The result.</param>
    /// <returns><see langword="false"/> when it has already ended. Then the result is not read.</returns>
    internal bool TryComplete(ReadOnlySpan<byte> json)
    {
        if (!TryEnd()) return false;
        try
        {
            SetResult(json);
        }
        catch (Exception exception)
        {
            JsonRpcAttachments.Received?.DisposeTaken();
            CompleteWith(CreateUnreadableAnswer(exception));
        }
        return true;
    }

    internal void FailUnreadableAnswer() => Fail(CreateUnreadableAnswer(null));

    /// <summary>Ends the call with an error because its answer has more attachments than it can take.</summary>
    internal void FailTooManyAttachments(int count)
        => Fail(new JsonRpcException(JsonRpcErrorCodes.InternalError, $"The answer of {Name} has {count} attachment{(count == 1 ? "" : "s")}, but the client can take {(MaxAttachments == 0 ? "none" : $"only {MaxAttachments}")}.") { IsFromClient = true });

    /// <summary>Ends a call whose deadline has passed.</summary>
    internal void Expire(bool wasSent)
        => Fail(new JsonRpcException(JsonRpcErrorCodes.DeadlineExceeded, $"The call of {Name} took longer than its deadline.") { MayHaveRun = _mayHaveRun || wasSent, IsFromClient = true });

    /// <summary>
    /// Goes on after the end of the connection: on the next connection, or with an error.
    /// </summary>
    /// <param name="connection">The connection that has ended.</param>
    /// <param name="hasNotRun">Whether the call has certainly not run there.</param>
    /// <param name="reason">The reason of the end, or <see langword="null"/>.</param>
    /// <param name="isReasonOfOtherSide">Whether the other side gave the reason, so that it also ends its calls.</param>
    internal void OnConnectionEnded(JsonRpcConnection connection, bool hasNotRun, JsonRpcException? reason, bool isReasonOfOtherSide)
    {
        if (HasEnded) return;
        _mayHaveRun |= !hasNotRun;
        if (_hasMoved || (!hasNotRun && !Method.IsIdempotent) || IsRefusal(reason, isReasonOfOtherSide))
        {
            if (!IsSent) OnMessageSent(Message);
            Fail(CreateEnded(reason, isReasonOfOtherSide));
            return;
        }

        _hasMoved = true;
        if (IsSent)
        {
            // The old transport can still read the buffer, so the call needs its own.
            var state = Interlocked.Exchange(ref _bufferState, BufferNotPooled);
            if (state is BufferEnded or BufferNotPooled) return;
            var old = Message;
            Message = old.Copy();
            if (state == BufferSent) old.Release();
        }
        _remaining = connection.GetRemaining(Due);
        Send();
    }

    /// <summary>Reads the result and ends the task with it, by <see cref="EndAfterHold"/> when the call has attachments.</summary>
    protected abstract void SetResult(ReadOnlySpan<byte> json);

    protected abstract void SetException(JsonRpcException exception);

    protected abstract void SetCanceled(CancellationToken token);

    private void Cancel()
    {
        if (!TryEnd()) return;

        // The other side is told first, before a message that the caller sends next. When the call gets its connection at this moment, JsonRpcConnection.TryAdd sees that the call has ended.
        Volatile.Read(ref Connection)?.Abandon(this);
        if (Message.Attachments is null) SetCanceled(cancellationToken);
        else EndAfterHold(() => SetCanceled(cancellationToken));
    }

    /// <summary>Adds the call to a group. The provider is asked now, so that the limits of the connection are known.</summary>
    /// <returns><see langword="false"/> when another thread has ended the group.</returns>
    private bool TryJoin(OpenGroup group)
    {
        if (GetConnection() is not { } connection) return true;
        AddTrace(connection);
        switch (group.Add(this, connection))
        {
            case OpenGroup.AddResult.Added:
                return true;
            case OpenGroup.AddResult.Closed:
                return false;
            case OpenGroup.AddResult.TooManyCalls:
                Refuse(CreateExhausted($"The group has {nameof(JsonRpcOptions.MaxGroupCalls)} calls for this connection."));
                return true;
            case OpenGroup.AddResult.TooLarge:
                Refuse(CreateExhausted($"With the call of {Name}, the group is larger than {nameof(JsonRpcOptions.MaxMessageBytes)}."));
                return true;
            case OpenGroup.AddResult.TooManyAttachments:
                Refuse(CreateExhausted($"With the call of {Name}, the group has more attachments than its transport allows."));
                return true;
            default:
                throw new UnreachableException();
        }
    }

    /// <summary>Asks the provider. When there is no connection, the call fails.</summary>
    private JsonRpcConnection? GetConnection()
    {
        try
        {
            var connection = provider.GetConnection() ?? throw new InvalidOperationException("The provider returned no connection.");
            if (Method.ReturnsObject && connection.Options.OpenObject is null) throw new JsonRpcException(JsonRpcErrorCodes.WrongState, $"{Name} returns an object, which needs {nameof(JsonRpcOptions)}.{nameof(JsonRpcOptions.OpenObject)}.");
            return connection;
        }
        catch (JsonRpcException exception) when (!_mayHaveRun)
        {
            exception.IsFromClient = true;
            Refuse(exception);
        }
        catch (Exception exception)
        {
            Refuse(CreateUnavailable(exception));
        }
        return null;
    }

    private void AddTrace(JsonRpcConnection connection)
    {
        if (_isTraced) return;

        // This is still the code of the caller, whose activity is the parent.
        _isTraced = true;
        if (connection.Options.IsTracingEnabled) Message = Tracing.AddParent(Message);
    }

    private void Send()
    {
        JsonRpcConnection? ended = null;
        while (true)
        {
            if (GetConnection() is not { } connection) return;

            // The provider has no other connection yet, so this was no change.
            var isSame = connection == ended;
            if (isSame) _hasMoved = false;

            AddTrace(connection);
            var result = connection.TryAdd(this, canWait: CanWait && (isSame || _hasMoved));
            switch (result)
            {
                case JsonRpcConnection.AddResult.Added:
                    return;
                case JsonRpcConnection.AddResult.Ended when !_hasMoved && !isSame:
                    // The connection ended while the provider returned it.
                    _hasMoved = true;
                    ended = connection;
                    continue;
                case JsonRpcConnection.AddResult.Ended:
                    var reason = connection.GetEndReason(out var isReasonOfOtherSide);
                    Refuse(CreateEnded(reason, isReasonOfOtherSide));
                    return;
                default:
                    Refuse(result);
                    return;
            }
        }
    }

    /// <summary>Refuses the call because of a limit.</summary>
    internal void Refuse(JsonRpcConnection.AddResult result) => Refuse(CreateExhausted(result switch
    {
        JsonRpcConnection.AddResult.TooLarge => $"The call of {Name} is larger than {nameof(JsonRpcOptions.MaxMessageBytes)}.",
        JsonRpcConnection.AddResult.TooManyAttachments => $"The call of {Name} has more attachments than its contract or its transport allows.",
        JsonRpcConnection.AddResult.TooManyCalls => $"The connection has {nameof(JsonRpcOptions.MaxCalls)} open calls.",
        JsonRpcConnection.AddResult.TooManyBytes => $"The connection has {nameof(JsonRpcOptions.MaxQueuedBytes)} waiting to be sent.",
        _ => throw new UnreachableException(),
    }));

    /// <summary>Ends the task of a call with attachments. Its caller can dispose them then, so this waits while the transport takes them.</summary>
    protected void EndAfterHold(Action end)
    {
        if (!Message.Attachments!.TryDefer(end)) end();
    }

    internal void Refuse(JsonRpcException exception)
    {
        OnMessageSent(Message);
        Fail(exception);
    }

    /// <summary>Gets whether the other side ends its calls with its reason, and they do not go to another connection.</summary>
    private static bool IsRefusal([NotNullWhen(true)] JsonRpcException? reason, bool isReasonOfOtherSide) => isReasonOfOtherSide && reason is not null && reason.Code != JsonRpcErrorCodes.Unavailable;

    /// <summary>Creates the error of a call whose connection has ended and that does not go to another one.</summary>
    private JsonRpcException CreateEnded(JsonRpcException? reason, bool isReasonOfOtherSide)
        => IsRefusal(reason, isReasonOfOtherSide)
            ? new(reason.Code, reason.Message) { Permission = reason.Permission, Reference = reason.Reference, MayHaveRun = _mayHaveRun, IsFromClient = true }
            : CreateUnavailable(reason);

    private JsonRpcException CreateUnavailable(Exception? inner)
        => new(JsonRpcErrorCodes.Unavailable, _mayHaveRun ? $"The connection has ended during the call of {Name}." : $"There is no connection for the call of {Name}.", inner) { MayHaveRun = _mayHaveRun, IsFromClient = true };

    private JsonRpcException CreateExhausted(string message) => new(JsonRpcErrorCodes.Exhausted, message) { MayHaveRun = _mayHaveRun, IsFromClient = true };

    private JsonRpcException CreateUnreadableAnswer(Exception? inner) => new(JsonRpcErrorCodes.InternalError, $"The answer of {Name} cannot be read.", inner) { IsFromClient = true };
}

/// <summary>A call without a result.</summary>
internal sealed class PendingVoidCall(IJsonRpcConnectionProvider provider, JsonRpcMethodInfo method, MessageBuffer message, CancellationToken cancellationToken)
    : PendingCall(provider, method, message, cancellationToken)
{
    private readonly TaskCompletionSource _source = new(CallerContext.TaskOptions);

    internal Task Task => _source.Task;

    protected override void SetResult(ReadOnlySpan<byte> json)
    {
        if (Message.Attachments is null) Complete();
        else EndAfterHold(Complete);
    }

    private void Complete()
    {
        using (CallerContext.Enter()) _source.SetResult();
    }

    protected override void SetException(JsonRpcException exception)
    {
        using (CallerContext.Enter()) _source.SetException(exception);
    }

    protected override void SetCanceled(CancellationToken token)
    {
        using (CallerContext.Enter()) _source.SetCanceled(token);
    }
}

/// <summary>A call with a result.</summary>
internal sealed class PendingCall<T>(IJsonRpcConnectionProvider provider, JsonRpcMethodInfo method, MessageBuffer message, JsonTypeInfo<T> type, CancellationToken cancellationToken)
    : PendingCall(provider, method, message, cancellationToken)
{
    private readonly TaskCompletionSource<T> _source = new(CallerContext.TaskOptions);

    internal Task<T> Task => _source.Task;

    protected override void SetResult(ReadOnlySpan<byte> json)
    {
        var result = JsonSerializer.Deserialize(json, type);
        if (result is null && !Method.HasNullableResult) throw new JsonException("The result is null.");
        if (Message.Attachments is null) Complete(result!);
        else CompleteAfterHold(result!);
    }

    // The lambda needs an object for what it captures, which a call without attachments must not pay for.
    private void CompleteAfterHold(T result) => EndAfterHold(() => Complete(result));

    private void Complete(T result)
    {
        using (CallerContext.Enter()) _source.SetResult(result);
    }

    protected override void SetException(JsonRpcException exception)
    {
        using (CallerContext.Enter()) _source.SetException(exception);
    }

    protected override void SetCanceled(CancellationToken token)
    {
        using (CallerContext.Enter()) _source.SetCanceled(token);
    }
}
