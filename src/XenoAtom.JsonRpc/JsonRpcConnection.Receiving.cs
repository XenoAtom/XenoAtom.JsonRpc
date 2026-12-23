// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Diagnostics;
using System.Runtime.CompilerServices;
using XenoAtom.JsonRpc.Generated;

namespace XenoAtom.JsonRpc;

// The messages and the calls of the other side.
public sealed partial class JsonRpcConnection
{
    // Only changed before the start.
    private readonly Dictionary<byte[], ServedMethod> _methods = new(Utf8Text.Comparer.Instance);
    private readonly Dictionary<byte[], ServedMethod>.AlternateLookup<ReadOnlySpan<byte>> _methodsByUtf8;
    private DiscoverMethod? _discover;
    private readonly ContextSwitch? _contextSwitch;

    // The calls whose method has not ended. Those that were cancelled are already answered.
    private readonly Dictionary<RequestId, JsonRpcCall> _serviceCalls = [];
    private JsonRpcCall? _firstServiceCall;
    private int _serviceCallCount;

    /// <summary>The calls of <see cref="EnumeratorMethods"/> among them. They do not count for <see cref="JsonRpcOptions.MaxCalls"/>, because each open stream has at most one.</summary>
    private int _streamReadCount;
    private long _lastStarted;

    /// <summary>The groups that wait for answers. Most connections have none.</summary>
    private List<GroupAnswer>? _openGroups;

    /// <summary>What the answers in these groups hold. Only for <see cref="GroupAnswer"/>, under the lock.</summary>
    internal long BytesInGroups;

    /// <summary>Whether the read loop runs.</summary>
    private bool _isReading;

    /// <summary>Ends when the other side has read enough of its answers.</summary>
    private TaskCompletionSource? _pause;

    private enum StartResult
    {
        Started,
        Ended,
        IdInUse,
        TooManyCalls,
        TooManyStreams,
        TooManyObjects,
    }

    /// <summary>Reads the messages until the transport ends. When the connection closes, it goes on without starting calls, because the other side may wait for it.</summary>
    private async Task ReadAsync()
    {
        // Both flow into the methods of the services, and an async method restores them for its caller.
        s_current.Value = this;
        if (Options.IsTracingEnabled) Tracing.ClearCurrent();

        try
        {
            while (true)
            {
                var received = await _transport.ReceiveAsync(Options.MaxMessageBytes, _transportToken).ConfigureAwait(false);
                if (received is not { } message)
                {
                    End(null, null, EndMode.Dispose);
                    return;
                }

                var attachments = message.Attachments.Count > 0 ? new ReceivedAttachments(this, message.Attachments) : null;
                try
                {
                    var isJson = Envelope.TryRead(message.Json.Span, Options.MaxDepth, isInGroup: false, out var envelope);
                    var method = isJson ? FindMethod(message.Json.Span, envelope) : null;
                    if (_contextSwitch is { IsNeeded: true } && (method is not null || (envelope.IsGroup && HasCall(message.Json.Span)))) await _contextSwitch;

                    if (!isJson) EndAfterParseError();
                    else if (envelope.IsGroup) ProcessGroup(message.Json.Span, attachments);
                    else if (attachments is null && JsonRpcAttachments.Received is null && OpenGroup.OfThread is null)
                    {
                        Process(message.Json.Span, envelope, method, 0, null);
                        EndForgottenGroups(method);
                    }
                    else ProcessIsolated(message.Json.Span, envelope, method, attachments, null);
                }
                finally
                {
                    attachments?.DisposeRest();
                }

                if (Pause() is { } pause) await pause.ConfigureAwait(false);
                if (Volatile.Read(ref _isTransportDisposed)) return;
            }
        }
        catch (JsonRpcException exception)
        {
            // A message that is too large, for example. The other side can still read the reason.
            bool hasSendFailed;
            lock (_gate)
            {
                _isReading = false;
                hasSendFailed = _hasSendFailed;
            }
            End(exception, exception, hasSendFailed ? EndMode.Dispose : EndMode.Tell);
        }
        catch (Exception exception)
        {
            End(CreateTransportFailure(exception), null, EndMode.Dispose);
        }
    }

    private ServedMethod? FindMethod(ReadOnlySpan<byte> json, in Envelope envelope)
    {
        if (!envelope.IsValidCall || envelope.IsTooDeep) return null;
        var name = GetMethodName(json, envelope);
        if (!_methodsByUtf8.TryGetValue(name, out var method)) return EnumeratorMethods.Find(name);
        return method.Method.ReturnsObject && !CanServeObjects ? null : method;
    }

