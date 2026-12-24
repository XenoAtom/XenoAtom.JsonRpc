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

    /// <summary>The length of these messages, which limits the calls.</summary>
    private long _queuedBytes;

    /// <summary>The memory that they hold, which limits the answers. See <see cref="OutgoingMessage.HeldBytes"/>.</summary>
    private long _heldBytes;

    /// <summary>Whether a call has ended while it was in the queue. Its message stays there until the room is needed.</summary>
    private bool _hasEndedCallsInQueue;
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
    /// <param name="call">The call.</param>
    /// <param name="canWait">Whether the call also waits after a failed send. It is never sent then, but ends with the other open calls, when the reason of the other side is known.</param>
    internal AddResult TryAdd(PendingCall call, bool canWait)
    {
        OutgoingMessage message;
        bool isSender, isTimerNeeded;
        lock (_gate)
        {
            if (_hasEnded && !(canWait && _canCallsWait && !_isTransportDisposed)) return AddResult.Ended;
            isSender = _isStarted && !_isSending && !_isClosing;
            MakeRoom(call.Message.Length);
            // After a failed send, the answers in the queue never leave, and the call only waits for the reason.
            var result = TryRegister(call, isSender, _hasEnded ? 0 : _queuedBytes, out message);
            if (result != AddResult.Added) return result;

            if (isSender) _isSending = true;
            else Enqueue(message);
            isTimerNeeded = RequestTimer(call.Due);
        }

        if (isTimerNeeded) SetTimer();
        AbandonIfEnded(call);
        if (isSender) Send(message);
        return AddResult.Added;
    }

    /// <summary>
    /// Adds the calls of a group and sends them in one message. One that does not fit fails, and the others are sent.
    /// </summary>
    internal void AddGroup(List<PendingCall> calls)
    {
        List<(PendingCall Call, AddResult Result)>? refused = null;
        var parts = new List<OutgoingMessage>(calls.Count);
        OutgoingMessage message = default;
        bool hasEnded, isSender = false, isSplit = false, isTimerNeeded = false;
        lock (_gate)
        {
            hasEnded = _hasEnded;
            if (!hasEnded)
            {
                isSender = _isStarted && !_isSending && !_isClosing;
                var due = long.MaxValue;
                MakeRoom(calls.Sum(static call => call.Message.Length));
                var queuedBytes = _queuedBytes;
                foreach (var call in calls)
                {
                    if (call.HasEnded) continue;
                    // Admit each call as if it were queued alone, in order. The whole group is enqueued only after this loop.
                    var result = TryRegister(call, isSender, queuedBytes, out var part);
                    if (result == AddResult.Added)
                    {
                        parts.Add(part);
                        queuedBytes += part.Length;
                        due = Math.Min(due, call.Due);
                    }
                    else
                    {
                        (refused ??= []).Add((call, result));
                    }
                }

                isSender &= parts.Count > 0;
                if (parts.Count > 0)
                {
                    message = parts.Count == 1 ? parts[0] : new OutgoingMessage(default, Group: [.. parts]);

                    // Only when the transport was opened after the calls had joined the group.
                    isSplit = message.AttachmentCount > _maxAttachments;
                    if (isSplit) EnqueueAlone(parts);
                    else if (!isSender) Enqueue(message);
                    if (isSender) _isSending = true;
                    isTimerNeeded = RequestTimer(due);
                }
            }
        }

        foreach (var call in calls)
        {
            if (hasEnded && !call.TryDrop()) call.SendAlone();
        }
        if (hasEnded) return;

        if (isTimerNeeded) SetTimer();
        foreach (var part in parts) AbandonIfEnded(part.Call!);
        foreach (var (call, result) in refused ?? []) call.Refuse(result);
        foreach (var call in calls)
        {
            if (call.Connection is null) call.TryDrop();
        }
        if (!isSender) return;
        if (isSplit) SendQueue();
        else Send(message);
    }

    /// <summary>Gives a call its id and its deadline when no limit is reached. Under the lock.</summary>
    private AddResult TryRegister(PendingCall call, bool isSender, long queuedBytes, out OutgoingMessage message)
    {
        message = default;
        if (call.Message.Attachments is { } attachments && attachments.Count > GetMaxAttachments(call.Method)) return AddResult.TooManyAttachments;
        if (call.IsCounted && _openCallCount >= Options.MaxCalls) return AddResult.TooManyCalls;
        if (call.Method.IsStream && _abandonedStreamCalls?.Count >= Options.MaxCalls) return AddResult.TooManyCalls;

        var id = _lastId + 1;
        message = new OutgoingMessage(call.Message.WithId(call.Method.IsOneWay ? null : id), call);
        var length = message.Length;
        if (length > Options.MaxMessageBytes) return AddResult.TooLarge;
        if (!isSender && queuedBytes > 0 && queuedBytes + length > Options.MaxQueuedBytes) return AddResult.TooManyBytes;

        if (!isSender)
        {
            call.FitMessage();
            message = message with { Buffer = call.Message.WithId(call.Method.IsOneWay ? null : id) };
        }

        _lastId = id;
        call.Id = id;
        call.Due = GetDue(call.Remaining ?? call.Method.Deadline ?? Options.Deadline);
        call.IsSent = isSender;
        Volatile.Write(ref call.Connection, this);
        _pending.Add(id, call);
        if (call.IsCounted) _openCallCount++;
        return AddResult.Added;
    }

    private void AbandonIfEnded(PendingCall call)
    {
        if (!call.CanBeCancelled) return;

        // The cancellation sets HasEnded and then reads the connection, here it is the other way round: one of both sees the other.
        Interlocked.MemoryBarrier();
        if (call.HasEnded) Abandon(call);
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
            if (!call.IsSent) _hasEndedCallsInQueue = true;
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
        Enqueue(new OutgoingMessage(buffer.Fit()));
        return false;
    }

    private void Enqueue(in OutgoingMessage message)
    {
        _queue.Enqueue(message);
        _queuedBytes += message.Length;
        _heldBytes += message.HeldBytes;
    }

    private bool TryTakeQueued(out OutgoingMessage message)
    {
        if (!_queue.TryDequeue(out message)) return false;
        _queuedBytes -= message.Length;
        _heldBytes -= message.HeldBytes;
        return true;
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
                sending = message is { Group: null, Buffer.Attachments: null } ? _transport.SendAsync(new JsonRpcMessage(message.Buffer.Memory), _transportToken) : SendParts(ref message);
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

    /// <summary>Sends a group, or a message with attachments.</summary>
    private ValueTask SendParts(ref OutgoingMessage message)
    {
        var parts = new List<MessageBuffer>();
        try
        {
            foreach (var part in message.Group ?? [message])
            {
                // A call that has just ended is not sent anymore, and its caller can dispose its attachments.
                if (part.Buffer.Attachments is not { } attachments || attachments.TryHold(part.Call)) parts.Add(part.Buffer);
            }
            if (parts.Count == 0) return default;

            var buffer = parts[0];
            if (parts.Count > 1)
            {
                buffer = MessageWriter.WriteGroup(parts, owner: null);
                message = message with { Buffer = buffer };
            }
            return _transport.SendAsync(new JsonRpcMessage(buffer.Memory, buffer.Attachments?.Items ?? []), _transportToken);
        }
        finally
        {
            foreach (var part in parts) part.Attachments?.EndHold();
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
        if (message.Group is not null)
        {
            if (message.Buffer.Array is not null) message.Buffer.Release();
            foreach (var part in message.Group) OnSent(part);
            return;
        }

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
            if (exception is JsonRpcException { MayHaveRun: false })
            {
                // The calls have certainly not run. They wait again, until the end takes them out of the queue.
                foreach (var part in message.Group ?? [message])
                {
                    if (part.Call is not { } call || !IsPending(call)) continue;
                    call.IsSent = false;
                    Enqueue(part);
                }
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
                while (!isFound && TryTakeQueued(out message))
                {
                    if (message.Group is null)
                    {
                        isFound = TryLeave(message);
                    }
                    else
                    {
                        var parts = Array.FindAll(message.Group, TryLeave);
                        isFound = parts.Length > 0;
                        if (isFound) message = parts.Length == 1 ? parts[0] : new OutgoingMessage(default, Group: parts);
                    }
                }
            }

            if (_pause is not null && _heldBytes <= Options.MaxQueuedBytes / 2)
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

    /// <summary>Marks a message as sent, before the transport gets it. A call that has ended meanwhile does not leave. Under the lock.</summary>
    private bool TryLeave(OutgoingMessage message)
    {
        if (!TryKeep(message)) return false;
        message.Call?.IsSent = true;
        return true;
    }

    /// <summary>Gives the buffer of a message back when its call has ended. Under the lock.</summary>
    /// <returns><see langword="false"/> when the call has ended.</returns>
    private bool TryKeep(OutgoingMessage message)
    {
        if (message.Call is not { } call || (IsPending(call) && !call.HasEnded)) return true;
        call.OnMessageSent(message.Buffer);
        return false;
    }

    /// <summary>Takes the calls that have ended out of the queue when a message would not fit otherwise. Without this, a transport that takes long to open would fill it for ever. Under the lock.</summary>
    private void MakeRoom(long length)
    {
        if (!_hasEndedCallsInQueue || _queuedBytes + length <= Options.MaxQueuedBytes) return;
        _hasEndedCallsInQueue = false;
        for (var i = _queue.Count; i > 0 && TryTakeQueued(out var message); i--)
        {
            if (message.Group is not null)
            {
                message = message with { Group = Array.FindAll(message.Group, TryKeep) };
                if (message.Group.Length > 0) Enqueue(message);
            }
            else if (TryKeep(message))
            {
                Enqueue(message);
            }
        }
    }

    /// <summary>Queues the calls of a group that do not fit into one message. Under the lock.</summary>
    private void EnqueueAlone(IEnumerable<OutgoingMessage> parts)
    {
        foreach (var part in parts)
        {
            part.Call!.IsSent = false;
            Enqueue(part);
        }
    }

    /// <summary>Takes the calls out of the queue that the transport cannot carry. Its limit is only known when it is open. Under the lock.</summary>
    private List<PendingCall>? RemoveCallsWithTooManyAttachments()
    {
        List<PendingCall>? removed = null;
        for (var i = _queue.Count; i > 0 && TryTakeQueued(out var message); i--)
        {
            if (message.AttachmentCount <= _maxAttachments)
            {
                Enqueue(message);
                continue;
            }

            var parts = message.Group ?? [message];
            EnqueueAlone(parts.Where(part => part.AttachmentCount <= _maxAttachments));
            foreach (var part in parts)
            {
                if (part.AttachmentCount <= _maxAttachments || !TryKeep(part)) continue;
                RemovePending(part.Call!);
                (removed ??= []).Add(part.Call!);
            }
        }
        return removed;
    }

    /// <summary>Ends the calls of this side, or moves them to another connection.</summary>
    /// <param name="areOneWayKept">Whether answers and one-way calls are still sent.</param>
    private void EndCalls(bool areOneWayKept)
    {
        // This is only called when it is known why the connection ends.
        EndObjects();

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

            for (var i = _queue.Count; i > 0 && TryTakeQueued(out var message); i--)
            {
                foreach (var part in message.Group ?? [message])
                {
                    // A call that goes on keeps its buffer.
                    if (areOneWayKept && part.Call is not { Method.IsOneWay: false }) Enqueue(part);
                    else if (part.Call is null) (answers ??= []).Add(part.Buffer);
                    else part.Call.TryDrop();
                }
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

            bool isClosed;
            lock (_gate)
            {
                if (version != _timerVersion) continue;
                _isSettingTimer = false;
                isClosed = _isTransportClosed;
            }

            // The end of the connection did not see a timer that was only created now.
            if (isClosed) _timer?.Dispose();
            return;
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
                    if (!call.IsSent) _hasEndedCallsInQueue = true;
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
    /// <param name="Group">The calls of a group, or <see langword="null"/>. Their common buffer is only written when they are sent, because some can end before.</param>
    private readonly record struct OutgoingMessage(MessageBuffer Buffer, PendingCall? Call = null, OutgoingMessage[]? Group = null)
    {
        internal int Length => Group is null ? Buffer.Length : Group.Sum(static part => part.LengthInGroup) + 1;

        /// <summary>Gets the memory of an answer or a control message, because the other side decides how many there are. This side makes the calls, and limits them by their length.</summary>
        internal int HeldBytes => Call is null && Group is null ? Buffer.HeldBytes : Length;

        internal int AttachmentCount => Group is null ? Buffer.Attachments?.Count ?? 0 : Group.Sum(static part => part.AttachmentCount);

        internal int LengthInGroup => Buffer.Length + 1 + (Buffer.Attachments is { } attachments ? MessageWriter.GetAttachmentsMemberLength(attachments.Count) : 0);
    }
}
