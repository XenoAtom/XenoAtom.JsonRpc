// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Runtime.CompilerServices;
using System.Text.Json;
using XenoAtom.JsonRpc.Generated;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>A contract with streams.</summary>
internal interface IStreams
{
    IAsyncEnumerable<int> CountAsync(int count, CancellationToken cancellationToken);

    // [Idempotent]
    IAsyncEnumerable<int> WatchAsync(CancellationToken cancellationToken);

    IAsyncEnumerable<string> TextsAsync(CancellationToken cancellationToken);

    Task PingAsync(CancellationToken cancellationToken);
}

/// <summary>A service whose streams the test replaces.</summary>
internal sealed class StreamService : IStreams
{
    public Func<int, CancellationToken, IAsyncEnumerable<int>> Count { get; set; } = static (count, _) => RangeAsync(count);

    public Func<CancellationToken, IAsyncEnumerable<int>> Watch { get; set; } = static _ => throw new NotSupportedException();

    public Func<CancellationToken, IAsyncEnumerable<string>> Texts { get; set; } = static _ => throw new NotSupportedException();

    public IAsyncEnumerable<int> CountAsync(int count, CancellationToken cancellationToken) => Count(count, cancellationToken);

    /// <summary>How often <see cref="WatchAsync"/> was called.</summary>
    public int OpenCount;

    public IAsyncEnumerable<int> WatchAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref OpenCount);
        return Watch(cancellationToken);
    }

    public IAsyncEnumerable<string> TextsAsync(CancellationToken cancellationToken) => Texts(cancellationToken);

    public Task PingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>All values are there at once.</summary>
    public static async IAsyncEnumerable<int> RangeAsync(int count)
    {
        for (var i = 1; i <= count; i++) yield return i;
        await Task.CompletedTask;
    }
}

/// <summary>A stream whose values the test sends one by one. It checks how the connection uses it.</summary>
internal sealed class TestStream<T> : IAsyncEnumerable<T>, IAsyncEnumerator<T>
{
    private readonly Lock _gate = new();
    private readonly Queue<(bool HasValue, T Value, Exception? Exception)> _items = new();
    private TaskCompletionSource<bool>? _waiting;
    private int _movesRunning;
    private int _disposeCount;

    /// <summary>The token that the connection passed.</summary>
    public CancellationToken Token { get; private set; }

    /// <summary>Whether cancelling the token ends a <see cref="MoveNextAsync"/> that waits.</summary>
    public bool IsCancellable { get; init; } = true;

    public int MoveCount;

    public int DisposeCount => Volatile.Read(ref _disposeCount);

    /// <summary>The first wrong use, or <see langword="null"/>.</summary>
    public string? Error { get; private set; }

    /// <summary>Ends when the enumerator was disposed.</summary>
    public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>What the disposal waits for.</summary>
    public Task DisposeGate { get; init; } = Task.CompletedTask;

    public T Current { get; private set; } = default!;

    public void Send(T value) => Add((true, value, null));

    public void Finish() => Add((false, default!, null));

    public void Fail(Exception exception) => Add((false, default!, exception));

    /// <summary>Takes the values that nobody asked for.</summary>
    public T[] TakeRest()
    {
        lock (_gate)
        {
            var rest = _items.Where(static item => item.HasValue).Select(static item => item.Value).ToArray();
            _items.Clear();
            return rest;
        }
    }