    private static ReadOnlySpan<byte> GetMethodName(ReadOnlySpan<byte> json, in Envelope envelope)
        => envelope.EscapedMethod is null ? json[envelope.Method] : System.Text.Encoding.UTF8.GetBytes(envelope.EscapedMethod);

    /// <summary>
    /// Reads a message with attachments, or on a thread that reads another one with attachments or has an open group. The memory transport delivers a message while it is sent, and both belong to the sender.
    /// </summary>
    private void ProcessIsolated(ReadOnlySpan<byte> json, in Envelope envelope, ServedMethod? method, ReceivedAttachments? attachments, GroupAnswer? group)
    {
        var previousAttachments = JsonRpcAttachments.SetReceived(attachments);
        var previousGroup = OpenGroup.Set(null);
        try
        {
            Process(json, envelope, method, attachments?.Count ?? 0, group);
        }
        finally
        {
            EndForgottenGroups(method);
            OpenGroup.Set(previousGroup);
            JsonRpcAttachments.SetReceived(previousAttachments);
        }
    }

    /// <summary>Ends the groups that the code of a service has left open, usually by an <c>await</c> or without a <c>using</c>. Otherwise their calls would never leave and never end.</summary>
    private void EndForgottenGroups(ServedMethod? method)
    {
        while (OpenGroup.OfThread is { } group) ReportFailure(method?.Method, group.EndForgotten());
    }

    /// <summary>Gets whether a group is not only answers. These are read anywhere, because the context can wait for them.</summary>
    private bool HasCall(ReadOnlySpan<byte> json)
    {
        var reader = ErrorReader.CreateReader(json);
        reader.Read();
        while (reader.Read() && reader.TokenType != System.Text.Json.JsonTokenType.EndArray)
        {
            var start = (int)reader.TokenStartIndex;
            reader.Skip();
            var part = json[start..(int)reader.BytesConsumed];
            Envelope.TryRead(part, Options.MaxDepth, isInGroup: true, out var envelope);
            if (FindMethod(part, envelope) is not null) return true;
        }
        return false;
    }

    /// <summary>Starts the calls of a group in their order. Their answers are sent together.</summary>
    private void ProcessGroup(ReadOnlySpan<byte> json, ReceivedAttachments? attachments)
    {
        var group = new GroupAnswer(this);
        lock (_gate)
        {
            if (!_hasEnded) (_openGroups ??= []).Add(group);
        }

        var reader = ErrorReader.CreateReader(json);
        reader.Read();
        int count = 0, callCount = 0, attachmentStart = 0;
        while (reader.Read() && reader.TokenType != System.Text.Json.JsonTokenType.EndArray)
        {
            count++;
            var start = (int)reader.TokenStartIndex;
            reader.Skip();
            var part = json[start..(int)reader.BytesConsumed];
            Envelope.TryRead(part, Options.MaxDepth, isInGroup: true, out var envelope);

            ReceivedAttachments? own = null;
            var areAttachmentsMissing = envelope.AttachmentCount > (attachments?.Count ?? 0) - attachmentStart;
            if (envelope.AttachmentCount > 0 && !areAttachmentsMissing)
            {
                own = attachments!.Split(attachmentStart, envelope.AttachmentCount);
                attachmentStart += envelope.AttachmentCount;
            }

            try
            {
                var isAnswer = IsAnswer(envelope);
                if (!isAnswer && ++callCount > Options.MaxGroupCalls) RefuseCall(envelope, group);
                else if (areAttachmentsMissing && !isAnswer) PostError(null, new JsonRpcException(JsonRpcErrorCodes.InvalidRequest, "Invalid request"), group, isExpected: false);
                else ProcessIsolated(part, envelope, FindMethod(part, envelope), own, group);
            }
            finally
            {
                own?.DisposeRest();
            }
        }

        if (count == 0) Post(WriteError(null, new JsonRpcException(JsonRpcErrorCodes.InvalidRequest, "Invalid request")));
        EndGroup(group);
    }

