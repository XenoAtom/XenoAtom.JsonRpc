// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text;
using XenoAtom.JsonRpc.Tests.HandWritten;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>
/// Sending fails, usually because the other side has closed. What it sent before can still be read, as from a socket with SOCK_SEQPACKET.
/// </summary>
[TestClass]
public sealed class FailedSendTests
{
    private const string Refusal = """{"jsonrpc":"2.0","method":"$/closed","params":{"code":-32010,"message":"Not you","data":{"permission":"melody.time"},"last":0}}""";

    [TestMethod]
    [Timeout(60_000)]
    public async Task WhatTheOtherSideSentBeforeItClosedIsStillRead()
    {
        // The other side answers the first call, sends $/closed and closes. The connection has not read this yet when it sends the third call.
        var old = new OldConnection();
        var answered = old.Client.AddAsync(1, 2).AsTask();
        var notStarted = old.Client.SetTimeAsync(default, default);
        old.Failure = OldConnection.Refused;
        var refused = old.Client.SetTimeAsync(default, default);

        // New calls already go to the next connection, and the open ones are not decided yet.
        Assert.IsTrue(old.Connection.Closed.IsCancellationRequested);
        Assert.IsFalse(answered.IsCompleted || notStarted.IsCompleted || refused.IsCompleted);
        Assert.AreEqual(0, old.NextSetTimeCount);

        old.Transport.Deliver("""{"jsonrpc":"2.0","id":1,"result":3}""");
        Assert.AreEqual(3, await answered.WaitAsync(Expect.Limit));
        Assert.IsFalse(notStarted.IsCompleted || refused.IsCompleted);

        old.Transport.Deliver("""{"jsonrpc":"2.0","method":"$/closed","params":{"last":1}}""");
        await notStarted.WaitAsync(Expect.Limit);
        await refused.WaitAsync(Expect.Limit);
        Assert.AreEqual(2, old.NextSetTimeCount);
        Assert.AreEqual(0, old.NextAddCount, "The answered call ran a second time.");
        Assert.HasCount(3, old.Sent);

        // The other side has closed without a reason. It must not matter whether a send failed before this was read.
        await old.Connection.Completion.WaitAsync(Expect.Limit);
        Assert.IsTrue(old.Transport.IsDisposed);
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task TheReasonOfARefusalReachesTheFirstCall()
    {
        var old = new OldConnection { Failure = OldConnection.Refused };
        var call = old.Client.SetTimeAsync(default, default);
        var oneWay = old.Client.LogAsync("a", null, default).AsTask();
        old.Transport.Deliver(Refusal);

        foreach (var task in new[] { call, old.Connection.Completion })
        {
            var exception = await Expect.ErrorAsync(JsonRpcErrorCodes.Denied, task);
            Assert.AreEqual("Not you", exception.Message);
            Assert.AreEqual("melody.time", exception.Permission);
            Assert.IsFalse(exception.MayHaveRun);
        }

        // It came after the failure, so it never belonged to this connection.
        await oneWay.WaitAsync(Expect.Limit);
        Assert.AreEqual(1, old.NextLogCount);
        Assert.AreEqual(0, old.NextSetTimeCount);
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task TheReasonWinsWhenItIsReadWhileTheSendFails()
    {
        // The read loop gets $/closed on another thread, at about the moment when the send of the first call fails.
        // The time stands still: on a busy computer, reading can take longer than the second after which the connection gives up.
        var options = new JsonRpcOptions { TimeProvider = new ManualTime() };
        var results = new Dictionary<string, int>();
        for (var i = 0; i < 20_000; i++)
        {
            var transport = new TestTransport(_ => throw new JsonRpcException(JsonRpcErrorCodes.Unavailable, "EPIPE"));
            var connection = new JsonRpcConnection(transport, options);
            connection.Start();
            var client = connection.GetClient<IHandWritten>();
            transport.Deliver(Refusal);
            Thread.SpinWait(i % 100);
            var call = client.SetTimeAsync(default, default);
            foreach (var task in new[] { call, connection.Completion })
            {
                var exception = await Assert.ThrowsExactlyAsync<JsonRpcException>(() => task.WaitAsync(Expect.Limit));
                var result = $"{(task == call ? "call" : "Completion")} {exception.Code} {exception.Permission} {exception.Message}";
                results[result] = results.GetValueOrDefault(result) + 1;
            }
        }
        CollectionAssert.AreEquivalent(new[] { "call -32010 melody.time Not you", "Completion -32010 melody.time Not you" }, results.Keys, string.Join('\n', results));
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task CallAfterARefusalGetsTheReason()
    {
        var old = new OldConnection();
        old.Transport.Deliver(Refusal);
        await Expect.ErrorAsync(JsonRpcErrorCodes.Denied, old.Connection.Completion);

        // The provider has only this connection, or gets refused each time.
        foreach (var provider in new IJsonRpcConnectionProvider[] { old.Connection, new Provider(() => Refuse(new OldConnection())) })
        {
            var exception = await Expect.ErrorAsync(JsonRpcErrorCodes.Denied, JsonRpcContract<IHandWritten>.Info.CreateClient(provider).SetTimeAsync(default, default));
            Assert.AreEqual("Not you", exception.Message);
            Assert.AreEqual("melody.time", exception.Permission);
            Assert.IsFalse(exception.MayHaveRun);
        }

        // A provider that has another connection is asked first.
        await old.Client.SetTimeAsync(default, default).WaitAsync(Expect.Limit);
        Assert.AreEqual(1, old.NextSetTimeCount);
        Assert.IsEmpty(old.Sent);

        static JsonRpcConnection Refuse(OldConnection connection)
        {
            connection.Transport.Deliver(Refusal);
            Assert.IsTrue(connection.Connection.Closed.WaitHandle.WaitOne(Expect.Limit));
            return connection.Connection;
        }
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task ReasonUnavailableLetsTheCallsGoOn()
    {
        var old = new OldConnection { Failure = OldConnection.Refused };
        var call = old.Client.SetTimeAsync(default, default);
        old.Transport.Deliver("""{"jsonrpc":"2.0","method":"$/closed","params":{"code":-32011,"message":"Restart","last":0}}""");
        await call.WaitAsync(Expect.Limit);
        Assert.AreEqual(1, old.NextSetTimeCount);
        Assert.AreEqual("Restart", (await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, old.Connection.Completion)).Message);
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task ReadingEndsAfterOneSecond()
    {
        var old = new OldConnection();
        var sent = old.Client.SetTimeAsync(default, default);
        old.Failure = OldConnection.Refused;
        var refused = old.Client.SetTimeAsync(default, default);

        old.Time.Advance(TimeSpan.FromSeconds(0.99));
        Assert.IsFalse(old.Transport.IsDisposed);
        Assert.IsFalse(sent.IsCompleted || refused.IsCompleted);
        old.Time.Advance(TimeSpan.FromSeconds(0.01));
        Assert.IsTrue(old.Transport.IsDisposed);
        var exception = await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, sent);
        Assert.IsTrue(exception.MayHaveRun);
        Assert.AreEqual("EPIPE", exception.InnerException?.Message);
        await refused.WaitAsync(Expect.Limit);
        Assert.AreEqual("EPIPE", (await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, old.Connection.Completion)).Message);
        Assert.HasCount(2, old.Sent);
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task CallMovesOnceAndItsDeadlineGoesOn()
    {
        var old = new OldConnection { Failure = OldConnection.Refused };
        old.NextService.Add = (_, _, _) => new ValueTask<int>(new TaskCompletionSource<int>().Task);

        // The deadline of this method is 2.5 s, of which the old connection takes one.
        var call = old.Client.AddAsync(1).AsTask();
        old.Time.Advance(TimeSpan.FromSeconds(1));
        old.Time.Advance(TimeSpan.FromSeconds(1.49));
        Assert.IsFalse(call.IsCompleted);
        old.Time.Advance(TimeSpan.FromSeconds(0.01));
        await Expect.ErrorAsync(JsonRpcErrorCodes.DeadlineExceeded, call);

        // The second connection refuses it too.
        var first = new OldConnection { Failure = OldConnection.Refused };
        var second = new OldConnection { Failure = OldConnection.Refused };
        var provider = new Provider(() => first.Connection.Closed.IsCancellationRequested ? second.Connection : first.Connection);
        call = JsonRpcContract<IHandWritten>.Info.CreateClient(provider).AddAsync(1).AsTask();
        first.Transport.End();
        await second.WaitForClosedAsync();
        second.Transport.End();
        Assert.IsFalse((await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, call)).MayHaveRun);
        Assert.AreEqual(2, provider.Count);
    }

    [TestMethod]
    [Timeout(60_000)]
    [DataRow(null, true, true)]
    [DataRow(0, false, false)]
    [DataRow(1, true, false)]
    [DataRow(2, true, true)]
    public async Task OtherExceptionMeansThatTheMessageMayHaveLeft(int? last, bool mayFirstHaveRun, bool maySecondHaveRun)
    {
        var old = new OldConnection();
        var first = old.Client.SetTimeAsync(default, default);
        old.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        old.Failure = new IOException("broken");
        var second = old.Client.SetTimeAsync(default, default);
        var waiting = old.Client.SetTimeAsync(default, default);
        old.Gate.SetResult();
        await old.WaitForClosedAsync();
        if (last is not null) old.Transport.Deliver($$$"""{"jsonrpc":"2.0","method":"$/closed","params":{"last":{{{last}}}}}""");
        old.Transport.End();

        await CheckAsync(first, mayFirstHaveRun);
        await CheckAsync(second, maySecondHaveRun);
        await waiting.WaitAsync(Expect.Limit);
        Assert.AreEqual(1 + (mayFirstHaveRun ? 0 : 1) + (maySecondHaveRun ? 0 : 1), old.NextSetTimeCount);
        Assert.HasCount(2, old.Sent);
        if (last is null) Assert.IsInstanceOfType<IOException>((await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, old.Connection.Completion)).InnerException);
        else await old.Connection.Completion.WaitAsync(Expect.Limit);

        static async Task CheckAsync(Task call, bool mayHaveRun)
        {
            if (mayHaveRun) Assert.IsTrue((await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, call)).MayHaveRun);
            else await call.WaitAsync(Expect.Limit);
        }
    }

