// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace XenoAtom.JsonRpc;

/// <summary>
/// A stream of the other side. Each enumeration makes a call of its own.
/// </summary>
/// <param name="provider">Gives the connection.</param>
/// <param name="method">The method that returns the stream.</param>
/// <param name="call">The call without its beginning.</param>
/// <param name="attachments">The attachments of the call, which belong to the caller, or <see langword="null"/>.</param>
/// <param name="type">Reads a value.</param>
/// <param name="cancellationToken">The token that the method got.</param>
internal sealed class RemoteStream<T>(IJsonRpcConnectionProvider provider, JsonRpcMethodInfo method, byte[] call, IReadOnlyList<IDisposable>? attachments, JsonTypeInfo<T> type, CancellationToken cancellationToken) : IAsyncEnumerable<T>
{
    public IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = default) => new Enumerator(this, cancellationToken);

    private sealed class Enumerator : IAsyncEnumerator<T>
    {
        private readonly RemoteStream<T> _stream;
        private readonly CancellationTokenSource? _linkedSource;
        private readonly CancellationToken _cancellationToken;

        // DisposeAsync can come from another thread while MoveNextAsync runs or begins. This protects the fields that they share.
        private readonly Lock _gate = new();
        private bool _isFetching;
        private bool _isDisposed;

        // The open stream: its connection and its token. Without a token there is nothing to ask for.
        private JsonRpcConnection? _connection;
        private byte[]? _token;

        private List<T> _values = [];
        private ValueAttachments? _attachments;
        private int _next;
        private bool _isStarted;

        /// <summary>Whether the stream cannot change its connection now. Each value that arrives allows it once.</summary>
        private bool _hasMoved;

        internal Enumerator(RemoteStream<T> stream, CancellationToken cancellationToken)
        {
            _stream = stream;
            var methodToken = stream.CancellationToken;
            if (!methodToken.CanBeCanceled || methodToken == cancellationToken)
            {
                _cancellationToken = cancellationToken;
            }
            else if (!cancellationToken.CanBeCanceled)
            {
                _cancellationToken = methodToken;
            }
            else
            {
                _linkedSource = CancellationTokenSource.CreateLinkedTokenSource(methodToken, cancellationToken);
                _cancellationToken = _linkedSource.Token;
            }
        }

        public T Current { get; private set; } = default!;

        public ValueTask<bool> MoveNextAsync()
        {
            var isCancelled = _cancellationToken.IsCancellationRequested;
            lock (_gate)
            {
                if (_isDisposed) return new ValueTask<bool>(false);
                if (_isFetching) throw new InvalidOperationException("The previous MoveNextAsync has not ended.");
                if (!isCancelled)
                {
                    if (MoveInValues()) return new ValueTask<bool>(true);
                    if (_isStarted && _token is null) return new ValueTask<bool>(false);
                    _isFetching = true;
                }
            }

            if (!isCancelled) return new ValueTask<bool>(FetchAsync());
            Stop();
            return ValueTask.FromCanceled<bool>(_cancellationToken);
        }

        public ValueTask DisposeAsync()
        {
            bool isFetching;
            lock (_gate)
            {
                if (_isDisposed) return ValueTask.CompletedTask;
                _isDisposed = true;
                isFetching = _isFetching;
            }

            // When a MoveNextAsync still runs, the other side answers it now. When it waits for its first answer, it stops the stream itself.
            Stop();
            if (!isFetching) _linkedSource?.Dispose();
            return ValueTask.CompletedTask;
        }

        private bool MoveInValues()
        {
            if (_next >= _values.Count) return false;
            Current = _values[_next++];
            return true;
        }

        /// <summary>Gets values until there is one or the stream has ended. The caller has set <see cref="_isFetching"/>.</summary>
        private async Task<bool> FetchAsync()
        {
            try
            {
                while (true)
                {
                    await AskAsync().ConfigureAwait(false);
                    lock (_gate)
                    {
                        if (_isDisposed) return false;
                        if (MoveInValues()) return true;
                        if (_token is null) return false;
                    }
                }
            }
            catch (Exception) when (_isDisposed)
            {
                // The other side has answered that the stream was stopped.
                return false;
            }
            finally
            {
                bool isDisposed;
                lock (_gate)
                {
                    _isFetching = false;
                    isDisposed = _isDisposed;
                }
                if (isDisposed)
                {
                    Stop();
                    _linkedSource?.Dispose();
                }
            }
        }

        /// <summary>Makes one call for values: the one of the method, or one for the next values.</summary>
        private async Task AskAsync()
        {
            byte[]? token;
            lock (_gate)
            {
                if (_isDisposed) return;
                token = _token;
            }

            if (token is not null)
            {
                var next = new PendingValues<T>(_connection!, EnumeratorMethods.Next, MessageWriter.WriteTokenCall(EnumeratorMethods.Next, token), _stream.Type, _stream.Method, _cancellationToken)
                {
                    HasMoved = true,
                    MayHaveRun = true,

                    // Otherwise the next connection can have the values at once.
                    CanWait = !_stream.Method.IsIdempotent || _hasMoved,
                };
                next.Start();
                try
                {
                    var values = await next.Task.ConfigureAwait(false);
                    if (values.Items.Count == 0 && !values.IsFinished) throw new JsonRpcException(JsonRpcErrorCodes.InternalError, $"The answer of {_stream.Method.Name} has no values.") { IsFromClient = true };
                    SetValues(values, values.IsFinished ? null : token);
                    return;
                }
                catch (Exception exception)
                {
                    // An error of the other side has ended the stream there.
                    if (next.HasErrorAnswer)
                    {
                        lock (_gate) _token = null;
                    }
                    Stop();
                    if (next.HasErrorAnswer || _hasMoved || !_stream.Method.IsIdempotent || _isDisposed || exception is not JsonRpcException { Code: JsonRpcErrorCodes.Unavailable }) throw;
                }

                // The connection has ended. The stream begins again on the next one.
                _hasMoved = true;
            }

            bool isAgain;
            lock (_gate)
            {
                if (_isDisposed) return;
                isAgain = _isStarted;
                _isStarted = true;
            }
            var first = new PendingValues<T>(_stream.Provider, _stream.Method, MessageBuffer.FromArray(_stream.Call, _stream.Attachments is { } attachments ? new MessageAttachments(attachments) : null), _stream.Type, _stream.Method, _cancellationToken) { HasMoved = _hasMoved, MayHaveRun = isAgain };
            first.Start();
            var firstValues = await first.Task.ConfigureAwait(false);
            _hasMoved = first.HasMoved;
            _connection = first.Connection;
            SetValues(firstValues, firstValues.Token);
        }

        private void SetValues(StreamValues<T> values, byte[]? token)
        {
            if (values.Items.Count > 0) _hasMoved = false;
            lock (_gate)
            {
                _values = values.Items;
                _next = 0;
                _attachments = values.Attachments;
                _token = token;
            }
        }

        /// <summary>Tells the other side that nobody reads the stream anymore, when it is open there.</summary>
        private void Stop()
        {
            byte[]? token;
            ValueAttachments? attachments;
            int next;
            lock (_gate)
            {
                token = _token;
                _token = null;
                attachments = _attachments;
                _attachments = null;
                next = _next;
                _values = [];
                _next = 0;
                _isStarted = true;
            }

            attachments?.DisposeFrom(next);
            if (token is not null) _connection!.AbortStream(token);
        }
    }

    private IJsonRpcConnectionProvider Provider { get; } = provider;

    private JsonRpcMethodInfo Method { get; } = method;

    private byte[] Call { get; } = call;

    private IReadOnlyList<IDisposable>? Attachments { get; } = attachments;

    private JsonTypeInfo<T> Type { get; } = type;

    private CancellationToken CancellationToken { get; } = cancellationToken;
}