    /// <summary>Refuses a call because its group has too many. What is no call gets no answer here: it could be a very long list.</summary>
    private void RefuseCall(in Envelope envelope, GroupAnswer group)
    {
        if (envelope is { IsValidCall: true, HasId: true }) PostError(envelope.Id, new JsonRpcException(JsonRpcErrorCodes.Exhausted, "Too many calls in a group"), group, isExpected: false);
        else if (envelope.IsValidCall) ReportFailure(null, new JsonRpcException(JsonRpcErrorCodes.Exhausted, "The other side sent too many calls in a group."));
    }

    private void Process(ReadOnlySpan<byte> json, in Envelope envelope, ServedMethod? method, int attachmentCount, GroupAnswer? group)
    {
        if (IsAnswer(envelope))
        {
            ProcessAnswer(json, envelope, attachmentCount);
        }
        else if (method is not null)
        {
            ProcessCall(json, envelope, method, attachmentCount, group);
        }
        else if (!envelope.IsValidCall || envelope.IsTooDeep)
        {
            // The id only counts when the rest of the call is valid, and it is only too deep.
            PostError(envelope is { IsValidCall: true, HasId: true } ? envelope.Id : null, new JsonRpcException(JsonRpcErrorCodes.InvalidRequest, "Invalid request"), group, isExpected: false);
        }
        else if (envelope.HasId)
        {
            PostError(envelope.Id, new JsonRpcException(JsonRpcErrorCodes.MethodNotFound, "Method not found"), group, isExpected: false);
        }
        else
        {
            ProcessNotification(GetMethodName(json, envelope), json[envelope.Params]);
        }
    }

    /// <summary>Gets whether a message answers one of our calls. When it has only an id, the id tells it.</summary>
    private bool IsAnswer(in Envelope envelope)
    {
        if (!envelope.HasOnlyId || envelope.Id.Text is not null) return envelope.IsAnswer;
        lock (_gate) return _pending.ContainsKey(envelope.Id.Number) || _abandonedStreamCalls?.Contains(envelope.Id.Number) == true;
    }

    private void ProcessAnswer(ReadOnlySpan<byte> json, in Envelope envelope, int attachmentCount)
    {
        PendingCall? call;
        lock (_gate)
        {
            // Nobody waits for an answer without an id, or for one that comes after the end of the call.
            if (!envelope.HasId || envelope.Id.Text is not null) return;
            if (_pending.TryGetValue(envelope.Id.Number, out call))
            {
                if (!call.IsSent || call.Method.IsOneWay) return;
                RemovePending(call);
                if (call.Method.ReturnsObject) _openingObjectCount++;
            }
            else if (_abandonedStreamCalls is null || !_abandonedStreamCalls.Remove(envelope.Id.Number))
            {
                return;
            }
        }

        try
        {
            if (!envelope.IsValidAnswer || (call is not null && attachmentCount > call.MaxAttachments))
            {
                if (call is not null && attachmentCount > call.MaxAttachments) call.FailTooManyAttachments(attachmentCount);
                else call?.FailUnreadableAnswer();

                // It can be only too deep or have too many attachments, and has still opened a stream.
                if ((call is null || call.Method.IsStream) && envelope.HasResult) AbortLateStream(json[envelope.Result]);
            }
            else if (!envelope.HasError)
            {
                var result = json[envelope.Result];

                // The call can also end at this moment, by its cancellation.
                if (call is null || (!call.TryComplete(result) && call.Method.IsStream)) AbortLateStream(result);
            }
            else if (call is not null)
            {
                if (ErrorReader.Read(json[envelope.Error], mayHaveRun: false, out _) is { } error) call.FailByAnswer(error);
                else call.FailUnreadableAnswer();
            }
        }
        finally
        {
            if (call?.Method.ReturnsObject == true) EndOpeningObject();
        }
    }

