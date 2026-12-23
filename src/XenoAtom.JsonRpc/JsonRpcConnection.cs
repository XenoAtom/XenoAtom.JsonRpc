// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Diagnostics;
using System.Security.Cryptography;

namespace XenoAtom.JsonRpc;

/// <summary>
/// One connection between two sides. Each side can serve contracts and call those of the other one.
/// </summary>
/// <remarks>
/// <para>A connection has no thread of its own. Messages are read where the transport receives them, or on <see cref="JsonRpcOptions.Context"/>. Calls can be made from any thread.</para>
/// <para>The calls of the other side start in the order in which they arrive, and can overlap at an <c>await</c>. Each call ends exactly once: with its result, an error, its cancellation, its deadline or the end of the connection.</para>
/// </remarks>
public sealed partial class JsonRpcConnection : IJsonRpcConnectionProvider, IAsyncDisposable
{
    /// <summary>How long the end of a connection waits for the other side: until it has read what still has to be sent, or until it closes after a failed send.</summary>
    private static readonly TimeSpan s_closeTimeout = TimeSpan.FromSeconds(1);

    private static readonly AsyncLocal<JsonRpcConnection?> s_current = new();

    // It protects all fields that can change. Only the clock is read under it. It is never held during a call of the transport, a service, a converter, a timer or other code of the user:
    // with the memory transport a whole call, its method and its answer happen inside of one SendAsync.
    private readonly Lock _gate = new();

    // It only changes when it is opened, and nothing uses it before that, except its disposal.
    private IJsonRpcTransport _transport;

    /// <summary>The limit of the transport for one message. Before it is open there is none, and the calls that wait are checked then.</summary>
    private int _maxAttachments;

    /// <summary>Opens the transport, or <see langword="null"/> when the connection got an open one.</summary>
    private readonly Func<CancellationToken, ValueTask<IJsonRpcTransport>>? _connect;

    private readonly CancellationTokenSource _closedSource = new();
    private readonly CancellationTokenSource _transportSource = new();
    private readonly CancellationToken _transportToken;
    private readonly TaskCompletionSource _transportClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // The end has two parts. From _isClosing on nothing new starts, and calls of this side only wait. Then the token Closed is cancelled.
    // Only after that _hasEnded is set and the calls are ended, so a provider that listens to Closed returns another connection for all of them.
    private bool _isStarted;

    /// <summary>Whether the transport is not open yet. Until then all calls wait in the queue.</summary>
    private bool _isConnecting;
    private bool _isClosing;
    private bool _hasEnded;
    private bool _isTransportDisposed;
    private JsonRpcException? _failure;
    private JsonRpcException? _endReason;

    /// <summary>Whether the other side has sent <see cref="_failure"/>. It can also send its reason after a failure of this side, which does not change that.</summary>
    private bool _isFailureOfOtherSide;

    /// <summary>Whether <see cref="_endReason"/> is an answer to the calls: the other side has sent it, or the function that opens the transport has thrown it.</summary>
    private bool _isReasonOfOtherSide;

    /// <summary>Whether the connection ends because sending has failed. Then the other side can still give the reason.</summary>
    private bool _isFailureOfSend;

    /// <summary>Whether calls that have no other connection wait here for that reason. Not after this side has closed.</summary>
    private bool _canCallsWait;

    /// <summary>The last call of this side that the other side has started, or <see langword="null"/> when it did not tell.</summary>
    private long? _last;

    /// <summary>What happens with the transport when the connection ends.</summary>
    private enum EndMode
    {
        /// <summary>The other side is told, then the transport is disposed.</summary>
        Tell,

        /// <summary>
        /// Sending has failed, often because the other side has closed. What it sent before can still be read: answers, and <c>$/closed</c> with its reason. The open calls are decided after that.
        /// </summary>
        ReadRest,

        /// <summary>The transport is disposed at once.</summary>
        Dispose,
    }

