// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

// The messages and the calls of this side.
public sealed partial class JsonRpcConnection
{
    /// <summary>After so many messages, a sender leaves the rest to another thread. Otherwise busy callers could keep it for ever.</summary>
    private const int MaxMessagesPerSender = 100;

    /// <summary>A queue or a table that was larger than this gives its memory back when it is empty.</summary>
    private const int MaxIdleCapacity = 64;

    // One thread at a time is the sender and calls the transport. What others send meanwhile waits here.
    private readonly Queue<OutgoingMessage> _queue = new();
    private long _queuedBytes;
    private bool _isSending;

    /// <summary>Whether sending has failed. Then <see cref="_isSending"/> stays set, so that nothing more is sent.</summary>
    private bool _hasSendFailed;
    private bool _isSendingClosed;
    private bool _isTransportClosed;

    private readonly Dictionary<long, PendingCall> _pending = [];
    private long _lastId;
    private int _openCallCount;

    // One timer for all deadlines. It is set outside of the lock, by one thread at a time, which looks again when the version has changed meanwhile.
    private ITimer? _timer;
    private long _timerDue = long.MaxValue;
    private int _timerVersion;
    private bool _isSettingTimer;
    private long _closeDue = long.MaxValue;
    private long _pauseDue = long.MaxValue;

    /// <summary>What <see cref="TryAdd"/> did with a call.</summary>
    internal enum AddResult
    {
        Added,
        Ended,
        TooLarge,
        TooManyCalls,
        TooManyBytes,
        TooManyAttachments,
    }

    /// <summary>
    /// Adds a call and sends it, or leaves it to the thread that sends at this moment.
    /// </summary>
    internal AddResult TryAdd(PendingCall call)
    {
        var isOneWay = call.Method.IsOneWay;
        OutgoingMessage message;
        bool isSender, isTimerNeeded;
        var maxAttachments = call.Message.Attachments is null ? 0 : GetMaxAttachments(call.Method);
        lock (_gate)
        {
            if (_hasEnded) return AddResult.Ended;
            if (call.Message.Attachments is { } attachments && attachments.Count > maxAttachments) return AddResult.TooManyAttachments;
            if (call.IsCounted && _openCallCount >= Options.MaxCalls) return AddResult.TooManyCalls;

            var id = _lastId + 1;
            message = new OutgoingMessage(call.Message.WithId(isOneWay ? null : id), call);
            var length = message.Buffer.Length;
            if (length > Options.MaxMessageBytes) return AddResult.TooLarge;

            isSender = _isStarted && !_isSending && !_isClosing;
            if (!isSender && _queuedBytes > 0 && _queuedBytes + length > Options.MaxQueuedBytes) return AddResult.TooManyBytes;

            _lastId = id;
            call.Id = id;
            call.Due = GetDue(call.Remaining ?? call.Method.Deadline ?? Options.Deadline);
            call.IsSent = isSender;
            Volatile.Write(ref call.Connection, this);
            _pending.Add(id, call);
            if (call.IsCounted) _openCallCount++;

            if (isSender) _isSending = true;
            else Enqueue(message);
            isTimerNeeded = RequestTimer(call.Due);
        }

        if (isTimerNeeded) SetTimer();
        if (call.CanBeCancelled)
        {
            // The cancellation sets HasEnded and then reads the connection, here it is the other way round: one of both sees the other.
            Interlocked.MemoryBarrier();
            if (call.HasEnded) Abandon(call);
        }
        if (isSender) Send(message);
        return AddResult.Added;
    }

    /// <summary>Forgets a call that was cancelled, and tells the other side.</summary>
    internal void Abandon(PendingCall call)
    {
        long id;
        lock (_gate)
        {
            id = call.Id;
            if (!IsPending(call)) return;
            RemovePending(call);
            if (!call.IsSent || call.Method.IsOneWay) return;
            WatchForLateStream(call);
        }
        Post(MessageWriter.WriteCancel(id));
    }