/// <summary>What one answer brings.</summary>
/// <param name="Items">The values.</param>
/// <param name="Token">The token as JSON when the call has opened a stream, otherwise <see langword="null"/>.</param>
/// <param name="IsFinished">Whether these are the last values of a stream that was open.</param>
/// <param name="Attachments">The attachments of the values, or <see langword="null"/>.</param>
internal readonly record struct StreamValues<T>(List<T> Items, byte[]? Token, bool IsFinished, ValueAttachments? Attachments);

/// <summary>The attachments of values that wait until the client asks for them. Those of the values that it never gets are disposed.</summary>
/// <param name="attachments">What the converters took.</param>
/// <param name="ends">For each value, how many were taken up to its end.</param>
internal sealed class ValueAttachments(ReceivedAttachments attachments, List<int> ends)
{
    internal void DisposeFrom(int value)
    {
        if (value < ends.Count) attachments.DisposeTaken(value == 0 ? 0 : ends[value - 1]);
    }
}

/// <summary>A call for values: the one that opens a stream, or <c>$/enumerator/next</c>.</summary>
internal sealed class PendingValues<T>(IJsonRpcConnectionProvider provider, JsonRpcMethodInfo method, MessageBuffer message, JsonTypeInfo<T> type, JsonRpcMethodInfo streamMethod, CancellationToken cancellationToken)
    : PendingCall(provider, method, message, cancellationToken)
{
    private readonly TaskCompletionSource<StreamValues<T>> _source = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal Task<StreamValues<T>> Task => _source.Task;

    internal override int MaxAttachments => streamMethod.MaxAttachments;

    protected override string Name => streamMethod.Name;

    protected override void SetResult(ReadOnlySpan<byte> json)
    {
        var answer = StreamAnswer.Read(json);
        var received = JsonRpcAttachments.Received;
        var ends = received is null ? null : new List<int>();
        List<T> values;
        try
        {
            values = answer.ReadValues(type, streamMethod.HasNullableResult, ends);
        }
        catch (Exception)
        {
            // The caller never learns of this stream.
            if (Method.IsStream && !answer.Token.IsEmpty) Connection!.AbortStream(answer.Token);
            throw;
        }
        var result = new StreamValues<T>(values, answer.Token.IsEmpty ? null : answer.Token.ToArray(), answer.IsFinished, received is null ? null : new ValueAttachments(received, ends!));
        if (Message.Attachments is null) _source.SetResult(result);
        else CompleteAfterHold(result);
    }

    // The lambda needs an object for what it captures, which a call without attachments must not pay for.
    private void CompleteAfterHold(StreamValues<T> result) => EndAfterHold(() => _source.SetResult(result));

    protected override void SetException(JsonRpcException exception) => _source.SetException(exception);

    protected override void SetCanceled(CancellationToken token) => _source.SetCanceled(token);
}
