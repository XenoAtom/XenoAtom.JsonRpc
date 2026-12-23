// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text;
using XenoAtom.JsonRpc.Tests.HandWritten;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>A connection that opens its transport itself. The test decides when the attempt ends, and how.</summary>
[TestClass]
public sealed class ConnectTests
{
    [TestMethod]
    public async Task CallsWaitInTheirOrder()
    {
        var attempt = new Attempt();
        var client = attempt.Client;
        var early = client.AddAsync(1).AsTask();
        Assert.IsFalse(attempt.IsStarted);
        attempt.Connection.Start();
        Assert.IsTrue(attempt.IsStarted);

        var oneWay = client.LogAsync("a", null, default).AsTask();
        Task<int> third, fourth;
        using (JsonRpcGroup.Begin())
        {
            third = client.AddAsync(3).AsTask();
            fourth = client.AddAsync(4).AsTask();
        }
        Assert.IsFalse(early.IsCompleted || oneWay.IsCompleted || third.IsCompleted);

        var sent = attempt.Succeed();
        await oneWay.WaitAsync(Expect.Limit);
        Assert.HasCount(3, sent);
        StringAssert.Contains(sent[0], "\"left\":1");
        StringAssert.Contains(sent[1], "test.hand/log");
        StringAssert.StartsWith(sent[2], "[{");
        attempt.Transport!.Deliver("""{"jsonrpc":"2.0","id":1,"result":2}""");
        attempt.Transport.Deliver("""[{"jsonrpc":"2.0","id":4,"result":5},{"jsonrpc":"2.0","id":3,"result":4}]""");
        Assert.AreEqual(2, await early.WaitAsync(Expect.Limit));
        Assert.AreEqual(4, await third.WaitAsync(Expect.Limit));
        Assert.AreEqual(5, await fourth.WaitAsync(Expect.Limit));

        // It is a normal connection from now on.
        _ = client.GetStateAsync(default);
        Assert.HasCount(4, sent);
        await attempt.Connection.CloseAsync().AsTask().WaitAsync(Expect.Limit);
        StringAssert.Contains(sent[^1], "$/closed");
        Assert.IsTrue(attempt.Transport.IsDisposed);
        await attempt.Connection.Completion.WaitAsync(Expect.Limit);
    }

    [TestMethod]
    public async Task BothSidesCanCall()
    {
        var (one, two) = JsonRpcMemoryTransport.CreatePair();
        await using var service = new JsonRpcConnection(async _ =>
        {
            await Task.Yield();
            return one;
        });
        service.Serve<IHandWritten>(new HandWrittenService());
        await using var client = new JsonRpcConnection(_ => new ValueTask<IJsonRpcTransport>(two));
        client.Serve<IStreams>(new StreamService());
        client.Start();
        service.Start();
        Assert.AreEqual(3, await client.GetClient<IHandWritten>().AddAsync(1, 2));
        CollectionAssert.AreEqual(Enumerable.Range(1, 100).ToArray(), await service.GetClient<IStreams>().CountAsync(100, default).ToListAsync());
    }

    [TestMethod]
    public async Task EachCallHasItsOwnDeadline()
    {
        var time = new ManualTime();
        var attempt = new Attempt(new JsonRpcOptions { TimeProvider = time });
        attempt.Connection.Start();
        // 2.5 seconds, and the 30 of the connection.
        var first = attempt.Client.AddAsync(1).AsTask();
        var second = attempt.Client.GetStateAsync(default);
        time.Advance(TimeSpan.FromSeconds(2));
        var third = attempt.Client.AddAsync(3).AsTask();
        Assert.IsFalse(first.IsCompleted);

        time.Advance(TimeSpan.FromSeconds(1));
        Assert.IsFalse((await Expect.ErrorAsync(JsonRpcErrorCodes.DeadlineExceeded, first)).MayHaveRun);
        Assert.IsFalse(second.IsCompleted || third.IsCompleted);

        // The call that has ended does not leave, and the other side does not hear of it.
        var sent = attempt.Succeed();
        Assert.HasCount(2, sent);
        StringAssert.Contains(sent[0], "getState");
        StringAssert.Contains(sent[1], "\"left\":3");

        // The deadlines go on.
        time.Advance(TimeSpan.FromSeconds(2));
        Assert.IsTrue((await Expect.ErrorAsync(JsonRpcErrorCodes.DeadlineExceeded, third)).MayHaveRun);
        Assert.IsFalse(second.IsCompleted);
        await attempt.Connection.CloseAsync();
    }

