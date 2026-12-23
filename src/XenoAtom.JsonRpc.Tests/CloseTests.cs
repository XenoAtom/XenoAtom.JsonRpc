// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using XenoAtom.JsonRpc.Tests.HandWritten;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>The end of a connection, and where its calls go.</summary>
[TestClass]
public sealed class CloseTests
{
    private static readonly JsonRpcContractInfo<IHandWritten> s_contract = JsonRpcContract<IHandWritten>.Info;

    [TestMethod]
    public async Task OpenCallsFailAndMethodsAreCancelled()
    {
        var token = default(CancellationToken);
        var gate = new TaskCompletionSource<State>();
        var pair = new Pair(new HandWrittenService { GetState = cancel => { token = cancel; return gate.Task; } });
        var call = pair.Client.GetStateAsync(default);

        await pair.ClientConnection.CloseAsync();
        var exception = await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, call);
        Assert.IsTrue(exception.MayHaveRun);
        await pair.ClientConnection.Completion.WaitAsync(Expect.Limit);
        await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, pair.Client.GetStateAsync(default));

        // The other side ends too, but waits for its method.
        Assert.IsTrue(token.IsCancellationRequested);
        Assert.IsTrue(pair.ServiceConnection.Closed.IsCancellationRequested);
        Assert.IsFalse(pair.ServiceConnection.Completion.IsCompleted);
        gate.SetResult(HandWrittenService.DefaultState);
        await pair.ServiceConnection.Completion.WaitAsync(Expect.Limit);
    }

    [TestMethod]
    public async Task CallThatTheOtherSideDidNotStartHasNotRun()
    {
        var connections = new Queue<JsonRpcConnection>();
        var (first, peer) = Peer.Connect();
        var next = new Pair();
        connections.Enqueue(first);
        connections.Enqueue(first);
        connections.Enqueue(next.ClientConnection);
        var client = s_contract.CreateClient(new Provider(connections.Dequeue));

        var started = client.GetStateAsync(default);
        var notStarted = client.SetTimeAsync(default, default);
        _ = peer.SendAsync("""{"jsonrpc":"2.0","method":"$/closed","params":{"last":1}}""");
        Assert.IsTrue((await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, started)).MayHaveRun);
        await notStarted.WaitAsync(Expect.Limit);
        Assert.IsEmpty(connections);
    }

    [TestMethod]
    [DataRow("""{"code":-32010,"message":"Denied","data":{"permission":"p"},"last":0}""", JsonRpcErrorCodes.Denied)]
    [DataRow("""{"code":7,"message":"Denied","data":{"permission":"p"}}""", 7)]
    public async Task ReasonOfTheOtherSideEndsAllCalls(string parameters, int code)
    {
        var (connection, peer) = Peer.Connect();
        var next = new Pair();
        var provider = new Provider(() => connection.Closed.IsCancellationRequested ? next.ClientConnection : connection);
        var client = s_contract.CreateClient(provider);
        var call = client.SetTimeAsync(default, default);
        var idempotent = client.AddAsync(1).AsTask();

        _ = peer.SendAsync($$"""{"jsonrpc":"2.0","method":"$/closed","params":{{parameters}}}""");
        foreach (var task in new[] { call, idempotent })
        {
            var exception = await Expect.ErrorAsync(code, task);
            Assert.AreEqual("Denied", exception.Message);
            Assert.AreEqual("p", exception.Permission);
        }
        await Expect.ErrorAsync(code, connection.Completion);
        Assert.AreEqual(2, provider.Count);
    }

    [TestMethod]
    public async Task ReasonAlsoEndsCallsThatStillWaited()
    {
        // The transport of the client is busy with the first call, so the second one waits.
        var (one, two) = JsonRpcMemoryTransport.CreatePair();
        var connection = new JsonRpcConnection(one);
        connection.Start();
        var client = connection.GetClient<IHandWritten>();
        var first = client.GetStateAsync(default);
        var second = client.GetStateAsync(default);
        _ = two.SendAsync(new JsonRpcMessage("""{"jsonrpc":"2.0","method":"$/closed","params":{"code":7,"message":"x","last":0}}"""u8.ToArray()), default);
        await Expect.ErrorAsync(7, first);
        Assert.IsFalse((await Expect.ErrorAsync(7, second)).MayHaveRun);
    }

    [TestMethod]
    [DataRow("""{"code":-32011,"message":"Restart"}""")]
    [DataRow("""{}""")]
    public async Task IdempotentCallIsSentOnceMore(string parameters)
    {
        var time = new ManualTime();
        var options = new JsonRpcOptions { TimeProvider = time };
        var (first, peer) = Peer.Connect(options);
        var (second, nextPeer) = Peer.Connect(options);
        var (third, _) = Peer.Connect(options);
        await second.GetClient<IHandWritten>().LogAsync("x", null, default);
        nextPeer.Received.Clear();
        var provider = new Provider(() => !first.Closed.IsCancellationRequested ? first : !second.Closed.IsCancellationRequested ? second : third);
        var client = s_contract.CreateClient(provider);
        var plain = client.GetStateAsync(default);
        var idempotent = client.AddAsync(3, 4).AsTask();
        peer.Received.Clear();

        time.Advance(TimeSpan.FromSeconds(1));
        _ = peer.SendAsync($$"""{"jsonrpc":"2.0","method":"$/closed","params":{{parameters}}}""");
        Assert.IsTrue((await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, plain)).MayHaveRun);
        Assert.AreEqual("""{"jsonrpc":"2.0","id":2,"method":"test.hand/add","params":{"left":3,"right":4}}""", nextPeer.Take());

        // Its deadline of 2.5 s goes on.
        time.Advance(TimeSpan.FromSeconds(1.4));
        Assert.IsFalse(idempotent.IsCompleted);
        time.Advance(TimeSpan.FromSeconds(0.2));
        Assert.IsTrue((await Expect.ErrorAsync(JsonRpcErrorCodes.DeadlineExceeded, idempotent)).MayHaveRun);

        // Not a third time.
        idempotent = client.AddAsync(5).AsTask();
        await nextPeer.CloseAsync();
        Assert.IsFalse(idempotent.IsCompleted);
        await third.CloseAsync();
        Assert.IsTrue((await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, idempotent)).MayHaveRun);
        Assert.AreEqual(5, provider.Count);
    }

    [TestMethod]
    public async Task CallChangesItsConnectionAtMostOnce()
    {
        // Never started, so nothing is ever sent.
        var connections = Enumerable.Range(0, 5).Select(_ => new JsonRpcConnection(JsonRpcMemoryTransport.CreatePair().One)).ToArray();
        var provider = new Provider(() => connections.FirstOrDefault(connection => !connection.Closed.IsCancellationRequested) ?? connections[^1]);
        var call = s_contract.CreateClient(provider).GetStateAsync(default);
        Assert.AreEqual(1, provider.Count);
        await connections[0].CloseAsync();
        Assert.AreEqual(2, provider.Count);
        Assert.IsFalse(call.IsCompleted);
        await connections[1].CloseAsync();
        Assert.IsFalse((await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, call)).MayHaveRun);
        Assert.AreEqual(2, provider.Count);
    }

    [TestMethod]
    public async Task ProviderThatOnlyHasEndedConnectionsIsAskedTwice()
    {
        var provider = new Provider(() =>
        {
            var connection = new JsonRpcConnection(JsonRpcMemoryTransport.CreatePair().One);
            _ = connection.CloseAsync();
            return connection;
        });
        await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, s_contract.CreateClient(provider).GetStateAsync(default));
        Assert.AreEqual(2, provider.Count);

        var ended = new JsonRpcConnection(JsonRpcMemoryTransport.CreatePair().One);
        await ended.DisposeAsync();
        provider = new Provider(() => ended);
        await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, s_contract.CreateClient(provider).GetStateAsync(default));

        await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, s_contract.CreateClient(new Provider(() => null!)).GetStateAsync(default));
        await Expect.ErrorAsync(9, s_contract.CreateClient(new Provider(() => throw new JsonRpcException(9, "x"))).GetStateAsync(default));
        var exception = await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, s_contract.CreateClient(new Provider(() => throw new IOException("x"))).GetStateAsync(default));
        Assert.IsInstanceOfType<IOException>(exception.InnerException);
    }

    [TestMethod]
    public async Task ClosedIsCancelledBeforeTheFirstCallFails()
    {
        var (connection, peer) = Peer.Connect();
        var next = new Pair();
        var current = connection;
        var client = s_contract.CreateClient(new Provider(() => current));
        var open = client.GetStateAsync(default);
        var wasOpen = false;
        Task<int>? during = null;
        connection.Closed.Register(() =>
        {
            wasOpen = !open.IsCompleted;

            // A call that comes now already goes on with the next connection.
            during = client.AddAsync(1).AsTask();
            current = next.ClientConnection;
        });
        connection.Closed.Register(() => throw new InvalidOperationException("ignored"));

        await peer.CloseAsync();
        Assert.IsTrue(wasOpen);
        Assert.AreEqual(2, await during!.WaitAsync(Expect.Limit));
        await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, open);
        await connection.Completion.WaitAsync(Expect.Limit);
    }

    [TestMethod]
    public async Task TransportTellsWhetherTheMessageLeft()
    {
        foreach (var isAsync in new[] { false, true })
        {
            var next = new Pair();
            var transport = new TestTransport(async _ => { if (isAsync) await Task.Yield(); throw new JsonRpcException(JsonRpcErrorCodes.Unavailable, "EPIPE"); });
            var connection = new JsonRpcConnection(transport);
            Start();
            var client = s_contract.CreateClient(new Provider(() => connection.Closed.IsCancellationRequested ? next.ClientConnection : connection));
            Assert.AreEqual(HandWrittenService.DefaultState, await client.GetStateAsync(default).WaitAsync(Expect.Limit));
            await client.LogAsync("a", null, default).AsTask().WaitAsync(Expect.Limit);
            await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, connection.Completion);
            Assert.IsTrue(transport.IsDisposed);

            transport = new TestTransport(async _ => { if (isAsync) await Task.Yield(); throw new IOException("broken"); });
            connection = new JsonRpcConnection(transport);
            Start();
            var exception = await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, client.GetStateAsync(default));
            Assert.IsTrue(exception.MayHaveRun);
            Assert.IsInstanceOfType<IOException>((await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, connection.Completion)).InnerException);

            transport = new TestTransport(async _ => { if (isAsync) await Task.Yield(); throw new JsonRpcException(1, "x") { MayHaveRun = true }; });
            connection = new JsonRpcConnection(transport);
            Start();
            Assert.IsTrue((await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, client.LogAsync("a", null, default).AsTask())).MayHaveRun);

            void Start()
            {
                // The other side has closed, and there is nothing left to read.
                var ended = transport;
                connection.Closed.Register(() => ended.End());
                connection.Start();
            }
        }
    }

    [TestMethod]
    public async Task CloseSendsWhatWaitsFirst()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sent = new List<string>();
        var transport = new TestTransport(async message =>
        {
            var text = System.Text.Encoding.UTF8.GetString(message.Json.Span);
            lock (sent) sent.Add(text);
            await gate.Task;
        });
        var connection = new JsonRpcConnection(transport);
        connection.Start();
        var client = connection.GetClient<IHandWritten>();
        var first = client.LogAsync("first", null, default).AsTask();
        var waiting = client.GetStateAsync(default);
        var second = client.LogAsync("second", null, default).AsTask();

        var close = connection.CloseAsync().AsTask();
        Assert.IsTrue(connection.Closed.IsCancellationRequested);
        Assert.IsFalse((await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, waiting)).MayHaveRun);
        Assert.IsFalse(second.IsCompleted);
        Assert.IsFalse(close.IsCompleted);
        gate.SetResult();
        await close.WaitAsync(Expect.Limit);
        await first.WaitAsync(Expect.Limit);
        await second.WaitAsync(Expect.Limit);
        Assert.HasCount(3, sent);
        StringAssert.Contains(sent[0], "first");
        StringAssert.Contains(sent[1], "second");
        StringAssert.Contains(sent[2], "$/closed");
    }

    [TestMethod]
    public async Task CloseGivesUpAfterOneSecond()
    {
        var time = new ManualTime();
        var transport = new TestTransport(_ => new ValueTask(new TaskCompletionSource().Task));
        var connection = new JsonRpcConnection(transport, new JsonRpcOptions { TimeProvider = time });
        connection.Start();
        var client = connection.GetClient<IHandWritten>();
        var first = client.LogAsync("first", null, default).AsTask();
        var second = client.LogAsync("second", null, default).AsTask();
        var close = connection.CloseAsync().AsTask();
        time.Advance(TimeSpan.FromSeconds(0.99));
        Assert.IsFalse(transport.IsDisposed);
        Assert.IsFalse(second.IsCompleted);
        time.Advance(TimeSpan.FromSeconds(0.01));
        await close.WaitAsync(Expect.Limit);
        Assert.IsTrue(transport.IsDisposed);
        Assert.IsTrue((await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, first)).MayHaveRun);
        Assert.IsFalse((await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, second)).MayHaveRun);
        await connection.Completion.WaitAsync(Expect.Limit);
    }

    [TestMethod]
    public async Task AnswerLeavesBeforeTheEnd()
    {
        // As "stop" of a service: the process closes the connection right after the answer.
        for (var i = 0; i < 200; i++)
        {
            var pair = new Pair();
            var gate = new TaskCompletionSource<State>(TaskCreationOptions.RunContinuationsAsynchronously);
            pair.Service.GetState = _ => gate.Task;
            var call = pair.Client.GetStateAsync(default);
            gate.SetResult(HandWrittenService.DefaultState);
            while (!call.IsCompleted) await Task.Yield();
            await pair.ServiceConnection.CloseAsync().AsTask().WaitAsync(Expect.Limit);
            await call;
        }
    }

    [TestMethod]
    public async Task RefusingWithoutAStart()
    {
        var (one, two) = JsonRpcMemoryTransport.CreatePair();
        var client = new JsonRpcConnection(two);
        client.Start();
        var call = client.GetClient<IHandWritten>().AddAsync(1).AsTask();
        var refusing = new JsonRpcConnection(one);
        await refusing.CloseAsync(new JsonRpcException(JsonRpcErrorCodes.Denied, "Not you")).AsTask().WaitAsync(Expect.Limit);
        Assert.AreEqual("Not you", (await Expect.ErrorAsync(JsonRpcErrorCodes.Denied, call)).Message);
        await Expect.ErrorAsync(JsonRpcErrorCodes.Denied, client.Completion);
        await refusing.Completion.WaitAsync(Expect.Limit);
        Assert.ThrowsExactly<InvalidOperationException>(refusing.Start);
    }

    [TestMethod]
    public async Task ServiceCanCloseItsConnection()
    {
        var pair = new Pair();
        pair.Service.SetTime = async (_, _) => await JsonRpcConnection.Current!.CloseAsync(new JsonRpcException(12, "Bye"));
        await Expect.ErrorAsync(12, pair.Client.SetTimeAsync(default, default));
        await pair.ServiceConnection.Completion.WaitAsync(Expect.Limit);
        await Expect.ErrorAsync(12, pair.ClientConnection.Completion);
    }

    [TestMethod]
    public async Task FailureOfAConnectionDoesNotPassThroughAService()
    {
        var transport = new TestTransport(_ => throw new JsonRpcException(9, "of the transport"));
        var broken = new JsonRpcConnection(transport);
        broken.Closed.Register(() => transport.End());
        broken.Start();
        await broken.GetClient<IHandWritten>().LogAsync("a", null, default).AsTask().ContinueWith(_ => { }, TaskScheduler.Default);
        var pair = new Pair(new HandWrittenService { SetTime = (_, _) => broken.Completion });
        await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, pair.Client.SetTimeAsync(default, default));
    }

    [TestMethod]
    public async Task ClosingTwiceWaitsForTheSameEnd()
    {
        var gate = new TaskCompletionSource();
        var transport = new SlowTransport(gate.Task);
        var connection = new JsonRpcConnection(transport);
        connection.Start();
        var closes = Enumerable.Range(0, 8).Select(_ => Task.Run(() => connection.CloseAsync().AsTask())).ToArray();
        await transport.DisposeEntered.Task.WaitAsync(Expect.Limit);
        await Task.Delay(20);
        Assert.IsFalse(closes.Any(close => close.IsCompleted));
        Assert.IsFalse(connection.Completion.IsCompleted);
        gate.SetResult();
        await Task.WhenAll(closes).WaitAsync(Expect.Limit);
        await connection.Completion.WaitAsync(Expect.Limit);
        Assert.AreEqual(1, transport.DisposeCount);
    }

    [TestMethod]
    public async Task MessageThatIsTooLargeClosesTheConnection()
    {
        var (connection, peer) = Peer.Connect(new JsonRpcOptions { MaxMessageBytes = 1024 }, new HandWrittenService());
        await peer.SendAsync(new string(' ', 1025) + "{}");
        await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, connection.Completion);
        Assert.AreEqual("""{"jsonrpc":"2.0","method":"$/closed","params":{"code":-32013,"message":"The message is too large","last":0}}""", peer.Take());
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("{")]
    [DataRow("{} {}")]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":"test.hand/getState"}x""")]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":"test.hand/getState",}""")]
    [DataRow("""{"jsonrpc":"2.0",/* no */"id":1,"method":"test.hand/getState"}""")]
    public async Task MessageThatIsNotJsonClosesTheConnection(string message)
    {
        var (connection, peer) = Peer.Connect(service: new HandWrittenService());
        _ = peer.SendAsync(message);
        Assert.AreEqual("""{"jsonrpc":"2.0","id":null,"error":{"code":-32700,"message":"The message is not JSON"}}""", peer.Take());
        Assert.AreEqual("""{"jsonrpc":"2.0","method":"$/closed","params":{"code":-32700,"message":"The message is not JSON","last":0}}""", peer.Take());
        await Expect.ErrorAsync(JsonRpcErrorCodes.ParseError, connection.Completion);
        await peer.Closed.Task.WaitAsync(Expect.Limit);
    }

    [TestMethod]
    public async Task TimerCreatedWhileClosingIsDisposed()
    {
        var creating = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var timers = new List<TrackedTimer>();
        var time = new BlockingTimerProvider(creating, release, timers);

        var connection = new JsonRpcConnection(_ => new ValueTask<IJsonRpcTransport>(new TaskCompletionSource<IJsonRpcTransport>().Task), new JsonRpcOptions { TimeProvider = time });
        connection.Start();
        var client = connection.GetClient<IHandWritten>();

        // The call enters SetTimer and waits inside CreateTimer while the connection closes completely. On a thread of its own, because it blocks: the pool belongs to all tests.
        var calling = Task.Factory.StartNew(() => client.GetStateAsync(default), default, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
        try
        {
            await creating.Task.WaitAsync(Expect.Limit);
            await connection.CloseAsync().AsTask().WaitAsync(Expect.Limit);
            await connection.Completion.WaitAsync(Expect.Limit);
        }
        finally
        {
            release.Set();
        }

        await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, calling);
        Assert.HasCount(1, timers);
        Assert.IsTrue(timers[0].IsDisposed);
    }

    private sealed class BlockingTimerProvider(TaskCompletionSource creating, ManualResetEventSlim release, List<TrackedTimer> timers) : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            creating.TrySetResult();
            release.Wait(Expect.Limit);
            var timer = new TrackedTimer();
            lock (timers) timers.Add(timer);
            return timer;
        }
    }

    private sealed class TrackedTimer : ITimer
    {
        public bool IsDisposed;

        public bool Change(TimeSpan dueTime, TimeSpan period) => !Volatile.Read(ref IsDisposed);

        public void Dispose() => Volatile.Write(ref IsDisposed, true);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class SlowTransport(Task gate) : IJsonRpcTransport
    {
        public int DisposeCount;

        public TaskCompletionSource DisposeEntered { get; } = new();

        public ValueTask SendAsync(JsonRpcMessage message, CancellationToken cancellationToken) => default;

        public ValueTask<JsonRpcMessage?> ReceiveAsync(int maxBytes, CancellationToken cancellationToken) => new(new TaskCompletionSource<JsonRpcMessage?>().Task);

        public async ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref DisposeCount);
            DisposeEntered.TrySetResult();
            await gate;
        }
    }
}