    /// <summary>
    /// Creates a connection. It reads nothing before <see cref="Start"/>.
    /// </summary>
    /// <param name="transport">The transport. The connection owns it and disposes it.</param>
    /// <param name="options">The settings, or <see langword="null"/> for the default ones.</param>
    public JsonRpcConnection(IJsonRpcTransport transport, JsonRpcOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(transport);
        _root = this;
        _transport = transport;
        _maxAttachments = transport.MaxAttachments;
        _transportToken = _transportSource.Token;
        Options = options ?? JsonRpcOptions.Default;
        _methodsByUtf8 = _methods.GetAlternateLookup<ReadOnlySpan<byte>>();
        _contextSwitch = Options.Context is { } context ? new ContextSwitch(this, context) : null;
    }

    /// <summary>
    /// Creates a connection that opens its transport when it starts, for example a WebSocket to another computer. So an <see cref="IJsonRpcConnectionProvider"/> can return it at once.
    /// </summary>
    /// <param name="connect">
    /// Opens the transport, which the connection then owns. <see cref="Start"/> calls it once, so it must not block. The token is cancelled when the connection ends before.
    /// The function sets its own limit of time, and can try several times.
    /// </param>
    /// <param name="options">The settings, or <see langword="null"/> for the default ones.</param>
    /// <remarks>
    /// <para>Until the transport is open, calls wait, each with its own deadline. A call that ends before is never sent.</para>
    /// <para>An exception of the function ends the connection, and <see cref="Completion"/> fails. The calls that wait have certainly not run, so they go to the next connection of their provider, or fail with <see cref="JsonRpcErrorCodes.Unavailable"/>.
    /// But a <see cref="JsonRpcException"/> with another code is an answer to all of them, for example <see cref="JsonRpcErrorCodes.Denied"/>: they fail with it at once.</para>
    /// <para><see cref="CloseAsync"/> does not wait for the function. A transport that it still returns after that is disposed.</para>
    /// </remarks>
    public JsonRpcConnection(Func<CancellationToken, ValueTask<IJsonRpcTransport>> connect, JsonRpcOptions? options = null)
        : this(UnopenedTransport.Instance, options)
    {
        ArgumentNullException.ThrowIfNull(connect);
        _connect = connect;
        _isConnecting = true;
    }

    /// <summary>Gets the connection of the caller, in a method of a service and in what it awaits. Elsewhere it is <see langword="null"/>.</summary>
    public static JsonRpcConnection? Current => s_current.Value;

    /// <summary>Gets <see cref="JsonRpcOptions.State"/>.</summary>
    public object? State => Options.State;

    /// <summary>
    /// Gets a token that is cancelled as soon as the connection takes no more calls: because of <see cref="CloseAsync"/>, because the other side has closed, or because of a failure.
    /// </summary>
    /// <remarks>
    /// It is cancelled before the first open call fails or goes to another connection. So a <see cref="IJsonRpcConnectionProvider"/> that listens to it returns a new connection to the code that goes on.
    /// A callback of the token must not wait. Its exceptions are ignored.
    /// </remarks>
    public CancellationToken Closed => _closedSource.Token;

    /// <summary>
    /// Gets a task that ends when the connection has ended, none of its service methods runs anymore, and their streams and objects are disposed.
    /// It fails with a <see cref="JsonRpcException"/> when there is a reason: the one that the other side sent, a message that is not allowed, or an exception of the transport or of the function that opens it.
    /// </summary>
    public Task Completion => _completion.Task;

    internal JsonRpcOptions Options { get; }

    /// <summary>Gets why the connection has ended, for the exceptions of its calls.</summary>
    internal JsonRpcException? GetEndReason(out bool isOfOtherSide)
    {
        lock (_gate)
        {
            isOfOtherSide = _isReasonOfOtherSide;
            return _endReason;
        }
    }

    /// <summary>
    /// Offers a contract to the other side. The connection does not dispose the service.
    /// </summary>
    /// <typeparam name="T">The interface with the <see cref="JsonRpcContractAttribute"/>.</typeparam>
    /// <param name="service">The object that does the work. Several connections can share it.</param>
    /// <remarks>
    /// The other side can then also call <c>rpc.discover</c>, which returns <see cref="JsonRpcContractInfo.Description"/>. It needs no permission, because a description contains no data of the service.
    /// Its optional parameter <c>contract</c> is the name before the slash of the methods, for example <c>sample.clock.v2</c>. Without it, several contracts are merged into one document.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The connection has started, it already serves this contract, or the interface has no generated code.</exception>
    public void Serve<T>(T service) where T : class
    {
        ArgumentNullException.ThrowIfNull(service);
        Serve(JsonRpcContract<T>.Info, service);
    }

