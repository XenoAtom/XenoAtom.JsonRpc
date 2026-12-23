// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Threading.Tasks.Sources;

namespace XenoAtom.JsonRpc;

/// <summary>
/// Connects two parts of one process, for example in a test.
/// </summary>
/// <remarks>
/// It has no thread and no queue of its own: a message is read by the other side while it is sent, on the thread of the sender. Use <see cref="JsonRpcOptions.Context"/> to run the methods of a service elsewhere.
/// </remarks>
public sealed class JsonRpcMemoryTransport : IJsonRpcTransport
{
    private readonly Direction _outgoing;
    private readonly Direction _incoming;

    private readonly Func<IDisposable, IDisposable>? _copyAttachment;

    private JsonRpcMemoryTransport(Direction outgoing, Direction incoming, int maxAttachments, Func<IDisposable, IDisposable>? copyAttachment)
    {
        _outgoing = outgoing;
        _incoming = incoming;
        _copyAttachment = copyAttachment;
        MaxAttachments = maxAttachments;
    }

    /// <summary>
    /// Creates two transports. What one sends, the other one receives. They carry no attachments.
    /// </summary>
    /// <returns>The two sides.</returns>
    public static (IJsonRpcTransport One, IJsonRpcTransport Two) CreatePair() => Create(0, null);