    private void ProcessCall(ReadOnlySpan<byte> json, in Envelope envelope, ServedMethod served, int attachmentCount, GroupAnswer? group)
    {
        var method = served.Method;
        var call = new JsonRpcCall(this, method, envelope.HasId, envelope.Id, group);
        var result = TryStart(call);
        switch (result)
        {
            case StartResult.Started:
                break;
            case StartResult.Ended:
                return;
            case StartResult.IdInUse:
                PostError(null, new JsonRpcException(JsonRpcErrorCodes.InvalidRequest, "The id is in use"), group, isExpected: false);
                return;
            case StartResult.TooManyCalls or StartResult.TooManyStreams or StartResult.TooManyObjects:
                var exception = new JsonRpcException(JsonRpcErrorCodes.Exhausted, result switch
                {
                    StartResult.TooManyStreams => "Too many streams",
                    StartResult.TooManyObjects => "Too many objects",
                    _ => "Too many calls",
                });
                if (call.HasId) PostError(call.Id, exception, group, isExpected: false);
                else ReportFailure(method, exception);
                return;
            default:
                throw new UnreachableException();
        }

        if (method.Permission is not null && Options.Authorize is not null && !IsAllowed(method, method.Permission))
        {
            call.Fail(new JsonRpcException(JsonRpcErrorCodes.Denied, "Denied") { Permission = method.Permission });
            return;
        }

        if (attachmentCount > method.MaxAttachments)
        {
            call.Fail(new JsonRpcException(JsonRpcErrorCodes.Exhausted, "Too many attachments"));
            return;
        }

        var activity = Options.IsTracingEnabled && !call.IsForStream ? Tracing.Start(method, json[envelope.TraceParent], json[envelope.TraceState]) : null;
        call.Invoke(served, json[envelope.Params], activity);
        if (activity is not null) Tracing.ClearCurrent();
    }

    private bool IsAllowed(JsonRpcMethodInfo method, string permission)
    {
        try
        {
            return Options.Authorize!(new JsonRpcAuthorization(this, method, permission));
        }
        catch (Exception exception)
        {
            ReportFailure(method, exception);
            return false;
        }
    }

    private void ProcessNotification(ReadOnlySpan<byte> name, ReadOnlySpan<byte> parameters)
    {
        if (name.SequenceEqual("$/cancelRequest"u8))
        {
            JsonRpcCall? call = null;
            if (!parameters.IsEmpty && ErrorReader.TryReadCancel(parameters, out var id))
            {
                lock (_gate) _serviceCalls.TryGetValue(id, out call);
            }
            call?.Cancel();
        }
        else if (name.SequenceEqual("$/closed"u8))
        {
            long? last = null;
            var reason = parameters.IsEmpty ? null : ErrorReader.Read(parameters, mayHaveRun: false, out last);
            End(reason, reason, EndMode.Dispose, isOtherSide: true, last);
        }
        else if (!name.StartsWith("$/"u8))
        {
            // The caller cannot be told. Names with $/ are for extensions that may be ignored.
            var text = System.Text.Encoding.UTF8.GetString(name[..Math.Min(name.Length, 256)]);
            ReportFailure(null, new JsonRpcException(JsonRpcErrorCodes.MethodNotFound, $"The other side called the method {text}, which is not served."));
        }
    }

    private void EndAfterParseError()
    {
        var exception = new JsonRpcException(JsonRpcErrorCodes.ParseError, "The message is not JSON");
        Post(WriteError(null, exception));
        End(exception, exception, Volatile.Read(ref _hasSendFailed) ? EndMode.Dispose : EndMode.Tell);
    }

    /// <summary>Counts a call before its method starts.</summary>
    private StartResult TryStart(JsonRpcCall call)
    {
        lock (_gate)
        {
            if (_isClosing) return StartResult.Ended;
            if (call.HasId && _serviceCalls.ContainsKey(call.Id)) return StartResult.IdInUse;
            if (call.IsForStream)
            {
                _streamReadCount++;
            }
            else
            {
                if (_serviceCallCount - _streamReadCount >= Options.MaxCalls) return StartResult.TooManyCalls;
                if (call.Method.IsStream && !TryAddStream()) return StartResult.TooManyStreams;
                if (call.Method.ReturnsObject && !TryTakeObjectPlace()) return StartResult.TooManyObjects;
            }

            _serviceCallCount++;
            call.Next = _firstServiceCall;
            if (_firstServiceCall is not null) _firstServiceCall.Previous = call;
            _firstServiceCall = call;
            if (call.HasId)
            {
                _serviceCalls.Add(call.Id, call);
                if (call.Group is { } group) group.OpenCount++;
                if (call.Id.Text is null) _lastStarted = Math.Max(_lastStarted, call.Id.Number);
            }
            return StartResult.Started;
        }
    }