    [TestMethod]
    public async Task CancelledCallDoesNotLeave()
    {
        var attempt = new Attempt();
        attempt.Connection.Start();
        using var cancellation = new CancellationTokenSource();
        var call = attempt.Client.GetStateAsync(cancellation.Token);
        var stream = attempt.Connection.GetClient<IStreams>().CountAsync(1, cancellation.Token).ToListAsync(CancellationToken.None).AsTask();
        await cancellation.CancelAsync();
        await Expect.CancelledAsync(call);
        await Expect.CancelledAsync(stream);
        Assert.HasCount(0, attempt.Succeed());
        await attempt.Connection.CloseAsync();
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FailedAttemptMovesTheCalls(bool isSynchronous)
    {
        var next = new Pair();
        var failure = new IOException("No network");
        var attempt = new Attempt();
        var connection = isSynchronous ? new JsonRpcConnection(_ => throw failure) : attempt.Connection;
        var provider = new Provider(() => connection.Closed.IsCancellationRequested ? next.ClientConnection : connection);
        var client = JsonRpcContract<IHandWritten>.Info.CreateClient(provider);

        // Neither of them is idempotent.
        var state = client.GetStateAsync(default);
        var oneWay = client.LogAsync("a", null, default).AsTask();
        connection.Start();
        if (!isSynchronous)
        {
            Assert.IsFalse(state.IsCompleted);
            attempt.Fail(failure);
        }
        Assert.AreEqual(HandWrittenService.DefaultState, await state.WaitAsync(Expect.Limit));
        await oneWay.WaitAsync(Expect.Limit);
        var exception = await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, connection.Completion);
        Assert.AreSame(failure, exception.InnerException);
    }