    /// <summary>
    /// Offers a contract that is only known when the program runs, for example from a list of services. Otherwise it is <see cref="Serve{T}(T)"/>.
    /// </summary>
    /// <param name="contract">The contract. See <see cref="JsonRpcContract{T}.Info"/>.</param>
    /// <param name="service">The object that does the work. It implements the interface of the contract.</param>
    /// <exception cref="ArgumentException">The object does not implement the interface of the contract.</exception>
    /// <exception cref="InvalidOperationException">The connection has started, or it already serves this contract.</exception>
    public void Serve(JsonRpcContractInfo contract, object service)
    {
        ArgumentNullException.ThrowIfNull(contract);
        ArgumentNullException.ThrowIfNull(service);
        var methods = contract.CreateServedMethods(service) ?? throw new ArgumentException($"{service.GetType()} does not implement the interface of the contract '{contract}'.", nameof(service));
        lock (_gate)
        {
            if (_isStarted || _isClosing) throw new InvalidOperationException("A contract can only be served before the connection starts.");
            foreach (var method in methods)
            {
                if (_methods.ContainsKey(method.Method.NameUtf8)) throw new InvalidOperationException($"The connection already serves the method {method.Method.Name}.");
            }
            foreach (var method in methods) _methods.Add(method.Method.NameUtf8, method);

            if (_discover is null)
            {
                _discover = new DiscoverMethod();
                _methods.Add(_discover.Method.NameUtf8, _discover);
            }
            _discover.Add(contract);
        }
    }

    /// <summary>
    /// Gets a client for a contract of the other side. Its calls go through this connection.
    /// </summary>
    /// <typeparam name="T">The interface with the <see cref="JsonRpcContractAttribute"/>.</typeparam>
    /// <returns>The client. The library does not check that the other side serves the contract: a call fails with <see cref="JsonRpcErrorCodes.MethodNotFound"/> when it does not.</returns>
    /// <remarks><see cref="JsonRpcContractInfo{T}.CreateClient"/> creates a client that can change its connection.</remarks>
    /// <exception cref="InvalidOperationException">The interface has no generated code.</exception>
    public T GetClient<T>() where T : class => JsonRpcContract<T>.Info.CreateClient(this);

    /// <summary>
    /// Starts to read messages. Calls that were made before are sent now. When the connection opens its transport itself, both happen as soon as it is open.
    /// </summary>
    /// <exception cref="InvalidOperationException">The connection has already started or ended.</exception>
    public void Start()
    {
        if (!TryBegin()) throw new InvalidOperationException(_isStarted ? "The connection has already started." : "The connection has already ended.");
    }

    /// <summary>Starts the connection.</summary>
    /// <returns><see langword="false"/> when it has already started or ended.</returns>
    private bool TryBegin()
    {
        bool isSender;
        lock (_gate)
        {
            if (_isStarted || _isClosing) return false;
            _isStarted = true;
            _isReading = !_isConnecting;

            // The calls that wait are sent before those that come now. While the transport is opened, this counts as sending, so that all calls wait.
            isSender = _isConnecting || _queue.Count > 0;
            _isSending = isSender;
        }

        if (_connect is not null)
        {
            _ = ConnectAsync(_connect);
            return true;
        }
        _ = ReadAsync();
        if (isSender) SendQueue();
        return true;
    }