    /// <summary>Gets how long a call can still take.</summary>
    internal TimeSpan GetRemaining(long due)
    {
        if (due == long.MaxValue) return Timeout.InfiniteTimeSpan;
        var now = Options.TimeProvider.GetTimestamp();
        return due <= now ? TimeSpan.Zero : Options.TimeProvider.GetElapsedTime(now, due);
    }

    /// <summary>Sends an answer or a control message. After the end of the connection it is dropped.</summary>
    internal void Post(MessageBuffer buffer)
    {
        bool isSender = false, isDropped;
        lock (_gate)
        {
            isDropped = _hasEnded;
            if (!isDropped) isSender = AddMessage(buffer);
        }

        if (isDropped) buffer.Release();
        else if (isSender) Send(new OutgoingMessage(buffer));
    }

    /// <summary>Writes an error answer that is not larger than a message can be.</summary>
    internal MessageBuffer WriteError(in RequestId? id, JsonRpcException error)
    {
        var buffer = MessageWriter.WriteError(id, error);
        if (buffer.Length <= Options.MaxMessageBytes) return buffer;
        buffer.Release();
        return MessageWriter.WriteError(id, new JsonRpcException(error.Code, "The message of this error is too large"));
    }

    /// <summary>Queues a message, or makes this thread the sender. Under the lock.</summary>
    /// <returns>Whether this thread has to send the message now.</returns>
    private bool AddMessage(MessageBuffer buffer)
    {
        if (_isStarted && !_isSending && !_isClosing)
        {
            _isSending = true;
            return true;
        }
        Enqueue(new OutgoingMessage(buffer));
        return false;
    }

    private void Enqueue(in OutgoingMessage message)
    {
        _queue.Enqueue(message);
        _queuedBytes += message.Buffer.Length;
    }

    private void SendQueue()
    {
        if (TryDequeue(out var message)) Send(message);
    }

    /// <summary>Sends a message and then what others have queued. This thread is the sender.</summary>
    private void Send(OutgoingMessage message)
    {
        for (var count = 1; ; count++)
        {
            ValueTask sending;
            try
            {
                sending = message.Buffer.Attachments is null ? _transport.SendAsync(new JsonRpcMessage(message.Buffer.Memory), _transportToken) : SendAttachments(message);
                if (!sending.IsCompleted)
                {
                    _ = WaitAndSendAsync(sending, message);
                    return;
                }
                sending.GetAwaiter().GetResult();
            }
            catch (Exception exception)
            {
                OnSendFailed(message, exception);
                return;
            }

            OnSent(message);
            if (!TryDequeue(out message)) return;
            if (count >= MaxMessagesPerSender)
            {
                ThreadPool.UnsafeQueueUserWorkItem(static state => state.Connection.Send(state.Message), (Connection: this, Message: message), preferLocal: false);
                return;
            }
        }
    }

    private ValueTask SendAttachments(in OutgoingMessage message)
    {
        // A call that has just ended is not sent anymore.
        var attachments = message.Buffer.Attachments!;
        if (!attachments.TryHold(message.Call)) return default;
        try
        {
            return _transport.SendAsync(new JsonRpcMessage(message.Buffer.Memory, attachments.Items), _transportToken);
        }
        finally
        {
            attachments.EndHold();
        }
    }

    private async Task WaitAndSendAsync(ValueTask sending, OutgoingMessage message)
    {
        try
        {
            await sending.ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            OnSendFailed(message, exception);
            return;
        }

        OnSent(message);
        SendQueue();
    }

    private void OnSent(in OutgoingMessage message)
    {
        if (message.Call is not { } call)
        {
            message.Buffer.Release();
            return;
        }

        call.OnMessageSent(message.Buffer);
        if (!call.Method.IsOneWay) return;
        lock (_gate)
        {
            if (!IsPending(call)) return;
            RemovePending(call);
        }
        call.TryComplete(default);
    }

    /// <summary>Ends the connection after it has read what the other side sent before. The buffer does not go back to the pool, because a receiver may still read it.</summary>
    private void OnSendFailed(in OutgoingMessage message, Exception exception)
    {
        message.Buffer.Attachments?.Release();
        lock (_gate)
        {
            _hasSendFailed = true;
            if (exception is JsonRpcException { MayHaveRun: false } && message.Call is { } call && IsPending(call))
            {
                // The call has certainly not run. It waits again, until the end takes it out of the queue.
                call.IsSent = false;
                Enqueue(message);
            }
        }
        End(CreateTransportFailure(exception), null, EndMode.ReadRest);
    }