    /// <summary>Sends an error, or adds it to the answers of a group.</summary>
    /// <param name="id">The id of the call, or <see langword="null"/>.</param>
    /// <param name="error">The error.</param>
    /// <param name="group">The group of the call, or <see langword="null"/>.</param>
    /// <param name="isExpected">Whether the group waits for this answer, because the call was started.</param>
    internal void PostError(in RequestId? id, JsonRpcException error, GroupAnswer? group, bool isExpected = true)
    {
        var answer = WriteError(id, error);
        if (group is null)
        {
            Post(answer);
            return;
        }

        bool isSender = false, isDropped;
        MessageBuffer message = default;
        lock (_gate)
        {
            isDropped = _hasEnded;
            if (!isDropped)
            {
                if (!isExpected) group.OpenCount++;
                isSender = AddToGroup(group, answer, out message);
            }
        }

        if (isDropped) answer.Release();
        else if (isSender) Send(new OutgoingMessage(message));
    }

    /// <summary>Adds an answer to those of its group, and queues what is complete or full. Under the lock.</summary>
    /// <returns>Whether this thread has to send the message now.</returns>
    private bool AddToGroup(GroupAnswer group, in MessageBuffer answer, out MessageBuffer message)
    {
        // The last one leaves at once.
        var added = group.OpenCount == 1 ? answer : answer.Fit();

        // Those that wait leave before an answer that does not fit into their message.
        var isSender = group.TryTakeFull(added, out message) && AddMessage(message);
        group.Add(added);
        if (TryEndGroup(group, out var last) && AddMessage(last))
        {
            message = last;
            isSender = true;
        }

        // Those of all groups leave when they hold too much together with the queue, where they can stop the reading.
        if (_openGroups is null || _heldBytes + BytesInGroups <= Options.MaxQueuedBytes) return isSender;
        foreach (var open in _openGroups)
        {
            if (!open.TryTake(out var waiting) || !AddMessage(waiting)) continue;
            message = waiting;
            isSender = true;
        }
        return isSender;
    }

    /// <summary>Ends the wait for one answer. Under the lock.</summary>
    /// <returns>Whether it was the last one, and there is a message to send.</returns>
    private bool TryEndGroup(GroupAnswer group, out MessageBuffer message)
    {
        message = default;
        if (--group.OpenCount > 0) return false;
        _openGroups?.Remove(group);
        return group.TryTake(out message);
    }

    /// <summary>Sends the answers of a group that was read, when there are all.</summary>
    private void EndGroup(GroupAnswer group)
    {
        MessageBuffer message;
        bool isSender;
        lock (_gate) isSender = TryEndGroup(group, out message) && AddMessage(message);
        if (isSender) Send(new OutgoingMessage(message));
    }

    /// <summary>Forgets a call whose method has ended, and sends its answer.</summary>
    internal void EndServiceCall(JsonRpcCall call, MessageBuffer? answer)
    {
        bool isSender = false, isDropped = false, isLast;
        MessageBuffer message = default;
        lock (_gate)
        {
            // Before the answer is sent, because the other side can make its next call at once.
            _serviceCallCount--;
            if (call.IsForStream) _streamReadCount--;
            else if (call.Method.IsStream && call.Stream is null)
            {
                _openStreamCount--;
                _streamCount--;
            }
            else if (call.Method.ReturnsObject && !call.HasObject)
            {
                FreeObjectPlace();
            }
            if (call.HasId) _serviceCalls.Remove(call.Id);
            if (call.Previous is null) _firstServiceCall = call.Next;
            else call.Previous.Next = call.Next;
            if (call.Next is not null) call.Next.Previous = call.Previous;
            if (_serviceCallCount == 0 && _serviceCalls.Capacity > MaxIdleCapacity * 2) _serviceCalls.TrimExcess();

            if (answer is { } buffer)
            {
                isDropped = _hasEnded;
                message = buffer;
                if (!isDropped) isSender = call.Group is null ? AddMessage(buffer) : AddToGroup(call.Group, buffer, out message);
            }
            isLast = _hasEnded && !IsServing;
        }

        if (isDropped) message.Release();
        else if (isSender) Send(new OutgoingMessage(message));
        if (isLast) CompleteWhenDone();
    }

    /// <summary>Cancels the methods that run, and ends the open streams.</summary>
    private void CancelServiceCalls()
    {
        List<JsonRpcCall>? calls = null;
        ServedStream[]? streams = null;
        lock (_gate)
        {
            for (var call = _firstServiceCall; call is not null; call = call.Next) (calls ??= []).Add(call);
            if (_streams is { Count: > 0 }) streams = [.. _streams.Values];
        }

        foreach (var call in calls ?? []) call.CancelToken();
        foreach (var stream in streams ?? []) stream.End();
    }