    /// <summary>Opens the transport, and then starts to read and sends the calls that wait.</summary>
    private async Task ConnectAsync(Func<CancellationToken, ValueTask<IJsonRpcTransport>> connect)
    {
        IJsonRpcTransport? transport = null;
        int maxAttachments;
        try
        {
            transport = await connect(_transportToken).ConfigureAwait(false) ?? throw new InvalidOperationException("The function returned no transport.");
            maxAttachments = transport.MaxAttachments;
        }
        catch (Exception exception)
        {
            // An error with a code is an answer to all calls, as when the other side refuses them.
            var reason = exception as JsonRpcException;
            End(reason ?? new JsonRpcException(JsonRpcErrorCodes.Unavailable, "The connection could not be opened.", exception), reason, EndMode.Dispose);
            if (transport is not null) await DisposeUnusedAsync(transport).ConfigureAwait(false);
            return;
        }

        bool isTooLate;
        List<PendingCall>? refused = null;
        lock (_gate)
        {
            isTooLate = _isClosing;
            if (!isTooLate)
            {
                _transport = transport;
                _maxAttachments = maxAttachments;
                _isConnecting = false;
                _isReading = true;
                refused = RemoveCallsWithTooManyAttachments();
            }
        }

        if (isTooLate)
        {
            await DisposeUnusedAsync(transport).ConfigureAwait(false);
            return;
        }

        foreach (var call in refused ?? []) call.Refuse(AddResult.TooManyAttachments);
        _ = ReadAsync();
        SendQueue();
    }

    /// <summary>Disposes a transport that no connection uses.</summary>
    private static async Task DisposeUnusedAsync(IJsonRpcTransport transport)
    {
        try
        {
            await transport.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Nobody waits for it anymore.
        }
    }

    /// <summary>
    /// Ends the connection. The methods of services that still run are cancelled. An open call that may have run fails with <see cref="JsonRpcErrorCodes.Unavailable"/>, and one that has certainly not run goes to the next connection of its provider.
    /// </summary>
    /// <param name="reason">What to tell the other side, or <see langword="null"/>. Its <see cref="Completion"/> fails with this reason, and its open calls too, unless the code is <see cref="JsonRpcErrorCodes.Unavailable"/>.</param>
    /// <returns>
    /// A task that ends when the transport is closed. It does not wait for the methods of services, so such a method can close its own connection: use <see cref="Completion"/> to wait for them. Closing twice does nothing.
    /// </returns>
    /// <remarks>
    /// Answers and one-way calls that wait are sent first, for at most one second when the other side does not read them.
    /// It also works on a connection that was never started, for example to refuse the other side. While the transport is still opened, nothing is sent and the attempt is cancelled.
    /// </remarks>
    public ValueTask CloseAsync(JsonRpcException? reason = null)
    {
        End(null, reason, EndMode.Tell);
        return new ValueTask(_transportClosed.Task);
    }

    /// <summary>
    /// Ends the connection as <see cref="CloseAsync"/> does without a reason.
    /// </summary>
    /// <returns>A task that ends when the transport is closed.</returns>
    public ValueTask DisposeAsync() => CloseAsync();

    JsonRpcConnection IJsonRpcConnectionProvider.GetConnection() => this;

    /// <summary>Tells the application about an exception that the caller does not get.</summary>
    /// <returns>The random reference of the failure.</returns>
    internal string ReportFailure(JsonRpcMethodInfo? method, Exception exception)
    {
        var reference = RandomNumberGenerator.GetHexString(16, lowercase: true);
        try
        {
            Options.OnFailure?.Invoke(new JsonRpcFailure(this, method, reference, exception));
        }
        catch (Exception)
        {
            // There is nobody else to tell.
        }
        return reference;
    }