    [TestMethod]
    public async Task FailedAttemptWithoutAnotherConnection()
    {
        var failure = new IOException("No network");
        var attempt = new Attempt();
        attempt.Connection.Start();
        var waiting = attempt.Client.GetStateAsync(default);
        attempt.Fail(failure);
        foreach (var call in new[] { waiting, attempt.Client.GetStateAsync(default) })
        {
            var exception = await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, call);
            Assert.IsFalse(exception.MayHaveRun);
            Assert.AreSame(failure, exception.InnerException?.InnerException);
        }
        await attempt.Connection.CloseAsync().AsTask().WaitAsync(Expect.Limit);
    }

    [TestMethod]
    public async Task FunctionWithoutATransportIsAFailure()
    {
        var connection = new JsonRpcConnection(_ => new ValueTask<IJsonRpcTransport>((IJsonRpcTransport)null!));
        connection.Start();
        Assert.IsInstanceOfType<InvalidOperationException>((await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, connection.Completion)).InnerException);

        Assert.AreEqual("connect", Assert.ThrowsExactly<ArgumentNullException>(() => new JsonRpcConnection((Func<CancellationToken, ValueTask<IJsonRpcTransport>>)null!)).ParamName);
    }

    [TestMethod]
    [DataRow(JsonRpcErrorCodes.Denied)]
    [DataRow(JsonRpcErrorCodes.Unavailable)]
    public async Task FunctionCanRefuseTheCalls(int code)
    {
        var next = new Pair();
        var attempt = new Attempt();
        var connection = attempt.Connection;
        var client = JsonRpcContract<IHandWritten>.Info.CreateClient(new Provider(() => connection.Closed.IsCancellationRequested ? next.ClientConnection : connection));
        connection.Start();
        var waiting = client.GetStateAsync(default);
        attempt.Fail(new JsonRpcException(code, "Not paired"));

        // As with a reason of the other side, only Unavailable lets the calls go on.
        if (code == JsonRpcErrorCodes.Unavailable)
        {
            Assert.AreEqual(HandWrittenService.DefaultState, await waiting.WaitAsync(Expect.Limit));
        }
        else
        {
            foreach (var call in new[] { waiting, attempt.Client.GetStateAsync(default) })
            {
                var exception = await Expect.ErrorAsync(code, call);
                Assert.AreEqual("Not paired", exception.Message);
                Assert.IsFalse(exception.MayHaveRun);
            }
        }
        Assert.AreEqual("Not paired", (await Expect.ErrorAsync(code, connection.Completion)).Message);
    }

    [TestMethod]
    public async Task RefusalAfterTheCloseChangesNothing()
    {
        var attempt = new Attempt();
        attempt.Connection.Start();
        await attempt.Connection.CloseAsync().AsTask().WaitAsync(Expect.Limit);
        attempt.Fail(new JsonRpcException(JsonRpcErrorCodes.Denied, "Not paired"));
        await attempt.Connection.Completion.WaitAsync(Expect.Limit);
        await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, attempt.Client.GetStateAsync(default));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CloseDoesNotWaitForTheAttempt(bool isFailing)
    {
        // The attempt ignores its token, and the clock stands still.
        var attempt = new Attempt(new JsonRpcOptions { TimeProvider = new ManualTime() });
        attempt.Connection.Start();
        var call = attempt.Client.GetStateAsync(default);
        var oneWay = attempt.Client.LogAsync("a", null, default).AsTask();
        Assert.IsFalse(attempt.Token.IsCancellationRequested);

        await attempt.Connection.CloseAsync(new JsonRpcException(JsonRpcErrorCodes.WrongState, "Enough")).AsTask().WaitAsync(Expect.Limit);
        await attempt.Connection.Completion.WaitAsync(Expect.Limit);
        Assert.IsTrue(attempt.Token.IsCancellationRequested);
        foreach (var task in new[] { call, oneWay }) Assert.IsFalse((await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, task)).MayHaveRun);

        // What comes later is not used.
        if (isFailing)
        {
            attempt.Fail(new IOException());
        }
        else
        {
            Assert.HasCount(0, attempt.Succeed());
            Assert.IsTrue(attempt.Transport!.IsDisposed);
        }
        Assert.IsTrue(attempt.Connection.Completion.IsCompletedSuccessfully);
    }

    [TestMethod]
    public async Task TransportThatFailsAfterItsOpeningIsDisposed()
    {
        var transport = new TestTransport(static _ => ValueTask.CompletedTask) { GetMaxAttachments = static () => throw new IOException("lost") };
        var connection = new JsonRpcConnection(_ => new ValueTask<IJsonRpcTransport>(transport));
        var call = connection.GetClient<IHandWritten>().GetStateAsync(default);
        connection.Start();
        Assert.IsFalse((await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, call)).MayHaveRun);
        var error = await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, connection.Completion);
        Assert.AreEqual("lost", error.InnerException!.Message);
        Assert.IsTrue(transport.IsDisposed);
    }

    [TestMethod]
    public async Task ClosedBeforeTheStart()
    {
        var attempt = new Attempt();
        var call = attempt.Client.GetStateAsync(default);
        await attempt.Connection.DisposeAsync().AsTask().WaitAsync(Expect.Limit);
        await attempt.Connection.Completion.WaitAsync(Expect.Limit);
        await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, call);
        Assert.IsFalse(attempt.IsStarted);
        Assert.ThrowsExactly<InvalidOperationException>(attempt.Connection.Start);
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task CloseAndSuccessAtTheSameTime()
    {
        var deliveredCount = 0;
        for (var round = 0; round < 3000; round++)
        {
            var attempt = new Attempt(isInline: false);
            attempt.Connection.Start();
            var calls = Enumerable.Range(0, 3).Select(i => attempt.Client.LogAsync("a", null, default).AsTask()).ToArray();
            using var barrier = new Barrier(2);
            var success = Task.Run(() =>
            {
                barrier.SignalAndWait();
                return attempt.Succeed();
            });
            barrier.SignalAndWait();
            if (round % 3 > 0) Thread.SpinWait(round % 100);
            await attempt.Connection.CloseAsync().AsTask().WaitAsync(Expect.Limit);
            await attempt.Connection.Completion.WaitAsync(Expect.Limit);
            await success;
            Assert.IsTrue(SpinWait.SpinUntil(() => attempt.Transport!.IsDisposed, Expect.Limit));

            // Each call has left, or has certainly not run.
            foreach (var call in calls)
            {
                await call.WaitAsync(Expect.Limit).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if (call.IsFaulted) Assert.IsFalse(((JsonRpcException)call.Exception.InnerException!).MayHaveRun);
            }
            var count = calls.Count(static call => call.IsCompletedSuccessfully);
            Assert.AreEqual(count, attempt.Sent.Count(static message => message.Contains("test.hand/log")));
            if (count > 0) deliveredCount++;
        }
        Assert.IsGreaterThan(0, deliveredCount);
    }

    [TestMethod]
    public async Task EndedCallsLeaveTheirRoomInTheQueue()
    {
        var time = new ManualTime();
        var attempt = new Attempt(new JsonRpcOptions { TimeProvider = time, MaxQueuedBytes = 1024 });
        attempt.Connection.Start();
        var text = new string('a', 300);
        var kept = attempt.Client.LogAsync("kept", null, default).AsTask();
        using var cancellation = new CancellationTokenSource();
        var first = attempt.Client.LogAsync(text, null, cancellation.Token).AsTask();
        Task second, third;
        using (JsonRpcGroup.Begin())
        {
            second = attempt.Client.LogAsync(text, null, cancellation.Token).AsTask();
            third = attempt.Client.LogAsync("third", null, default).AsTask();
        }
        await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, attempt.Client.LogAsync(text, null, default).AsTask());

        await cancellation.CancelAsync();
        await Expect.CancelledAsync(first);
        await Expect.CancelledAsync(second);
        var fourth = attempt.Client.LogAsync(text, null, default).AsTask();
        Assert.IsFalse(fourth.IsCompleted);
        var sent = attempt.Succeed();
        await Task.WhenAll(kept, third, fourth).WaitAsync(Expect.Limit);
        Assert.HasCount(3, sent);
        StringAssert.Contains(sent[0], "kept");
        StringAssert.Contains(sent[1], "third");
        await attempt.Connection.CloseAsync();

        // The same after deadlines, for longer than the queue could hold.
        attempt = new Attempt(new JsonRpcOptions { TimeProvider = time, MaxQueuedBytes = 1024 });
        attempt.Connection.Start();
        for (var i = 0; i < 100; i++)
        {
            var call = attempt.Client.FindAsync(StateKind.Current, new Query(text), null, [], default);
            time.Advance(TimeSpan.FromSeconds(31));
            await Expect.ErrorAsync(JsonRpcErrorCodes.DeadlineExceeded, call);
        }
        Assert.HasCount(0, attempt.Succeed());
        await attempt.Connection.CloseAsync();
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task LimitOfAttachmentsIsKnownLater(bool isGroupSentLater)
    {
        var all = new Handles();
        var (one, two) = JsonRpcMemoryTransport.CreatePair(1, static attachment => ((Handle)attachment).Copy());
        var service = new FileService(all);
        await using var serviceConnection = new JsonRpcConnection(one);
        serviceConnection.Serve<IFiles>(service);
        serviceConnection.Start();
        var source = new TaskCompletionSource<IJsonRpcTransport>();
        await using var connection = new JsonRpcConnection(_ => new ValueTask<IJsonRpcTransport>(source.Task));
        connection.Start();
        var client = connection.GetClient<IFiles>();
        using (var first = all.Create("a"))
        using (var second = all.Create("b"))
        {
            var tooMany = client.ReadAsync(first, second, default);
            Task log, other, ping;
            using (JsonRpcGroup.Begin())
            {
                log = client.LogAsync(first, default).AsTask();
                other = client.LogAsync(second, default).AsTask();
                ping = client.PingAsync(default);
                // Everything below happens on this thread, before the group is sent.
                if (isGroupSentLater) source.SetResult(two);
            }
            if (!isGroupSentLater) source.SetResult(two);

            Assert.IsFalse((await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, tooMany)).MayHaveRun);
            await Task.WhenAll(log, other, ping).WaitAsync(Expect.Limit);
            Assert.IsFalse(connection.Closed.IsCancellationRequested);
        }
        CollectionAssert.AreEquivalent(new[] { "log a", "log b" }, service.Calls.ToArray());
        all.AssertDisposedOnce();
    }

    /// <summary>One attempt to open a transport, with the connection that waits for it.</summary>
    private sealed class Attempt
    {
        private readonly TaskCompletionSource<IJsonRpcTransport> _source;

        /// <param name="options">The settings of the connection.</param>
        /// <param name="isInline">Whether everything that follows the end of the attempt happens before <see cref="Succeed"/> returns.</param>
        public Attempt(JsonRpcOptions? options = null, bool isInline = true)
        {
            _source = new(isInline ? TaskCreationOptions.None : TaskCreationOptions.RunContinuationsAsynchronously);
            Connection = new JsonRpcConnection(token =>
            {
                Assert.IsFalse(IsStarted, "The function was called twice.");
                IsStarted = true;
                Token = token;
                return new ValueTask<IJsonRpcTransport>(_source.Task);
            }, options);
            Client = Connection.GetClient<IHandWritten>();
        }

        public JsonRpcConnection Connection { get; }

        public IHandWritten Client { get; }

        public bool IsStarted { get; private set; }

        public CancellationToken Token { get; private set; }

        public TestTransport? Transport { get; private set; }

        /// <summary>What the connection has sent.</summary>
        public List<string> Sent { get; } = [];

        public List<string> Succeed()
        {
            Transport = new TestTransport(message =>
            {
                Sent.Add(Encoding.UTF8.GetString(message.Json.Span));
                return ValueTask.CompletedTask;
            });
            _source.SetResult(Transport);
            return Sent;
        }

        public void Fail(Exception exception) => _source.SetException(exception);
    }
}