    /// <summary>Gets the next message. When there is none, this thread is not the sender anymore.</summary>
    private bool TryDequeue(out OutgoingMessage message)
    {
        TaskCompletionSource? pause = null;
        var isFound = false;
        bool isLast;
        lock (_gate)
        {
            message = default;

            // While the connection closes, EndCalls first takes out the calls that are not sent anymore.
            if (!_isClosing || _isSendingClosed)
            {
                while (!isFound && _queue.TryDequeue(out message))
                {
                    _queuedBytes -= message.Buffer.Length;
                    isFound = true;
                    if (message.Call is { } call)
                    {
                        // A call that has ended meanwhile does not leave.
                        isFound = IsPending(call) && !call.HasEnded;
                        if (isFound) call.IsSent = true;
                        else call.OnMessageSent(message.Buffer);
                    }
                }
            }

            if (_pause is not null && _queuedBytes <= Options.MaxQueuedBytes / 2)
            {
                pause = _pause;
                _pause = null;
                _pauseDue = long.MaxValue;
            }

            if (!isFound)
            {
                _isSending = false;
                if (_queue.Count == 0 && _queue.Capacity > MaxIdleCapacity) _queue.TrimExcess();
            }
            isLast = !isFound && _isSendingClosed;
        }

        pause?.TrySetResult();
        if (isLast) DisposeTransport();
        return isFound;
    }

    /// <summary>Ends the calls of this side, or moves them to another connection.</summary>
    /// <param name="areOneWayKept">Whether answers and one-way calls are still sent.</param>
    private void EndCalls(bool areOneWayKept)
    {
        List<(PendingCall Call, bool HasNotRun)>? calls = null;
        List<MessageBuffer>? answers = null;
        JsonRpcException? reason;
        bool isReasonOfOtherSide;
        lock (_gate)
        {
            reason = _endReason;
            isReasonOfOtherSide = _isReasonOfOtherSide;
            foreach (var call in _pending.Values)
            {
                if (areOneWayKept && call.Method.IsOneWay) continue;
                (calls ??= []).Add((call, !call.IsSent || (!call.Method.IsOneWay && call.Id > _last)));
            }

            if (calls is not null)
            {
                foreach (var (call, _) in calls) RemovePending(call);

                // They keep their order on the next connection.
                calls.Sort(static (left, right) => left.Call.Id.CompareTo(right.Call.Id));
            }

            for (var i = _queue.Count; i > 0; i--)
            {
                var message = _queue.Dequeue();
                if (areOneWayKept && message.Call is not { Method.IsOneWay: false })
                {
                    _queue.Enqueue(message);
                    continue;
                }

                // A call that goes on keeps its buffer.
                _queuedBytes -= message.Buffer.Length;
                if (message.Call is null) (answers ??= []).Add(message.Buffer);
                else if (message.Call.HasEnded) message.Call.OnMessageSent(message.Buffer);
            }
        }

        foreach (var (call, hasNotRun) in calls ?? []) call.OnConnectionEnded(this, hasNotRun, reason, isReasonOfOtherSide);

        // Not under the lock, because this disposes their attachments: code of the user, which can take its time.
        foreach (var answer in answers ?? []) answer.Release();
    }

    /// <summary>Gets whether the call is an open one of this connection. It can have ended, or have gone to another connection. Under the lock.</summary>
    private bool IsPending(PendingCall call) => call.Connection == this && _pending.TryGetValue(call.Id, out var pending) && pending == call;

    /// <summary>Forgets a call. Under the lock.</summary>
    private void RemovePending(PendingCall call)
    {
        _pending.Remove(call.Id);
        if (call.IsCounted) _openCallCount--;
        if (_pending.Count == 0 && _pending.Capacity > MaxIdleCapacity * 2) _pending.TrimExcess();
    }