    /// <summary>
    /// Ends the connection. The first call decides why, except that the other side can still give the reason after a failed send.
    /// </summary>
    /// <param name="failure">What <see cref="Completion"/> fails with, or <see langword="null"/>.</param>
    /// <param name="reason">The reason: of this side, which is sent, or of the other side.</param>
    /// <param name="mode">What happens with the transport.</param>
    /// <param name="isOtherSide">Whether the other side sent <c>$/closed</c>.</param>
    /// <param name="last">The last call of this side that the other side has started, or <see langword="null"/> when it did not tell.</param>
    private void End(JsonRpcException? failure, JsonRpcException? reason, EndMode mode, bool isOtherSide = false, long? last = null)
    {
        bool isFirst, hasEnded;
        lock (_gate)
        {
            // Nobody can be told yet. A failure with a reason comes from the function that opens the transport.
            var isRefused = _isConnecting && failure is not null;
            if (_isConnecting) mode = EndMode.Dispose;

            // All under one lock: a send can fail at the same moment as $/closed is read, and must not replace its reason.
            isFirst = !_isClosing;
            hasEnded = _hasEnded;
            if (isOtherSide) _last = last;

            // A send usually fails because the other side has closed. Completion tells the same as when this was read first.
            if (isFirst || (isOtherSide && _isFailureOfSend))
            {
                // A service that waits for Completion must not pass it on as an error of its own.
                failure?.IsFromClient = true;
                _failure = failure;
                _isFailureOfOtherSide = isOtherSide && failure is not null;
            }

            // For the calls that are still open. When this side has closed first, these are only one-way calls.
            if (isFirst || (isOtherSide && reason is not null))
            {
                _endReason = reason ?? failure;
                _isReasonOfOtherSide = (isOtherSide || isRefused) && reason is not null;
            }

            if (isFirst)
            {
                _isClosing = true;
                _isFailureOfSend = mode == EndMode.ReadRest;
                _canCallsWait = _isFailureOfSend;
            }
            else if (mode == EndMode.Tell)
            {
                _canCallsWait = false;
            }
        }

        if (!isFirst)
        {
            // Before _hasEnded, the first thread goes on with this.
            if (mode == EndMode.Dispose) DisposeTransport();
            else if (mode == EndMode.ReadRest && hasEnded) ReadRest();
            return;
        }

        try
        {
            _closedSource.Cancel();
        }
        catch (AggregateException)
        {
            // From callbacks of the user.
        }

        TaskCompletionSource? pause;
        List<MessageBuffer>? dropped;
        lock (_gate)
        {
            // An answer that is ready before this is sent, also in a group. Later ones are not.
            _hasEnded = true;
            dropped = EndGroups(areSent: mode == EndMode.Tell);
            pause = _pause;
            _pause = null;
            _pauseDue = long.MaxValue;
        }
        foreach (var message in dropped ?? []) message.Release();
        pause?.TrySetResult();
        _contextSwitch?.Resume();

        switch (mode)
        {
            case EndMode.Tell:
                EndCalls(areOneWayKept: true);
                SendClosed(reason);
                break;
            case EndMode.ReadRest:
                ReadRest();
                break;
            case EndMode.Dispose:
                DisposeTransport();
                EndCalls(areOneWayKept: false);
                break;
        }
        CancelServiceCalls();
    }

    /// <summary>Sends <c>$/closed</c> after what still waits. The transport is disposed after it.</summary>
    private void SendClosed(JsonRpcException? reason)
    {
        // _lastStarted does not change anymore.
        var closed = MessageWriter.WriteClosed(reason, _lastStarted);
        if (closed.Length > Options.MaxMessageBytes)
        {
            closed.Release();
            closed = MessageWriter.WriteClosed(new JsonRpcException(reason!.Code, ""), _lastStarted);
        }

        bool isPossible, isSender = false, isTimerNeeded = false;
        lock (_gate)
        {
            // Another thread can have found meanwhile that sending fails or that the transport has ended.
            isPossible = !_isTransportDisposed && !_hasSendFailed;
            if (isPossible)
            {
                _isSendingClosed = true;
                Enqueue(new OutgoingMessage(closed));
                isTimerNeeded = RequestCloseTimer();
                isSender = !_isSending;
                _isSending = true;
            }
        }

        if (!isPossible)
        {
            closed.Release();
            ReadRest();
            return;
        }

        if (isTimerNeeded) SetTimer();
        if (isSender) SendQueue();
    }

    /// <summary>
    /// Waits after a failed send until the other side ends the transport or sends <c>$/closed</c>, but not longer than the limit. All of these dispose the transport, which decides the open calls.
    /// </summary>
    private void ReadRest()
    {
        bool isUseful, isTimerNeeded = false;
        lock (_gate)
        {
            // When this side has closed before, nobody asks for the reason anymore, except the one-way calls that could not be sent.
            isUseful = _isReading && !_isTransportDisposed && (_isFailureOfSend || _pending.Count > 0);
            if (isUseful) isTimerNeeded = RequestCloseTimer();
        }

        if (isTimerNeeded) SetTimer();
        if (isUseful) return;
        DisposeTransport();
        EndCalls(areOneWayKept: false);
    }