    /// <summary>
    /// Creates two transports that carry attachments.
    /// </summary>
    /// <param name="maxAttachments">How many attachments one message can carry.</param>
    /// <param name="copyAttachment">Makes the copy that the other side gets, as a socket does with a file descriptor. Each side disposes its own.</param>
    /// <returns>The two sides.</returns>
    public static (IJsonRpcTransport One, IJsonRpcTransport Two) CreatePair(int maxAttachments, Func<IDisposable, IDisposable> copyAttachment)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxAttachments);
        ArgumentNullException.ThrowIfNull(copyAttachment);
        return Create(maxAttachments, copyAttachment);
    }

    /// <summary>
    /// Makes the connection of an object whose methods have no attachments, for <see cref="JsonRpcOptions.CreateObjectPair"/>. The other side opens it with <see cref="OpenObject"/>.
    /// </summary>
    /// <remarks>An object that returns further objects needs the other overload. With this one, these methods fail with <see cref="JsonRpcErrorCodes.MethodNotFound"/>.</remarks>
    /// <returns>The transport of this side, and the end for the other side.</returns>
    public static (IJsonRpcTransport Own, IDisposable ForPeer) CreateObjectPair()
    {
        var (one, two) = CreatePair();
        return (one, new ObjectEnd(two));
    }

    /// <summary>
    /// Makes the connection of an object whose methods can have attachments, or return further objects.
    /// </summary>
    /// <param name="maxAttachments">How many attachments one message of the object can carry. An object that returns further objects needs at least 1.</param>
    /// <param name="copyAttachment">Makes the copy of an attachment, see <see cref="CreatePair(int, Func{IDisposable, IDisposable})"/>. It never gets the end of an object, which a memory transport carries by itself.</param>
    /// <returns>The transport of this side, and the end for the other side.</returns>
    public static (IJsonRpcTransport Own, IDisposable ForPeer) CreateObjectPair(int maxAttachments, Func<IDisposable, IDisposable> copyAttachment)
    {
        var (one, two) = CreatePair(maxAttachments, copyAttachment);
        return (one, new ObjectEnd(two));
    }

    /// <summary>
    /// Opens the other end of the connection of an object, for <see cref="JsonRpcOptions.OpenObject"/>.
    /// </summary>
    /// <param name="attachment">What <see cref="CreateObjectPair()"/> has returned on the other side.</param>
    /// <returns>The transport.</returns>
    /// <exception cref="ArgumentException">It is something else, or it was already opened or disposed.</exception>
    public static IJsonRpcTransport OpenObject(IDisposable attachment)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        return (attachment as ObjectEnd)?.Take() ?? throw new ArgumentException($"This is no end of {nameof(CreateObjectPair)} that is still open.", nameof(attachment));
    }

    /// <inheritdoc />
    public int MaxAttachments { get; }

    /// <inheritdoc />
    /// <remarks>A message to a side that has closed is lost, as with a socket. The end then comes from <see cref="ReceiveAsync"/>.</remarks>
    public ValueTask SendAsync(JsonRpcMessage message, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return ValueTask.FromCanceled(cancellationToken);
        return _outgoing.SendAsync(message.Attachments.Count == 0 ? message : message with { Attachments = CopyAttachments(message.Attachments) });
    }

    /// <inheritdoc />
    /// <remarks>Only <see cref="DisposeAsync"/> of one of the sides ends a receive that waits, and not the token.</remarks>
    public ValueTask<JsonRpcMessage?> ReceiveAsync(int maxBytes, CancellationToken cancellationToken)
        => cancellationToken.IsCancellationRequested ? ValueTask.FromCanceled<JsonRpcMessage?>(cancellationToken) : _incoming.ReceiveAsync(maxBytes);

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        _outgoing.Close(isSender: true);
        _incoming.Close(isSender: false);
        return ValueTask.CompletedTask;
    }

    private static (IJsonRpcTransport One, IJsonRpcTransport Two) Create(int maxAttachments, Func<IDisposable, IDisposable>? copyAttachment)
    {
        var first = new Direction();
        var second = new Direction();
        return (new JsonRpcMemoryTransport(first, second, maxAttachments, copyAttachment), new JsonRpcMemoryTransport(second, first, maxAttachments, copyAttachment));
    }

    private IDisposable[] CopyAttachments(IReadOnlyList<IDisposable> attachments)
    {
        if (attachments.Count > MaxAttachments) throw CreateNotSent($"The message has more than {MaxAttachments} attachments.", null);
        var copies = new IDisposable[attachments.Count];
        for (var i = 0; i < copies.Length; i++)
        {
            try
            {
                // The end of an object has only one owner, so it moves.
                copies[i] = (attachments[i] is ObjectEnd end ? new ObjectEnd(end.Take() ?? throw new ObjectDisposedException(nameof(ObjectEnd))) : _copyAttachment!(attachments[i])) ?? throw new InvalidOperationException("The copy is null.");
            }
            catch (Exception exception)
            {
                DisposeCopies(copies.AsSpan(0, i));
                throw CreateNotSent("An attachment cannot be copied.", exception);
            }
        }
        return copies;

        static JsonRpcException CreateNotSent(string message, Exception? inner) => new(JsonRpcErrorCodes.Unavailable, message, inner);
    }

    private static void DisposeCopies(ReadOnlySpan<IDisposable> copies)
    {
        foreach (var copy in copies) copy.Dispose();
    }

    /// <summary>The other end of the connection of an object, until somebody opens it. Disposing it before ends the connection.</summary>
    private sealed class ObjectEnd(IJsonRpcTransport transport) : IDisposable
    {
        private IJsonRpcTransport? _transport = transport;

        internal IJsonRpcTransport? Take() => Interlocked.Exchange(ref _transport, null);

        // This never waits.
        public void Dispose() => _ = Take()?.DisposeAsync();
    }

    /// <summary>
    /// The messages from one side to the other. The sender waits until the receiver asks for the next message, because the message lives in the buffer of the sender until then.
    /// </summary>
    private sealed class Direction : IValueTaskSource<JsonRpcMessage?>, IValueTaskSource
    {
        private readonly Lock _gate = new();

        // The receiver goes on inside of SendAsync. The sender does not go on inside of ReceiveAsync, where the receiver has not finished yet.
        private ManualResetValueTaskSourceCore<JsonRpcMessage?> _receive;
        private ManualResetValueTaskSourceCore<bool> _send = new() { RunContinuationsAsynchronously = true };
        private State _state;
        private bool _isReceiverWaiting;
        private bool _isSenderWaiting;

        /// <summary>Whether a sender has not yet read the result of <see cref="_send"/>. A reset before that would throw on the thread that continues it, where nobody can catch it.</summary>
        private bool _isSendInUse;
        private bool _isClosed;
        private bool _isSenderDisposed;
        private int _maxBytes;
        private JsonRpcMessage _message;

        private enum State
        {
            /// <summary>There is no message.</summary>
            Empty,

            /// <summary>The sender has a message, and the receiver is still busy.</summary>
            Offered,

            /// <summary>The receiver reads the message.</summary>
            Taken,
        }

        internal ValueTask SendAsync(JsonRpcMessage message)
        {
            var isReceived = false;
            var isTooLarge = false;
            var isLost = false;
            Exception? exception = null;
            lock (_gate)
            {
                if (_isSenderDisposed) exception = new ObjectDisposedException(nameof(JsonRpcMemoryTransport));
                else if (_isClosed) isLost = true;
                else if (_state != State.Empty || _isSendInUse) exception = new InvalidOperationException("The previous message is still being sent. Await each SendAsync before the next one.");
                else if (_isReceiverWaiting)
                {
                    _isReceiverWaiting = false;
                    isReceived = true;
                    isTooLarge = message.Json.Length > _maxBytes;
                    if (!isTooLarge) _state = State.Taken;
                }
                else
                {
                    _state = State.Offered;
                    _message = message;
                }
            }

            if (isLost || isTooLarge || exception is not null) DisposeCopies(message);
            if (exception is not null) throw exception;
            if (isLost) return ValueTask.CompletedTask;
            if (isTooLarge) _receive.SetException(JsonRpcException.CreateTooLarge());
            else if (isReceived) _receive.SetResult(message);

            lock (_gate)
            {
                if (_state == State.Empty) return ValueTask.CompletedTask;

                // The receiver can still read the message, so the sender must not use its buffer again.
                if (_isClosed) return ValueTask.FromException(CreateClosed());
                _send.Reset();
                _isSenderWaiting = true;
                _isSendInUse = true;
                return new ValueTask(this, _send.Version);
            }
        }

        internal ValueTask<JsonRpcMessage?> ReceiveAsync(int maxBytes)
        {
            var isSent = false;
            JsonRpcMessage? tooLarge = null;
            ValueTask<JsonRpcMessage?> result;
            lock (_gate)
            {
                if (_isReceiverWaiting) throw new InvalidOperationException("The previous message is still being received.");
                if (_state == State.Taken)
                {
                    _state = State.Empty;
                    isSent = _isSenderWaiting;
                    _isSenderWaiting = false;
                }

                if (_isClosed)
                {
                    result = default;
                }
                else if (_state == State.Offered)
                {
                    var message = _message;
                    _message = default;
                    if (message.Json.Length > maxBytes)
                    {
                        _state = State.Empty;
                        isSent = _isSenderWaiting;
                        _isSenderWaiting = false;
                        tooLarge = message;
                        result = ValueTask.FromException<JsonRpcMessage?>(JsonRpcException.CreateTooLarge());
                    }
                    else
                    {
                        _state = State.Taken;
                        result = new ValueTask<JsonRpcMessage?>(message);
                    }
                }
                else
                {
                    _receive.Reset();
                    _maxBytes = maxBytes;
                    _isReceiverWaiting = true;
                    result = new ValueTask<JsonRpcMessage?>(this, _receive.Version);
                }
            }

            if (tooLarge is { } lost) DisposeCopies(lost);
            if (isSent) _send.SetResult(true);
            return result;
        }

        internal void Close(bool isSender)
        {
            bool isReceiverWaiting, isSenderWaiting, isTaken;
            JsonRpcMessage lost;
            lock (_gate)
            {
                _isSenderDisposed |= isSender;
                if (_isClosed) return;
                _isClosed = true;
                isReceiverWaiting = _isReceiverWaiting;
                _isReceiverWaiting = false;
                isSenderWaiting = _isSenderWaiting;
                _isSenderWaiting = false;
                isTaken = _state == State.Taken;
                if (!isTaken) _state = State.Empty;
                lost = _message;
                _message = default;
            }

            DisposeCopies(lost);
            if (isReceiverWaiting) _receive.SetResult(null);
            if (!isSenderWaiting) return;
            if (isTaken) _send.SetException(CreateClosed());
            else _send.SetResult(true);
        }

        JsonRpcMessage? IValueTaskSource<JsonRpcMessage?>.GetResult(short token) => _receive.GetResult(token);

        ValueTaskSourceStatus IValueTaskSource<JsonRpcMessage?>.GetStatus(short token) => _receive.GetStatus(token);

        void IValueTaskSource<JsonRpcMessage?>.OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags) => _receive.OnCompleted(continuation, state, token, flags);

        void IValueTaskSource.GetResult(short token)
        {
            try
            {
                _send.GetResult(token);
            }
            finally
            {
                lock (_gate) _isSendInUse = false;
            }
        }

        ValueTaskSourceStatus IValueTaskSource.GetStatus(short token) => _send.GetStatus(token);

        void IValueTaskSource.OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags) => _send.OnCompleted(continuation, state, token, flags);

        /// <summary>Disposes the attachments of a message that the receiver does not get.</summary>
        private static void DisposeCopies(in JsonRpcMessage message)
        {
            // Of this transport, or none.
            if (message.Attachments is IDisposable[] copies) JsonRpcMemoryTransport.DisposeCopies(copies);
        }

        private static Exception CreateClosed() => new IOException("The other side has closed while it read the message.");
    }
}