    public IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = default)
    {
        Token = cancellationToken;
        return this;
    }

    public ValueTask<bool> MoveNextAsync()
    {
        Interlocked.Increment(ref MoveCount);
        if (Interlocked.Increment(ref _movesRunning) != 1) Error ??= "Two MoveNextAsync at once";
        if (DisposeCount > 0) Error ??= "MoveNextAsync after the disposal";
        TaskCompletionSource<bool> waiting;
        lock (_gate)
        {
            if (_items.TryDequeue(out var item))
            {
                Interlocked.Decrement(ref _movesRunning);
                if (item.Exception is not null) return ValueTask.FromException<bool>(item.Exception);
                Current = item.Value;
                return new ValueTask<bool>(item.HasValue);
            }

            _waiting = waiting = new TaskCompletionSource<bool>();
        }
        if (IsCancellable) Token.Register(Cancel);
        return new ValueTask<bool>(waiting.Task);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Increment(ref _disposeCount) != 1) Error ??= "Disposed twice";
        if (Volatile.Read(ref _movesRunning) != 0) Error ??= "Disposed while MoveNextAsync runs";
        await DisposeGate;
        Disposed.TrySetResult();
    }

    private void Cancel()
    {
        TaskCompletionSource<bool>? waiting;
        lock (_gate)
        {
            waiting = _waiting;
            _waiting = null;
        }
        if (waiting is null) return;
        Interlocked.Decrement(ref _movesRunning);
        waiting.SetCanceled(Token);
    }

    private void Add((bool HasValue, T Value, Exception? Exception) item)
    {
        TaskCompletionSource<bool>? waiting;
        lock (_gate)
        {
            waiting = _waiting;
            _waiting = null;
            if (waiting is null)
            {
                _items.Enqueue(item);
                return;
            }
        }

        Interlocked.Decrement(ref _movesRunning);
        Current = item.Value;
        if (item.Exception is not null) waiting.SetException(item.Exception);
        else waiting.SetResult(item.HasValue);
    }
}

internal sealed class StreamContract : JsonRpcContractInfo<IStreams>
{
    private static readonly JsonRpcMethodInfo s_count = new("test.stream/count", JsonRpcMethodFlags.Stream, "count");
    private static readonly JsonRpcMethodInfo s_watch = new("test.stream/watch", JsonRpcMethodFlags.Stream | JsonRpcMethodFlags.Idempotent);
    private static readonly JsonRpcMethodInfo s_texts = new("test.stream/texts", JsonRpcMethodFlags.Stream);
    private static readonly JsonRpcMethodInfo s_ping = new("test.stream/ping", JsonRpcMethodFlags.None);

    private StreamContract() : base("test.stream", 1, 0, "")
    {
    }

    public override IReadOnlyList<JsonRpcMethodInfo> Methods { get; } = [s_count, s_watch, s_texts, s_ping];

    public override string Description => "{}";

    [ModuleInitializer]
    internal static void Register() => JsonRpcContract<IStreams>.Register(new StreamContract());

    public override IStreams CreateClient(IJsonRpcConnectionProvider provider) => new Client(provider);

    public override void Invoke(IStreams service, int method, ref Utf8JsonReader json, JsonRpcCall call)
    {
        uint seen = 0;
        var count = 0;
        while (call.NextParameter(ref json, ref seen, out _)) count = json.GetInt32();
        switch (method)
        {
            case 0: call.Return(service.CountAsync(count, call.CancellationToken), JsonRpcTypes.Int32); break;
            case 1: call.Return(service.WatchAsync(call.CancellationToken), JsonRpcTypes.Int32); break;
            case 2: call.Return(service.TextsAsync(call.CancellationToken), JsonRpcTypes.String); break;
            case 3: call.Return(service.PingAsync(call.CancellationToken)); break;
        }
    }

    private sealed class Client(IJsonRpcConnectionProvider provider) : JsonRpcClient(provider), IStreams
    {
        public IAsyncEnumerable<int> CountAsync(int count, CancellationToken cancellationToken)
        {
            var request = Begin(s_count, cancellationToken);
            request.Json.WriteNumber("count"u8, count);
            return request.Stream(JsonRpcTypes.Int32);
        }

        public IAsyncEnumerable<int> WatchAsync(CancellationToken cancellationToken) => Begin(s_watch, cancellationToken).Stream(JsonRpcTypes.Int32);

        public IAsyncEnumerable<string> TextsAsync(CancellationToken cancellationToken) => Begin(s_texts, cancellationToken).Stream(JsonRpcTypes.String);

        public Task PingAsync(CancellationToken cancellationToken) => Begin(s_ping, cancellationToken).SendAsync();
    }
}