    [TestMethod]
    [Timeout(60_000)]
    [DataRow(true)]
    [DataRow(false)]
    public async Task OneWayCalls(bool isRefused)
    {
        var old = new OldConnection { Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), Failure = isRefused ? OldConnection.Refused : new IOException("broken") };
        var failed = old.Client.LogAsync("failed", null, default).AsTask();
        var waiting = old.Client.LogAsync("waiting", null, default).AsTask();
        old.Gate.SetResult();
        await old.WaitForClosedAsync();

        // A one-way call has no id, so "last" does not tell anything about it.
        old.Transport.Deliver("""{"jsonrpc":"2.0","method":"$/closed","params":{"last":0}}""");
        if (isRefused) await failed.WaitAsync(Expect.Limit);
        else Assert.IsTrue((await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, failed)).MayHaveRun);
        await waiting.WaitAsync(Expect.Limit);
        Assert.AreEqual(isRefused ? 2 : 1, old.NextLogCount);
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task CancellationAndDeadlineStillWork()
    {
        var old = new OldConnection(TimeSpan.FromSeconds(0.5));
        using var source = new CancellationTokenSource();
        var cancelled = old.Client.SetTimeAsync(default, source.Token);
        var late = old.Client.SetTimeAsync(default, default);
        old.Failure = OldConnection.Refused;
        var refused = old.Client.AddAsync(1).AsTask();
        var refusedAndCancelled = old.Connection.GetClient<IHandWritten>().AddAsync(1, 1, source.Token).AsTask();

        source.Cancel();
        await Expect.CancelledAsync(cancelled);
        old.Time.Advance(TimeSpan.FromSeconds(0.5));
        Assert.IsTrue((await Expect.ErrorAsync(JsonRpcErrorCodes.DeadlineExceeded, late)).MayHaveRun);
        Assert.IsFalse(refused.IsCompleted);
        Assert.IsTrue(refusedAndCancelled.IsCompleted);

        // Late answers are ignored, and $/cancelRequest is not sent anymore.
        old.Transport.Deliver("""{"jsonrpc":"2.0","id":1,"result":null}""");
        old.Transport.Deliver("""{"jsonrpc":"2.0","id":2,"result":null}""");
        old.Transport.End();
        Assert.AreEqual(2, await refused.WaitAsync(Expect.Limit));
        Assert.HasCount(3, old.Sent);
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task RefusedCallCanBeCancelled()
    {
        var old = new OldConnection { Failure = OldConnection.Refused };
        using var source = new CancellationTokenSource();
        var refused = old.Client.SetTimeAsync(default, source.Token);
        Assert.IsFalse(refused.IsCompleted);
        source.Cancel();
        await Expect.CancelledAsync(refused);
        old.Transport.End();
        await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, old.Connection.Completion);
        Assert.AreEqual(0, old.NextSetTimeCount);
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task WaitingAnswersDoNotHideTheReason()
    {
        // Too many answers wait, so the connection pauses for a limited time. Then the send fails, and the reason comes after that time.
        var time = new ManualTime();
        var gate = new TaskCompletionSource();
        var transport = new TestTransport(_ => new ValueTask(gate.Task));
        var connection = new JsonRpcConnection(transport, new JsonRpcOptions { MaxQueuedBytes = 1024, Deadline = TimeSpan.FromSeconds(0.5), TimeProvider = time });
        connection.Serve<IHandWritten>(new HandWrittenService());
        connection.Start();
        for (var id = 1; id <= 30; id++) transport.Deliver($$"""{"jsonrpc":"2.0","id":{{id}},"method":"test.hand/getState"}""");

        // The timer was created and then set.
        Assert.IsTrue(SpinWait.SpinUntil(() => time.ChangeCount == 2, Expect.Limit));

        // The connection ends inside of this call.
        gate.SetException(OldConnection.Refused);
        Assert.IsTrue(connection.Closed.IsCancellationRequested);
        time.Advance(TimeSpan.FromSeconds(0.6));
        var call = connection.GetClient<IHandWritten>().SetTimeAsync(default, default);
        Assert.IsFalse(call.IsCompleted);
        transport.Deliver(Refusal);
        await Expect.ErrorAsync(JsonRpcErrorCodes.Denied, call);
    }

    [TestMethod]
    [Timeout(60_000)]
    [DataRow(true)]
    [DataRow(false)]
    public async Task SendFailsWhileClosing(bool hasReason)
    {
        var old = new OldConnection { Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), Failure = OldConnection.Refused };
        var open = old.Client.SetTimeAsync(default, default);
        var waiting = old.Client.LogAsync("waiting", null, default).AsTask();
        var close = old.Connection.CloseAsync().AsTask();
        await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, open);
        old.Gate.SetResult();

        // The one-way call could not be sent. The other side can still say why.
        old.Transport.Deliver(hasReason ? """{"jsonrpc":"2.0","method":"$/closed","params":{"code":5,"message":"Bye"}}""" : """{"jsonrpc":"2.0","method":"$/closed"}""");
        await close.WaitAsync(Expect.Limit);
        if (hasReason) await Expect.ErrorAsync(5, waiting);
        else await waiting.WaitAsync(Expect.Limit);
        Assert.AreEqual(hasReason ? 0 : 1, old.NextLogCount);
        Assert.HasCount(1, old.Sent);
        await old.Connection.Completion.WaitAsync(Expect.Limit);
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task SendFailsWhileClosingAndNothingWaits()
    {
        // Nobody asks for the reason anymore, so closing does not wait: the time stands still.
        var old = new OldConnection { Failure = OldConnection.Refused };
        await old.Connection.CloseAsync().AsTask().WaitAsync(Expect.Limit);
        Assert.HasCount(1, old.Sent);
        await old.Connection.Completion.WaitAsync(Expect.Limit);
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task ClosingAfterAFailedSendWaitsForTheRest()
    {
        var old = new OldConnection { Failure = OldConnection.Refused };
        var call = old.Client.SetTimeAsync(default, default);
        var close = old.Connection.CloseAsync(new JsonRpcException(5, "Bye")).AsTask();
        Assert.IsFalse(close.IsCompleted || call.IsCompleted);
        old.Time.Advance(TimeSpan.FromSeconds(1));
        await close.WaitAsync(Expect.Limit);
        await call.WaitAsync(Expect.Limit);
        Assert.HasCount(1, old.Sent);
    }

    [TestMethod]
    [Timeout(60_000)]
    [DataRow("not JSON")]
    [DataRow(null)]
    public async Task CallsOfTheOtherSideDoNotStart(string? broken)
    {
        var old = new OldConnection();
        var answered = old.Client.AddAsync(1).AsTask();
        old.Failure = OldConnection.Refused;
        var refused = old.Client.SetTimeAsync(default, default);
        old.Transport.Deliver("""{"jsonrpc":"2.0","id":1,"method":"test.hand/setTime","params":["2026-12-22T18:00:00Z"]}""");
        old.Transport.Deliver("""{"jsonrpc":"2.0","method":"test.hand/log","params":["a",null]}""");
        old.Transport.Deliver("""{"jsonrpc":"2.0","id":1,"result":3}""");
        Assert.AreEqual(3, await answered.WaitAsync(Expect.Limit));
        Assert.AreEqual(0, old.ServedCount);
        Assert.IsFalse(refused.IsCompleted);

        // Reading fails, so there is nothing to wait for.
        if (broken is not null) old.Transport.Deliver(broken);
        else old.Transport.End(new IOException("reading"));
        await refused.WaitAsync(Expect.Limit);
        Assert.AreEqual("EPIPE", (await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, old.Connection.Completion)).Message);
        Assert.HasCount(2, old.Sent);
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task OtherThreadsCallWhileTheRestIsRead()
    {
        var old = new OldConnection { Failure = OldConnection.Refused };
        var refused = old.Client.SetTimeAsync(default, default);
        await Task.WhenAll(Enumerable.Range(0, 4).Select(thread => Task.Run(async () =>
        {
            for (var i = 0; i < 500; i++)
            {
                Assert.AreEqual(i + thread, await old.Client.AddAsync(i, thread));
                await old.Client.SetTimeAsync(default, default);
            }
        }))).WaitAsync(Expect.Limit);

        Assert.IsFalse(refused.IsCompleted);
        Assert.AreEqual(2_000, old.NextAddCount);
        Assert.AreEqual(2_000, old.NextSetTimeCount);
        Assert.HasCount(1, old.Sent);

        // A client that has only the old connection waits for the reason with the first call.
        var waiting = old.Connection.GetClient<IHandWritten>().SetTimeAsync(default, default);
        Assert.IsFalse(waiting.IsCompleted);
        old.Transport.End();
        Assert.IsFalse((await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, waiting)).MayHaveRun);
        await refused.WaitAsync(Expect.Limit);
        Assert.AreEqual(2_001, old.NextSetTimeCount);
    }

    [TestMethod]
    public async Task CallsMadeWhileTheRestIsReadGetTheReason()
    {
        var old = new OldConnection { Failure = OldConnection.Refused };
        var client = old.Connection.GetClient<IHandWritten>();
        using var source = new CancellationTokenSource();
        var first = client.SetTimeAsync(default, default);
        var second = client.AddAsync(1, 2);
        var oneWay = client.LogAsync("a", null, default).AsTask();
        var cancelled = client.SetTimeAsync(default, source.Token);
        source.Cancel();
        await Assert.ThrowsAsync<TaskCanceledException>(() => cancelled.WaitAsync(Expect.Limit));
        Assert.IsFalse(first.IsCompleted || second.IsCompleted || oneWay.IsCompleted);

        old.Transport.Deliver("""{"jsonrpc":"2.0","method":"$/closed","params":{"code":-32010,"message":"Not you","data":{"permission":"a"},"last":0}}""");
        foreach (var call in new[] { first, second.AsTask(), oneWay })
        {
            var exception = await Expect.ErrorAsync(JsonRpcErrorCodes.Denied, call);
            Assert.AreEqual("Not you", exception.Message);
            Assert.AreEqual("a", exception.Permission);
            Assert.IsFalse(exception.MayHaveRun);
        }
        Assert.HasCount(1, old.Sent);
    }

    [TestMethod]
    public async Task CallThatWaitsHasItsDeadlineAndTheLimit()
    {
        var old = new OldConnection(TimeSpan.FromSeconds(0.4)) { Failure = OldConnection.Refused };
        var client = old.Connection.GetClient<IHandWritten>();
        _ = client.SetTimeAsync(default, default);
        old.Time.Advance(TimeSpan.FromSeconds(0.3));
        var call = client.SetTimeAsync(default, default);
        old.Time.Advance(TimeSpan.FromSeconds(0.3));
        Assert.IsFalse(call.IsCompleted);
        old.Time.Advance(TimeSpan.FromSeconds(0.1));
        Assert.IsFalse((await Expect.ErrorAsync(JsonRpcErrorCodes.DeadlineExceeded, call)).MayHaveRun);

        var last = client.SetTimeAsync(default, default);
        old.Time.Advance(TimeSpan.FromSeconds(0.3));
        Assert.IsFalse((await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, last)).MayHaveRun);
        await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, client.SetTimeAsync(default, default));
    }

    [TestMethod]
    public async Task CallThatWaitsGoesToAConnectionThatCameMeanwhile()
    {
        var old = new OldConnection { Failure = OldConnection.Refused };
        var next = new Pair(old.NextService);
        var current = old.Connection;
        var client = JsonRpcContract<IHandWritten>.Info.CreateClient(new Provider(() => current));
        var calls = new[] { client.SetTimeAsync(default, default), client.SetTimeAsync(default, default) };
        current = next.ClientConnection;
        old.Transport.End();
        await Task.WhenAll(calls).WaitAsync(Expect.Limit);
        Assert.AreEqual(2, old.NextSetTimeCount);
    }

    [TestMethod]
    public async Task GroupMadeWhileTheRestIsReadGetsTheReason()
    {
        var old = new OldConnection { Failure = OldConnection.Refused };
        var client = old.Connection.GetClient<IHandWritten>();
        using var source = new CancellationTokenSource();
        Task begun, second, cancelled;
        Task<int> third;
        using (JsonRpcGroup.Begin())
        {
            begun = client.SetTimeAsync(default, default);
            Assert.IsEmpty(old.Sent);
        }
        using (JsonRpcGroup.Begin())
        {
            second = client.SetTimeAsync(default, default);
            third = client.AddAsync(1, 2).AsTask();
            cancelled = client.SetTimeAsync(default, source.Token);
        }
        Assert.IsTrue(old.Connection.Closed.IsCancellationRequested);
        source.Cancel();
        await Expect.CancelledAsync(cancelled);
        Assert.IsFalse(begun.IsCompleted || second.IsCompleted || third.IsCompleted);

        old.Transport.Deliver("""{"jsonrpc":"2.0","method":"$/closed","params":{"code":-32010,"message":"Not you","last":0}}""");
        foreach (var call in new[] { begun, second, third }) Assert.IsFalse((await Expect.ErrorAsync(JsonRpcErrorCodes.Denied, call)).MayHaveRun);
        Assert.HasCount(1, old.Sent);
    }

    [TestMethod]
    public async Task NoCallWaitsAfterCloseAsync()
    {
        var old = new OldConnection { Failure = OldConnection.Refused };
        var client = old.Connection.GetClient<IHandWritten>();
        var open = client.SetTimeAsync(default, default);
        var closing = old.Connection.CloseAsync();
        await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, client.SetTimeAsync(default, default));
        Assert.IsFalse(open.IsCompleted);
        old.Transport.End();
        await closing;
        await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, open);
    }

    /// <summary>A connection whose sending can fail, and a client that goes to a good connection after that.</summary>
    private sealed class OldConnection
    {
        public static readonly JsonRpcException Refused = new(JsonRpcErrorCodes.Unavailable, "EPIPE");

        public int NextAddCount;
        public int NextSetTimeCount;
        public int NextLogCount;
        public int ServedCount;

        public OldConnection(TimeSpan? deadline = null)
        {
            var options = new JsonRpcOptions { TimeProvider = Time, Deadline = deadline ?? TimeSpan.FromSeconds(30) };
            Transport = new TestTransport(SendAsync);
            Connection = new JsonRpcConnection(Transport, options);
            Connection.Serve<IHandWritten>(new HandWrittenService
            {
                SetTime = (_, _) => { Interlocked.Increment(ref ServedCount); return Task.CompletedTask; },
                Log = (_, _, _) => { Interlocked.Increment(ref ServedCount); return ValueTask.CompletedTask; },
            });
            Connection.Start();
            NextService = new HandWrittenService
            {
                Add = (left, right, _) => { Interlocked.Increment(ref NextAddCount); return new ValueTask<int>(left + right); },
                SetTime = (_, _) => { Interlocked.Increment(ref NextSetTimeCount); return Task.CompletedTask; },
                Log = (_, _, _) => { Interlocked.Increment(ref NextLogCount); return ValueTask.CompletedTask; },
            };
            var next = new Pair(NextService, clientOptions: options);
            Client = JsonRpcContract<IHandWritten>.Info.CreateClient(new Provider(() => Connection.Closed.IsCancellationRequested ? next.ClientConnection : Connection));
        }

        public ManualTime Time { get; } = new();

        public TestTransport Transport { get; }

        public JsonRpcConnection Connection { get; }

        public HandWrittenService NextService { get; }

        public IHandWritten Client { get; }

        /// <summary>The messages that the transport got, those that failed included.</summary>
        public List<string> Sent { get; } = [];

        /// <summary>What a send fails with.</summary>
        public Exception? Failure { get; set; }

        /// <summary>What a send waits for.</summary>
        public TaskCompletionSource? Gate { get; set; }

        public async Task WaitForClosedAsync()
        {
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var registration = Connection.Closed.Register(closed.SetResult);
            await closed.Task.WaitAsync(Expect.Limit);
        }

        private async ValueTask SendAsync(JsonRpcMessage message)
        {
            lock (Sent) Sent.Add(Encoding.UTF8.GetString(message.Json.Span));
            if (Gate is not null) await Gate.Task;
            if (Failure is not null) throw Failure;
        }
    }
}
