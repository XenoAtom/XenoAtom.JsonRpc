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
/// <param name="type">Reads a value.</param>
/// <param name="cancellationToken">The token that the method got.</param>
internal sealed class RemoteStream<T>(IJsonRpcConnectionProvider provider, JsonRpcMethodInfo method, byte[] call, JsonTypeInfo<T> type, CancellationToken cancellationToken) : IAsyncEnumerable<T>
{
    public IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = default) => new Enumerator(this, cancellationToken);

    private sealed class Enumerator : IAsyncEnumerator<T>
    {
        private readonly RemoteStream<T> _stream;
        private readonly CancellationTokenSource? _linkedSource;
        private readonly CancellationToken _cancellationToken;

        // It only protects the few fields that DisposeAsync shares with a MoveNextAsync that still runs.
        private readonly Lock _gate = new();
        private bool _isFetching;
        private bool _isDisposed;

        // The open stream: its connection and its token. Without a token there is nothing to ask for.
        private JsonRpcConnection? _connection;
        private byte[]? _token;

        private List<T> _values = [];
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
            if (_isDisposed) return new ValueTask<bool>(false);
            if (_isFetching) throw new InvalidOperationException("The previous MoveNextAsync has not ended.");
            if (_cancellationToken.IsCancellationRequested)
            {
                Stop();
                return ValueTask.FromCanceled<bool>(_cancellationToken);
            }

            if (MoveInValues()) return new ValueTask<bool>(true);
            if (_isStarted && _token is null) return new ValueTask<bool>(false);
            return new ValueTask<bool>(FetchAsync());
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

        /// <summary>Gets values until there is one or the stream has ended.</summary>
        private async Task<bool> FetchAsync()
        {
            lock (_gate) _isFetching = true;
            try
            {
                while (true)
                {
                    await AskAsync().ConfigureAwait(false);
                    lock (_gate)
                    {
                        if (_isDisposed) return false;
                    }
                    if (MoveInValues()) return true;
                    if (_token is null) return false;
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
            JsonRpcConnection? ended = null;
            if (_token is { } token)
            {
                var connection = _connection!;
                var next = new PendingValues<T>(connection, EnumeratorMethods.Next, MessageWriter.WriteTokenCall(EnumeratorMethods.Next, token), _stream.Type, _stream.Method, _cancellationToken) { HasMoved = true, MayHaveRun = true };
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
                    if (next.HasErrorAnswer) _token = null;
                    Stop();
                    if (next.HasErrorAnswer || _hasMoved || !_stream.Method.IsIdempotent || _isDisposed || exception is not JsonRpcException { Code: JsonRpcErrorCodes.Unavailable }) throw;
                }

                // The connection has ended. The stream begins again on the next one.
                _hasMoved = true;
                ended = connection;
            }

            _isStarted = true;
            var first = new PendingValues<T>(_stream.Provider, _stream.Method, MessageBuffer.FromArray(_stream.Call), _stream.Type, _stream.Method, _cancellationToken) { HasMoved = _hasMoved, MayHaveRun = ended is not null };
            first.Start(ended);
            var firstValues = await first.Task.ConfigureAwait(false);
            _hasMoved = first.HasMoved;
            _connection = first.Connection;
            SetValues(firstValues, firstValues.Token);
        }

        private void SetValues(StreamValues<T> values, byte[]? token)
        {
            _values = values.Items;
            _next = 0;
            if (values.Items.Count > 0) _hasMoved = false;
            lock (_gate) _token = token;
        }

        /// <summary>Tells the other side that nobody reads the stream anymore, when it is open there.</summary>
        private void Stop()
        {
            byte[]? token;
            lock (_gate)
            {
                token = _token;
                _token = null;
            }

            _isStarted = true;
            _values = [];
            _next = 0;
            if (token is not null) _connection!.AbortStream(token);
        }
    }

    private IJsonRpcConnectionProvider Provider { get; } = provider;

    private JsonRpcMethodInfo Method { get; } = method;

    private byte[] Call { get; } = call;

    private JsonTypeInfo<T> Type { get; } = type;

    private CancellationToken CancellationToken { get; } = cancellationToken;
}

/// <summary>What one answer brings.</summary>
/// <param name="Items">The values.</param>
/// <param name="Token">The token as JSON when the call has opened a stream, otherwise <see langword="null"/>.</param>
/// <param name="IsFinished">Whether these are the last values of a stream that was open.</param>
internal readonly record struct StreamValues<T>(List<T> Items, byte[]? Token, bool IsFinished);

/// <summary>A call for values: the one that opens a stream, or <c>$/enumerator/next</c>.</summary>
internal sealed class PendingValues<T>(IJsonRpcConnectionProvider provider, JsonRpcMethodInfo method, MessageBuffer message, JsonTypeInfo<T> type, JsonRpcMethodInfo streamMethod, CancellationToken cancellationToken)
    : PendingCall(provider, method, message, cancellationToken)
{
    private readonly TaskCompletionSource<StreamValues<T>> _source = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal Task<StreamValues<T>> Task => _source.Task;

    protected override string Name => streamMethod.Name;

    protected override void SetResult(ReadOnlySpan<byte> json)
    {
        var answer = StreamAnswer.Read(json);
        List<T> values;
        try
        {
            values = answer.ReadValues(type, streamMethod.HasNullableResult);
        }
        catch (Exception)
        {
            // The caller never learns of this stream.
            if (Method.IsStream && !answer.Token.IsEmpty) Connection!.AbortStream(answer.Token);
            throw;
        }
        _source.SetResult(new StreamValues<T>(values, answer.Token.IsEmpty ? null : answer.Token.ToArray(), answer.IsFinished));
    }

    protected override void SetException(JsonRpcException exception) => _source.SetException(exception);

    protected override void SetCanceled(CancellationToken token) => _source.SetCanceled(token);
}