    /// <summary>Limits how long the end waits for the other side. Under the lock.</summary>
    private bool RequestCloseTimer()
    {
        if (_closeDue == long.MaxValue) _closeDue = GetDue(s_closeTimeout);
        return RequestTimer(_closeDue);
    }

    /// <summary>Disposes the transport, and ends the calls that are still open.</summary>
    private void DisposeTransport()
    {
        bool hasEnded;
        lock (_gate)
        {
            if (_isTransportDisposed) return;
            _isTransportDisposed = true;
            hasEnded = _hasEnded;
        }

        // Before _hasEnded, the thread that ends the connection does this after it.
        if (hasEnded) EndCalls(areOneWayKept: false);
        _ = DisposeTransportAsync();
    }

    private async Task DisposeTransportAsync()
    {
        JsonRpcException? failure = null;
        try
        {
            await _transportSource.CancelAsync().ConfigureAwait(false);
        }
        catch (AggregateException)
        {
            // From callbacks of the transport, which is disposed now.
        }

        try
        {
            await _transport.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            failure = CreateTransportFailure(exception);
        }

        ITimer? timer;
        lock (_gate)
        {
            failure?.IsFromClient = true;
            _failure ??= failure;
            _isTransportClosed = true;
            timer = _timer;
        }
        timer?.Dispose();
        _transportClosed.TrySetResult();
        CompleteWhenDone();
    }

    /// <summary>Ends <see cref="Completion"/> when the transport is closed, no method of a service runs and all its streams and objects are disposed. When this connection exists for an object, that is disposed first.</summary>
    private void CompleteWhenDone()
    {
        JsonRpcException? failure;
        IAsyncDisposable? instance;
        lock (_gate)
        {
            if (!_isTransportClosed || IsServing) return;
            failure = _failure;
            instance = _instance;
            _instance = null;
            _isDisposingInstance = instance is not null;
        }

        if (instance is not null)
        {
            // This can be any thread, for example the one that closes the connection.
            RunOnContext(static state => _ = state.Connection.DisposeInstanceAndCompleteAsync(state.Instance), (Connection: this, Instance: instance));
            return;
        }

        if (failure is null)
        {
            _completion.TrySetResult();
        }
        else if (_completion.TrySetException(failure))
        {
            // Not everybody looks at it, and this is no error of the program.
            _ = _completion.Task.Exception;
            ReportObjectFailure(failure);
        }
        _creator?.ForgetObject(this);
    }

    /// <summary>Runs code of a service on <see cref="JsonRpcOptions.Context"/>, from any thread.</summary>
    internal void RunOnContext<T>(Action<T> action, T state)
    {
        var context = Options.Context;
        if (context is not null && SynchronizationContext.Current != context)
        {
            try
            {
                context.Post(static state =>
                {
                    var (action, value) = ((Action<T>, T))state!;
                    action(value);
                }, (action, state));
                return;
            }
            catch (Exception)
            {
                // The context is dead.
            }
        }
        action(state);
    }

    private static JsonRpcException CreateTransportFailure(Exception exception)
        => exception as JsonRpcException ?? new JsonRpcException(JsonRpcErrorCodes.Unavailable, "The transport failed.", exception) { IsFromClient = true };

    /// <summary>Stands for a transport that is not open yet.</summary>
    private sealed class UnopenedTransport : IJsonRpcTransport
    {
        internal static readonly UnopenedTransport Instance = new();

        public int MaxAttachments => int.MaxValue;

        public ValueTask SendAsync(JsonRpcMessage message, CancellationToken cancellationToken) => throw new UnreachableException();

        public ValueTask<JsonRpcMessage?> ReceiveAsync(int maxBytes, CancellationToken cancellationToken) => throw new UnreachableException();

        public ValueTask DisposeAsync() => default;
    }
}