    /// <summary>Gets the timestamp after a delay.</summary>
    private long GetDue(TimeSpan delay)
    {
        if (delay == Timeout.InfiniteTimeSpan) return long.MaxValue;
        var time = Options.TimeProvider;
        var now = time.GetTimestamp();
        var ticks = delay.Ticks * ((double)time.TimestampFrequency / TimeSpan.TicksPerSecond);
        return ticks >= long.MaxValue - now ? long.MaxValue : now + (long)ticks;
    }

    /// <summary>Tells when the timer is needed. Under the lock.</summary>
    /// <returns>Whether this thread has to call <see cref="SetTimer"/> after the lock.</returns>
    private bool RequestTimer(long due)
    {
        // Most calls have the same deadline, so the timer nearly always runs already for an earlier one.
        if (due >= _timerDue) return false;
        _timerDue = due;
        _timerVersion++;
        if (_isSettingTimer) return false;
        _isSettingTimer = true;
        return true;
    }

    private void SetTimer()
    {
        while (true)
        {
            long due;
            int version;
            lock (_gate)
            {
                due = _timerDue;
                version = _timerVersion;
            }

            if (due != long.MaxValue)
            {
                _timer ??= CreateTimer();

                // A timer counts in milliseconds and has a maximum. When it comes too early, it is set again.
                var delay = Math.Clamp(Math.Ceiling(GetRemaining(due).TotalMilliseconds), 0, TimeSpan.MillisecondsPerDay);
                _timer.Change(TimeSpan.FromMilliseconds(delay), Timeout.InfiniteTimeSpan);
            }

            lock (_gate)
            {
                if (version != _timerVersion) continue;
                _isSettingTimer = false;
                return;
            }
        }
    }

    private ITimer CreateTimer()
    {
        // The timer would keep the context of the first caller alive.
        var isSuppressed = ExecutionContext.IsFlowSuppressed();
        if (!isSuppressed) ExecutionContext.SuppressFlow();
        try
        {
            return Options.TimeProvider.CreateTimer(static state => ((JsonRpcConnection)state!).OnTimer(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
        finally
        {
            if (!isSuppressed) ExecutionContext.RestoreFlow();
        }
    }

    private void OnTimer()
    {
        List<PendingCall>? expired = null;
        bool isPauseOver, isCloseOver, isTimerNeeded;
        lock (_gate)
        {
            var now = Options.TimeProvider.GetTimestamp();
            var next = long.MaxValue;
            foreach (var call in _pending.Values)
            {
                if (call.Due <= now) (expired ??= []).Add(call);
                else next = Math.Min(next, call.Due);
            }

            if (expired is not null)
            {
                foreach (var call in expired)
                {
                    RemovePending(call);
                    WatchForLateStream(call);
                }
            }

            isPauseOver = IsOver(ref _pauseDue, now, ref next);
            isCloseOver = IsOver(ref _closeDue, now, ref next);
            _timerDue = long.MaxValue;
            isTimerNeeded = RequestTimer(next);
        }

        if (isTimerNeeded) SetTimer();
        if (expired is not null)
        {
            foreach (var call in expired)
            {
                // Nobody else changes the call: it is in no table, and a cancellation does not find it anymore.
                // The other side is told first, before a message that the caller sends next.
                if (call.IsSent && !call.Method.IsOneWay) Post(MessageWriter.WriteCancel(call.Id));
                call.Expire(call.IsSent);
            }
        }

        if (isPauseOver)
        {
            var exception = new JsonRpcException(JsonRpcErrorCodes.Exhausted, "The other side does not read its answers.");
            End(exception, exception, EndMode.Tell);
        }
        if (isCloseOver) DisposeTransport();

        static bool IsOver(ref long due, long now, ref long next)
        {
            if (due <= now)
            {
                due = long.MaxValue;
                return true;
            }
            next = Math.Min(next, due);
            return false;
        }
    }

    /// <summary>A message that waits for the transport.</summary>
    /// <param name="Buffer">The complete message.</param>
    /// <param name="Call">The call, or <see langword="null"/> for an answer or a control message.</param>
    private readonly record struct OutgoingMessage(MessageBuffer Buffer, PendingCall? Call = null);
}