    /// <summary>Queues the answers that wait in groups, when the connection closes and the other methods are cancelled. Under the lock.</summary>
    /// <param name="areSent">Whether something is still sent.</param>
    /// <returns>What is not sent and has to be released, or <see langword="null"/>.</returns>
    private List<MessageBuffer>? EndGroups(bool areSent)
    {
        List<MessageBuffer>? dropped = null;
        foreach (var group in _openGroups ?? [])
        {
            if (!group.TryTake(out var message)) continue;
            if (areSent) Enqueue(new OutgoingMessage(message.Fit()));
            else (dropped ??= []).Add(message);
        }
        _openGroups = null;
        return dropped;
    }

    /// <summary>Gets a task to wait for when too many answers wait for the other side.</summary>
    private Task? Pause()
    {
        if (Volatile.Read(ref _heldBytes) <= Options.MaxQueuedBytes) return null;
        Task pause;
        bool isTimerNeeded;
        lock (_gate)
        {
            // While the connection closes, the end has its own limit.
            if (_heldBytes <= Options.MaxQueuedBytes || _isClosing) return null;
            _pause = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _pauseDue = GetDue(Options.Deadline);
            pause = _pause.Task;
            isTimerNeeded = RequestTimer(_pauseDue);
        }
        if (isTimerNeeded) SetTimer();
        return pause;
    }

    /// <summary>
    /// Gets whether the connection continues, after it has waited for the code of a service, on <see cref="JsonRpcOptions.Context"/>. A result can be an object that the service still changes there, so nothing else may read it.
    /// Without a context, it continues wherever it is.
    /// </summary>
    internal bool IsOnContext => Options.Context is not null;

    /// <summary>Disposes each attachment once, also when a message has the same one twice.</summary>
    internal void DisposeAttachments(IReadOnlyList<IDisposable> attachments)
    {
        for (var i = 0; i < attachments.Count; i++)
        {
            var isFirst = true;
            for (var j = 0; j < i && isFirst; j++) isFirst = !ReferenceEquals(attachments[i], attachments[j]);
            if (!isFirst) continue;
            try
            {
                attachments[i].Dispose();
            }
            catch (Exception exception)
            {
                ReportFailure(null, exception);
            }
        }
    }

    /// <summary>Creates the attachments for an answer.</summary>
    /// <returns><see langword="null"/> when the method has none.</returns>
    internal MessageAttachments? CreateAttachments(JsonRpcMethodInfo method) => method.MaxAttachments > 0 ? new MessageAttachments(this) : null;

    /// <summary>Gets how many attachments a call or an answer can have.</summary>
    internal int GetMaxAttachments(JsonRpcMethodInfo method) => Math.Min(method.MaxAttachments, TransportMaxAttachments);

    /// <summary>Gets how many attachments a message can have.</summary>
    internal int TransportMaxAttachments => Volatile.Read(ref _maxAttachments);

    /// <summary>
    /// Moves the read loop to <see cref="JsonRpcOptions.Context"/>. It is awaited itself, because a task does not continue directly when its thread has a <see cref="SynchronizationContext"/>.
    /// </summary>
    private sealed class ContextSwitch(JsonRpcConnection connection, SynchronizationContext context) : ICriticalNotifyCompletion
    {
        private Action? _continuation;
        private Exception? _exception;

        /// <summary>Gets whether the thread has another context. After the end no method starts, and the context can be dead.</summary>
        internal bool IsNeeded => SynchronizationContext.Current != context && !Volatile.Read(ref connection._hasEnded);

        public bool IsCompleted => false;

        public ContextSwitch GetAwaiter() => this;

        public void GetResult()
        {
            if (_exception is not null) throw new InvalidOperationException("The context of the connection failed.", _exception);
        }

        public void OnCompleted(Action continuation) => UnsafeOnCompleted(continuation);

        public void UnsafeOnCompleted(Action continuation)
        {
            Interlocked.Exchange(ref _continuation, continuation);
            if (Volatile.Read(ref connection._hasEnded))
            {
                Resume();
                return;
            }

            try
            {
                context.Post(static state => ((ContextSwitch)state!).Resume(), this);
            }
            catch (Exception exception)
            {
                _exception = exception;
                Resume();
            }
        }

        /// <summary>Goes on with the read loop when it waits. The end of the connection does this too.</summary>
        internal void Resume() => Interlocked.Exchange(ref _continuation, null)?.Invoke();
    }
}
