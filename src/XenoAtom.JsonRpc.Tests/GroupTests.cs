// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using XenoAtom.JsonRpc.Tests.HandWritten;

namespace XenoAtom.JsonRpc.Tests;

[TestClass]
public sealed class GroupTests
{
    private const string Closed = """{"jsonrpc":"2.0","method":"$/closed","params":{"code":-32011,"message":"","last":LAST}}""";

    [TestCleanup]
    public void NoGroupIsLeft() => Assert.IsFalse(JsonRpcGroup.IsOpen);

    [TestMethod]
    public async Task CallsLeaveInOneMessage()
    {
        var (connection, peer) = Peer.Connect();
        var client = connection.GetClient<IHandWritten>();
        Task<int> sum;
        Task log, other;
        Assert.IsFalse(JsonRpcGroup.IsOpen);
        using (JsonRpcGroup.Begin())
        {
            Assert.IsTrue(JsonRpcGroup.IsOpen);
            sum = client.AddAsync(1, 2).AsTask();
            log = client.LogAsync("a", null, default).AsTask();
            using (JsonRpcGroup.Begin()) other = client.AddAsync(3, 4).AsTask();
            Assert.IsTrue(JsonRpcGroup.IsOpen);
            Assert.IsEmpty(peer.Received);
            Assert.IsFalse(log.IsCompleted);
        }

        Assert.AreEqual("""
            [{"jsonrpc":"2.0","id":1,"method":"test.hand/add","params":{"left":1,"right":2}},{"jsonrpc":"2.0","method":"test.hand/log","params":{"message":"a","category":null}},{"jsonrpc":"2.0","id":3,"method":"test.hand/add","params":{"left":3,"right":4}}]
            """, peer.Take());
        await log.WaitAsync(Expect.Limit);

        // Answers can come in any order, together or alone.
        await peer.SendAsync("""[{"jsonrpc":"2.0","id":3,"error":{"code":5,"message":"a"}},{"jsonrpc":"2.0","id":1,"result":3}]""");
        Assert.AreEqual(3, await sum.WaitAsync(Expect.Limit));
        await Expect.ErrorAsync(5, other);
        Assert.IsEmpty(peer.Received);
    }

    [TestMethod]
    public async Task OneCallAloneIsNoArray()
    {
        var (connection, peer) = Peer.Connect();
        var client = connection.GetClient<IHandWritten>();
        using var source = new CancellationTokenSource();
        Task cancelled;
        using (JsonRpcGroup.Begin())
        {
            cancelled = client.SetTimeAsync(default, source.Token);
            _ = client.AddAsync(1, 2).AsTask();
            source.Cancel();
        }
        await Expect.CancelledAsync(cancelled);
        Assert.AreEqual("""{"jsonrpc":"2.0","id":1,"method":"test.hand/add","params":{"left":1,"right":2}}""", peer.Take());
        Assert.IsEmpty(peer.Received);
        using (JsonRpcGroup.Begin())
        {
        }
        Assert.IsEmpty(peer.Received);
    }

    [TestMethod]
    [DataRow("[]", """{"jsonrpc":"2.0","id":null,"error":{"code":-32600,"message":"Invalid request"}}""")]
    [DataRow("[1]", """[{"jsonrpc":"2.0","id":null,"error":{"code":-32600,"message":"Invalid request"}}]""")]
    [DataRow("[[]]", """[{"jsonrpc":"2.0","id":null,"error":{"code":-32600,"message":"Invalid request"}}]""")]
    [DataRow("""[{"jsonrpc":"2.0","method":"test.hand/log","params":["a"]}]""", null)]
    [DataRow("""[{"jsonrpc":"2.0","id":5,"result":1}]""", null)]
    [DataRow("""[{"jsonrpc":"2.0","id":1,"method":"test.hand/add","params":[1,2]}]""", """[{"jsonrpc":"2.0","id":1,"result":3}]""")]
    [DataRow("""
        [{"jsonrpc":"2.0","id":1,"method":"test.hand/add","params":[1,2]},{"jsonrpc":"2.0","method":"test.hand/log","params":["a"]},{"jsonrpc":"2.0","id":"b","method":"none"},7,{"jsonrpc":"2.0","id":2,"method":"test.hand/add"},{"jsonrpc":"2.0","id":3,"method":"test.hand/setTime","params":["2026-12-22T18:00:00+00:00"]}]
        """, """
        [{"jsonrpc":"2.0","id":1,"result":3},{"jsonrpc":"2.0","id":"b","error":{"code":-32601,"message":"Method not found"}},{"jsonrpc":"2.0","id":null,"error":{"code":-32600,"message":"Invalid request"}},{"jsonrpc":"2.0","id":2,"error":{"code":-32602,"message":"The parameter 'left' is missing"}},{"jsonrpc":"2.0","id":3,"error":{"code":-32010,"message":"Denied","data":{"permission":"test.hand/set"}}}]
        """)]
    [DataRow("""[{"jsonrpc":"2.0","id":1,"method":"test.hand/add","params":[1,2],"attachments":0}]""", """[{"jsonrpc":"2.0","id":1,"result":3}]""")]
    [DataRow("""[{"jsonrpc":"2.0","id":1,"method":"test.hand/add","params":[1,2],"attachments":1}]""", """[{"jsonrpc":"2.0","id":null,"error":{"code":-32600,"message":"Invalid request"}}]""")]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":"test.hand/add","params":[1,2],"attachments":0}""", """{"jsonrpc":"2.0","id":null,"error":{"code":-32600,"message":"Invalid request"}}""")]
    public async Task ReceivedGroups(string message, string? answer)
    {
        var (_, peer) = Peer.Connect(new JsonRpcOptions { Authorize = authorization => authorization.Permission != "test.hand/set" }, new HandWrittenService());
        await peer.SendAsync(message);
        if (answer is not null) Assert.AreEqual(answer, peer.Take());
        Assert.IsEmpty(peer.Received);
    }

    [TestMethod]
    public async Task GroupThatIsNotJsonStartsNothing()
    {
        var calls = 0;
        var (connection, peer) = Peer.Connect(service: new HandWrittenService { Add = (_, _, _) => new ValueTask<int>(++calls) });
        _ = peer.SendAsync("""[{"jsonrpc":"2.0","id":1,"method":"test.hand/add","params":[1,2]},{"jsonrpc":}]""");
        StringAssert.Contains(peer.Take(), "-32700");
        await Expect.ErrorAsync(JsonRpcErrorCodes.ParseError, connection.Completion);
        Assert.AreEqual(0, calls);
    }

    [TestMethod]
    public async Task CallsStartInOrderAndAnswersComeTogether()
    {
        var started = new List<int>();
        var gates = new[] { new TaskCompletionSource<int>(), new TaskCompletionSource<int>() };
        var (_, peer) = Peer.Connect(service: new HandWrittenService
        {
            Add = (left, _, _) =>
            {
                started.Add(left);
                return left < 2 ? new ValueTask<int>(gates[left].Task) : new ValueTask<int>(left);
            },
        });
        await peer.SendAsync("[" + string.Join(',', Enumerable.Range(0, 3).Select(i => $$$"""{"jsonrpc":"2.0","id":{{{i}}},"method":"test.hand/add","params":[{{{i}}},0]}""")) + "]");
        CollectionAssert.AreEqual(new[] { 0, 1, 2 }, started);
        gates[1].SetResult(1);
        Assert.IsEmpty(peer.Received);

        // A cancelled call is answered with the others too, and its result is lost.
        await peer.SendAsync("""{"jsonrpc":"2.0","method":"$/cancelRequest","params":{"id":0}}""");
        Assert.AreEqual("""[{"jsonrpc":"2.0","id":2,"result":2},{"jsonrpc":"2.0","id":1,"result":1},{"jsonrpc":"2.0","id":0,"error":{"code":-32800,"message":"Cancelled"}}]""", peer.Take());
        gates[0].SetResult(0);
        Assert.IsEmpty(peer.Received);
    }

    [TestMethod]
    public async Task OnlyCallsNeedTheContext()
    {
        var context = new QueueContext();
        var (connection, peer) = Peer.Connect(new JsonRpcOptions { Context = context }, new HandWrittenService());
        var client = connection.GetClient<IHandWritten>();
        Task<int> one, two;
        using (JsonRpcGroup.Begin())
        {
            one = client.AddAsync(1, 0).AsTask();
            two = client.AddAsync(2, 0).AsTask();
        }
        peer.Take();
        await peer.SendAsync("""[{"jsonrpc":"2.0","id":1,"result":1},{"jsonrpc":"2.0","id":2,"result":2}]""");
        CollectionAssert.AreEqual(new[] { 1, 2 }, await Task.WhenAll(one, two).WaitAsync(Expect.Limit));
        Assert.IsEmpty(context.Posted);

        // The whole group runs in one piece.
        var send = peer.SendAsync("""[{"jsonrpc":"2.0","id":1,"method":"none"},{"jsonrpc":"2.0","id":2,"method":"test.hand/add","params":[1,2]},{"jsonrpc":"2.0","id":3,"method":"test.hand/add","params":[1,3]}]""");
        Assert.IsEmpty(peer.Received);
        Assert.HasCount(1, context.Posted);
        context.Posted.Dequeue()();
        await send.WaitAsync(Expect.Limit);
        StringAssert.Contains(peer.Take(), """{"jsonrpc":"2.0","id":3,"result":4}""");
    }

    private sealed class QueueContext : SynchronizationContext
    {
        public Queue<Action> Posted { get; } = new();

        public override void Post(SendOrPostCallback callback, object? state) => Posted.Enqueue(() =>
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try
            {
                callback(state);
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        });
    }

    [TestMethod]
    public async Task SeveralConnectionsInOneGroup()
    {
        var one = Peer.Connect();
        var two = Peer.Connect();
        Task<int>[] calls;
        using (JsonRpcGroup.Begin())
        {
            calls = [.. new[] { one, two, one, two }.Select((side, i) => side.Connection.GetClient<IHandWritten>().AddAsync(i, 0).AsTask())];
        }
        foreach (var (side, sums) in new[] { (one, (0, 2)), (two, (1, 3)) })
        {
            StringAssert.StartsWith(side.Peer.Take(), "[{");
            Assert.IsEmpty(side.Peer.Received);
            await side.Peer.SendAsync($$$"""[{"jsonrpc":"2.0","id":1,"result":{{{sums.Item1}}}},{"jsonrpc":"2.0","id":2,"result":{{{sums.Item2}}}}]""");
        }
        CollectionAssert.AreEqual(new[] { 0, 1, 2, 3 }, await Task.WhenAll(calls).WaitAsync(Expect.Limit));
    }

    [TestMethod]
    public async Task CallThatDoesNotFitFailsWhenItIsMade()
    {
        var (connection, peer) = Peer.Connect(new JsonRpcOptions { MaxGroupCalls = 2, MaxMessageBytes = 1024 });
        var client = connection.GetClient<IHandWritten>();
        using (JsonRpcGroup.Begin())
        {
            _ = client.AddAsync(1, 2).AsTask();
            var tooLarge = client.LogAsync(new string('a', 900), null, default).AsTask();
            Assert.IsTrue(tooLarge.IsFaulted);
            Check(tooLarge, "MaxMessageBytes");
            _ = client.AddAsync(3, 4).AsTask();
            var tooMany = client.AddAsync(5, 6).AsTask();
            Assert.IsTrue(tooMany.IsFaulted);
            Check(tooMany, "MaxGroupCalls");
        }
        using var group = JsonDocument.Parse(peer.Take());
        Assert.AreEqual(2, group.RootElement.GetArrayLength());

        // Alone it fits.
        using (JsonRpcGroup.Begin()) _ = client.LogAsync(new string('a', 900), null, default).AsTask();
        StringAssert.StartsWith(peer.Take(), "{");
        await connection.CloseAsync();

        static void Check(Task task, string text)
        {
            var exception = (JsonRpcException)task.Exception!.InnerException!;
            Assert.AreEqual(JsonRpcErrorCodes.Exhausted, exception.Code);
            Assert.IsFalse(exception.MayHaveRun);
            StringAssert.Contains(exception.Message, text);
        }
    }

    [TestMethod]
    public async Task LimitOfOpenCallsRefusesOnlyTheCallsAboveIt()
    {
        var (connection, peer) = Peer.Connect(new JsonRpcOptions { MaxCalls = 2 });
        var client = connection.GetClient<IHandWritten>();
        Task<int>[] calls;
        using (JsonRpcGroup.Begin()) calls = [.. Enumerable.Range(0, 3).Select(i => client.AddAsync(i, 0).AsTask())];
        await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, calls[2]);
        await peer.SendAsync("""[{"jsonrpc":"2.0","id":1,"result":0},{"jsonrpc":"2.0","id":2,"result":1}]""");
        await Task.WhenAll(calls[..2]).WaitAsync(Expect.Limit);
    }

    [TestMethod]
    [DataRow(false, 600)]
    [DataRow(true, 600)]
    [DataRow(false, 1200)]
    public async Task QueuedGroupCountsAllItsBytes(bool hasQueuedCall, int firstLength)
    {
        var (connection, peer) = Peer.Connect(new JsonRpcOptions { MaxQueuedBytes = 1024 }, isStarted: false);
        await using var lifetime = connection;
        var client = connection.GetClient<IHandWritten>();
        var queued = hasQueuedCall ? client.LogAsync("queued", null, default).AsTask() : Task.CompletedTask;
        Task first, second;
        using (JsonRpcGroup.Begin())
        {
            first = client.LogAsync(new string('a', firstLength), null, default).AsTask();
            second = client.LogAsync(new string('b', 600), null, default).AsTask();
        }

        Assert.IsTrue(second.IsFaulted, "The second call exceeds the queued-byte limit.");
        await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, second);
        Assert.IsFalse(first.IsCompleted);
        connection.Start();
        await Task.WhenAll(queued, first).WaitAsync(Expect.Limit);
        Assert.HasCount(hasQueuedCall ? 2 : 1, peer.Received);
    }

    [TestMethod]
    public async Task ServiceRefusesTooManyCallsInAGroup()
    {
        var failures = new ConcurrentQueue<JsonRpcFailure>();
        var (_, peer) = Peer.Connect(new JsonRpcOptions { MaxGroupCalls = 1, OnFailure = failures.Enqueue }, new HandWrittenService());
        await peer.SendAsync("""[{"jsonrpc":"2.0","id":1,"method":"test.hand/add","params":[1,2]},{"jsonrpc":"2.0","id":2,"method":"test.hand/add","params":[1,2]},{"jsonrpc":"2.0","method":"test.hand/log","params":["a"]},1,1,1]""");
        Assert.AreEqual("""[{"jsonrpc":"2.0","id":1,"result":3},{"jsonrpc":"2.0","id":2,"error":{"code":-32013,"message":"Too many calls in a group"}}]""", peer.Take());
        Assert.HasCount(1, failures);
    }

    // The limit is 1024 bytes. A length is the one of the answer alone, and 0 is a call of an unknown method.
    [TestMethod]
    [DataRow("500,521", "[1,2]", DisplayName = "Exactly full")]
    [DataRow("500,522", "[1] [2]", DisplayName = "One byte more")]
    [DataRow("300,300,300,300,300", "[1,2,3] [4,5]")]
    [DataRow("1022", "[1]", DisplayName = "One answer that just fits with its brackets")]
    [DataRow("1023", "1", DisplayName = "One answer that only fits without its brackets")]
    [DataRow("1024,100,1024,1024,100", "1 [2] 3 4 [5]", DisplayName = "Results that are as large as a message")]
    [DataRow("100,1025,100", "[1,2!,3]", DisplayName = "Only a result that does not work alone is an error")]
    [DataRow("1024,0,900,0", "1 [2!,3] [4!]", DisplayName = "Errors")]
    public async Task AnswersThatDoNotFitLeaveInFurtherMessages(string lengths, string expected)
    {
        const int Limit = 1024;
        var emptyLength = """{"jsonrpc":"2.0","id":1,"result":""}""".Length;
        var sizes = lengths.Split(',').Select(length => int.Parse(length) - emptyLength).ToArray();
        var (_, peer) = Peer.Connect(new JsonRpcOptions { MaxMessageBytes = Limit }, new LargeService());
        await peer.SendAsync("[" + string.Join(',', sizes.Select((size, i) => $$$"""{"jsonrpc":"2.0","id":{{{i + 1}}},"method":"test.large/{{{(size < 0 ? "none" : "get")}}}","params":[{{{size}}}]}""")) + "]");

        var messages = peer.Received.Select(text =>
        {
            Assert.IsLessThanOrEqualTo(Limit, text.Length);
            var message = JsonDocument.Parse(text).RootElement;
            return message.ValueKind == JsonValueKind.Array ? $"[{string.Join(',', message.EnumerateArray().Select(Describe))}]" : Describe(message);
        });
        Assert.AreEqual(expected, string.Join(' ', messages));

        string Describe(JsonElement answer)
        {
            var id = answer.GetProperty("id").GetInt32();
            if (!answer.TryGetProperty("result", out var result)) return $"{id}!";
            Assert.AreEqual(sizes[id - 1], result.GetString()!.Length);
            return $"{id}";
        }
    }

    [TestMethod]
    [Timeout(60_000)]
    public async Task LargeAnswersOfManyMethodsArriveOnce()
    {
        // Two values never fit into one answer, so each stream is opened in a group and goes on alone.
        var pair = new StreamPair(new StreamService { Texts = static _ => TextsAsync() }, new JsonRpcOptions { MaxMessageBytes = 1024 });
        await Task.WhenAll(Enumerable.Range(0, 4).Select(thread => Task.Run(async () =>
        {
            var random = new Random(thread);
            for (var i = 0; i < 300; i++)
            {
                var streams = Enumerable.Range(0, random.Next(1, 8)).Select(_ => pair.Client.TextsAsync(default).GetAsyncEnumerator()).ToArray();
                Task<bool>[] moves;
                using (JsonRpcGroup.Begin()) moves = [.. streams.Select(static stream => stream.MoveNextAsync().AsTask())];
                for (var s = 0; s < streams.Length; s++)
                {
                    Assert.IsTrue(await moves[s].WaitAsync(Expect.Limit));
                    Assert.AreEqual(600, streams[s].Current.Length);
                    Assert.IsTrue(await streams[s].MoveNextAsync().AsTask().WaitAsync(Expect.Limit));
                    Assert.AreEqual(601, streams[s].Current.Length);
                    Assert.IsFalse(await streams[s].MoveNextAsync().AsTask().WaitAsync(Expect.Limit));
                }
            }
        })));

        static async IAsyncEnumerable<string> TextsAsync()
        {
            await Task.Yield();
            yield return new string('a', 600);
            yield return new string('b', 601);
        }
    }

    [TestMethod]
    public async Task AttachmentsThatDoNotFitLeaveInFurtherMessages()
    {
        var all = new Handles();
        var (one, two) = JsonRpcMemoryTransport.CreatePair(4, static handle => ((Handle)handle).Copy());
        var answers = new ConcurrentQueue<string>();
        var connection = new JsonRpcConnection(new SendTransport(one, (message, send) =>
        {
            Assert.IsLessThanOrEqualTo(1, message.Attachments.Count);
            answers.Enqueue(Encoding.UTF8.GetString(message.Json.Span));
            return send();
        }) { MaxAttachments = 1 });
        connection.Serve<IFiles>(new FileService(all) { Open = (name, _) => Task.FromResult(new[] { all.Create(name + "/file") }) });
        connection.Start();
        var clientConnection = new JsonRpcConnection(two);
        clientConnection.Start();
        var client = clientConnection.GetClient<IFiles>();
        using (var a = all.Create("a"))
        using (var b = all.Create("b"))
        {
            Task<Handle[]> first, second;
            Task ping;
            using (JsonRpcGroup.Begin())
            {
                first = client.OpenAsync(a, default);
                ping = client.PingAsync(default);
                second = client.OpenAsync(b, default);
            }
            foreach (var (call, name) in new[] { (first, "a/file"), (second, "b/file") })
            {
                using var file = (await call.WaitAsync(Expect.Limit)).Single();
                Assert.AreEqual(name, file.Name);
            }
            await ping.WaitAsync(Expect.Limit);
        }
        Assert.AreEqual("""
            [{"jsonrpc":"2.0","id":1,"result":[{"$fd":0}],"attachments":1},{"jsonrpc":"2.0","id":2,"result":null}] [{"jsonrpc":"2.0","id":3,"result":[{"$fd":0}],"attachments":1}]
            """, string.Join(' ', answers));
        await clientConnection.CloseAsync();
        all.AssertDisposedOnce();
    }

    [TestMethod]
    public async Task StreamInAGroup()
    {
        var pair = new StreamPair(new StreamService());
        var values = pair.Client.CountAsync(70, default).GetAsyncEnumerator();
        Task<bool> move;
        Task ping;
        using (JsonRpcGroup.Begin())
        {
            move = values.MoveNextAsync().AsTask();
            ping = pair.Client.PingAsync(default);
            Assert.IsFalse(move.IsCompleted);
        }
        await ping.WaitAsync(Expect.Limit);
        Assert.IsTrue(await move.WaitAsync(Expect.Limit));
        for (var i = 2; i <= 64; i++) Assert.IsTrue(await values.MoveNextAsync());

        // Asking for the next values is no part of a group. The other answers would wait for it.
        using (JsonRpcGroup.Begin())
        {
            move = values.MoveNextAsync().AsTask();
            Assert.IsTrue(move.Wait(Expect.Limit));
        }
        for (var i = 66; i <= 70; i++) Assert.IsTrue(await values.MoveNextAsync());
        Assert.IsFalse(await values.MoveNextAsync());
    }

    [TestMethod]
    public async Task CancellationAndDeadline()
    {
        var time = new ManualTime();
        var (connection, peer) = Peer.Connect(new JsonRpcOptions { TimeProvider = time, Deadline = TimeSpan.FromSeconds(5) });
        var client = connection.GetClient<IHandWritten>();
        using var before = new CancellationTokenSource();
        using var after = new CancellationTokenSource();
        Task[] calls;
        using (JsonRpcGroup.Begin())
        {
            calls = [client.SetTimeAsync(default, before.Token), client.SetTimeAsync(default, after.Token), client.AddAsync(1, 2).AsTask()];
            before.Cancel();
        }
        await Expect.CancelledAsync(calls[0]);
        var ids = JsonDocument.Parse(peer.Take()).RootElement.EnumerateArray().Select(call => call.GetProperty("id").GetInt32()).ToArray();
        CollectionAssert.AreEqual(new[] { 1, 2 }, ids);
        after.Cancel();
        await Expect.CancelledAsync(calls[1]);
        Assert.AreEqual("""{"jsonrpc":"2.0","method":"$/cancelRequest","params":{"id":1}}""", peer.Take());
        time.Advance(TimeSpan.FromSeconds(5));
        Assert.IsTrue((await Expect.ErrorAsync(JsonRpcErrorCodes.DeadlineExceeded, calls[2])).MayHaveRun);
        Assert.AreEqual("""{"jsonrpc":"2.0","method":"$/cancelRequest","params":{"id":2}}""", peer.Take());
    }

    [TestMethod]
    public async Task CallThatIsCancelledInTheQueueDoesNotLeave()
    {
        var (connection, peer) = Peer.Connect(isStarted: false);
        var client = connection.GetClient<IHandWritten>();
        using var source = new CancellationTokenSource();
        Task cancelled;
        using (JsonRpcGroup.Begin())
        {
            _ = client.AddAsync(1, 0).AsTask();
            cancelled = client.SetTimeAsync(default, source.Token);
            _ = client.AddAsync(3, 0).AsTask();
        }
        source.Cancel();
        await Expect.CancelledAsync(cancelled);
        connection.Start();
        var ids = JsonDocument.Parse(peer.Take()).RootElement.EnumerateArray().Select(call => call.GetProperty("id").GetInt32()).ToArray();
        CollectionAssert.AreEqual(new[] { 1, 3 }, ids);
        Assert.IsEmpty(peer.Received);
    }

    [TestMethod]
    public async Task GroupThatWasStartedInPart()
    {
        // The other side has started the first of three calls. The others go to the next connection.
        var times = new List<int>();
        var next = new Pair(new HandWrittenService { SetTime = (time, _) => { times.Add(time.Year - 2000); return Task.CompletedTask; } });
        var (connection, peer) = Peer.Connect();
        var client = JsonRpcContract<IHandWritten>.Info.CreateClient(new Provider(() => connection.Closed.IsCancellationRequested ? next.ClientConnection : connection));
        Task[] calls;
        using (JsonRpcGroup.Begin()) calls = [.. Enumerable.Range(0, 3).Select(i => client.SetTimeAsync(new DateTimeOffset(2000 + i, 1, 1, 0, 0, 0, default), default))];
        _ = peer.SendAsync(Closed.Replace("LAST", "1"));
        Assert.IsTrue((await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, calls[0])).MayHaveRun);
        await Task.WhenAll(calls[1..]).WaitAsync(Expect.Limit);
        CollectionAssert.AreEqual(new[] { 1, 2 }, times);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task GroupOnAConnectionThatHasEnded(bool isEndedBefore)
    {
        var next = new Pair();
        var logged = 0;
        next.Service.Log = (_, _, _) => { logged++; return ValueTask.CompletedTask; };
        var (connection, _) = Peer.Connect(isStarted: false);
        var client = JsonRpcContract<IHandWritten>.Info.CreateClient(new Provider(() => connection.Closed.IsCancellationRequested ? next.ClientConnection : connection));
        Task<int> sum;
        Task log;
        using (JsonRpcGroup.Begin())
        {
            sum = client.AddAsync(1, 2).AsTask();
            log = client.LogAsync("a", null, default).AsTask();
            if (isEndedBefore) _ = connection.CloseAsync().AsTask();
        }
        if (!isEndedBefore) await connection.CloseAsync();
        Assert.AreEqual(3, await sum.WaitAsync(Expect.Limit));

        // Without the start, a one-way call that waits is sent before the end. Before Dispose it was not there yet.
        await log.WaitAsync(Expect.Limit);
        Assert.AreEqual(isEndedBefore ? 1 : 0, logged);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task FailedSendOfAGroup(bool hasCertainlyNotLeft)
    {
        var next = new Pair();
        var transport = new TestTransport(_ => hasCertainlyNotLeft ? throw new JsonRpcException(JsonRpcErrorCodes.Unavailable, "EPIPE") : throw new IOException());
        var connection = new JsonRpcConnection(transport);
        connection.Start();
        var client = JsonRpcContract<IHandWritten>.Info.CreateClient(new Provider(() => connection.Closed.IsCancellationRequested ? next.ClientConnection : connection));
        Task[] calls;
        using (JsonRpcGroup.Begin()) calls = [.. Enumerable.Range(0, 3).Select(i => client.SetTimeAsync(default, default))];
        transport.End();
        for (var i = 0; i < 3; i++)
        {
            if (hasCertainlyNotLeft) await calls[i].WaitAsync(Expect.Limit);
            else Assert.IsTrue((await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, calls[i])).MayHaveRun);
        }
    }

    [TestMethod]
    public async Task AnswersThatWaitAreSentBeforeTheEnd()
    {
        var gate = new TaskCompletionSource<int>();
        var (connection, peer) = Peer.Connect(service: new HandWrittenService { Add = (left, _, _) => left == 1 ? new ValueTask<int>(1) : new ValueTask<int>(gate.Task) });
        await peer.SendAsync("""[{"jsonrpc":"2.0","id":1,"method":"test.hand/add","params":[1,0]},{"jsonrpc":"2.0","id":2,"method":"test.hand/add","params":[2,0]}]""");
        Assert.IsEmpty(peer.Received);
        await connection.CloseAsync();
        Assert.AreEqual("""[{"jsonrpc":"2.0","id":1,"result":1}]""", peer.Take());
        Assert.AreEqual("""{"jsonrpc":"2.0","method":"$/closed","params":{"last":2}}""", peer.Take());
        gate.SetResult(2);
        await connection.Completion.WaitAsync(Expect.Limit);
        Assert.IsEmpty(peer.Received);
    }

    [TestMethod]
    public async Task AnswerIsSentWhenTheConnectionClosesWhileItsGroupIsRead()
    {
        // The method of the first call has ended. The second call closes the connection, and is not a call that runs. So sending the group fails for the peer.
        Action close = static () => { };
        var (connection, peer) = Peer.Connect(new JsonRpcOptions { OnFailure = _ => close() }, new HandWrittenService { Add = static (left, right, _) => new(left + right) });
        close = () => _ = connection.CloseAsync();
        _ = peer.SendAsync("""[{"jsonrpc":"2.0","id":1,"method":"test.hand/add","params":[1,2]},{"jsonrpc":"2.0","method":"unknown"}]""");
        await connection.Completion.WaitAsync(Expect.Limit);
        Assert.AreEqual("""[{"jsonrpc":"2.0","id":1,"result":3}]""", peer.Take());
        Assert.AreEqual("""{"jsonrpc":"2.0","method":"$/closed","params":{"last":1}}""", peer.Take());
        Assert.IsEmpty(peer.Received);
    }

    [TestMethod]
    public async Task SecondMessageOfAGroupIsSentWhenTheConnectionClosesDuringTheFirst()
    {
        // Both answers are ready, but do not fit into one message.
        var (connection, peer) = Peer.Connect(new JsonRpcOptions { MaxMessageBytes = 1024 }, new LargeService());
        peer.OnMessage = message =>
        {
            if (message.Contains("\"id\":1", StringComparison.Ordinal)) _ = connection.CloseAsync();
        };
        _ = peer.SendAsync("""[{"jsonrpc":"2.0","id":1,"method":"test.large/get","params":[700]},{"jsonrpc":"2.0","id":2,"method":"test.large/get","params":[700]}]""");
        await connection.Completion.WaitAsync(Expect.Limit);
        Assert.Contains("\"id\":1", peer.Take());
        Assert.Contains("\"id\":2", peer.Take());
        Assert.Contains("$/closed", peer.Take());
        Assert.IsEmpty(peer.Received);
    }

    [TestMethod]
    public async Task CallsOfAServiceDoNotJoinTheGroupOfTheCaller()
    {
        // With the memory transport the service runs on this thread, while the client cancels inside of its group.
        var other = Peer.Connect();
        var isOpen = true;
        var pair = new Pair(new HandWrittenService
        {
            SetTime = (time, cancellationToken) =>
            {
                cancellationToken.Register(() =>
                {
                    isOpen = JsonRpcGroup.IsOpen;
                    _ = other.Connection.GetClient<IHandWritten>().AddAsync(1, 2).AsTask();
                });
                return new TaskCompletionSource().Task;
            },
        });
        using var source = new CancellationTokenSource();
        var call = pair.Client.SetTimeAsync(default, source.Token);
        using (JsonRpcGroup.Begin())
        {
            source.Cancel();
            Assert.IsFalse(isOpen);
            Assert.IsTrue(JsonRpcGroup.IsOpen);
            Assert.HasCount(1, other.Peer.Received);
        }
        await Expect.CancelledAsync(call);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task GroupThatAMethodLeavesOpenIsEnded(bool isIsolated, bool isAsync)
    {
        var other = Peer.Connect();
        var client = other.Connection.GetClient<IHandWritten>();
        var failures = new List<JsonRpcFailure>();
        Task<int>? forgotten = null;
        var (_, peer) = Peer.Connect(new JsonRpcOptions { OnFailure = failures.Add }, new HandWrittenService
        {
            Add = (left, _, _) =>
            {
                if (left == 0) return new ValueTask<int>(0);
                return isAsync ? WaitAsync() : Forget();

                ValueTask<int> Forget()
                {
                    JsonRpcGroup.Begin();
                    forgotten = client.AddAsync(1, 2).AsTask();
                    return new ValueTask<int>(7);
                }

                // The call that it waits for would only leave with the end of the group.
                async ValueTask<int> WaitAsync()
                {
                    JsonRpcGroup.Begin();
                    forgotten = client.AddAsync(1, 2).AsTask();
                    try
                    {
                        return await forgotten;
                    }
                    catch (JsonRpcException)
                    {
                        return 7;
                    }
                }
            },
        });

        // A call in a group is always isolated.
        var call = """{"jsonrpc":"2.0","id":1,"method":"test.hand/add","params":[1,0]}""";
        var answered = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        peer.OnMessage = message => answered.TrySetResult(message);
        await peer.SendAsync(isIsolated ? $"[{call}]" : call);
        Assert.Contains("\"result\":7", await answered.Task.WaitAsync(Expect.Limit));
        Assert.IsFalse((await Expect.ErrorAsync(JsonRpcErrorCodes.WrongState, forgotten!)).MayHaveRun);
        Assert.IsEmpty(other.Peer.Received);
        Assert.AreEqual("test.hand/add", failures.Single().Method?.Name);
        Assert.IsInstanceOfType<InvalidOperationException>(failures.Single().Exception);

        // The next method on the thread has nothing to do with it.
        await peer.SendAsync(call.Replace("[1,0]", "[0,0]"));
        Assert.HasCount(1, failures);
    }

    [TestMethod]
    public async Task AllGroupsThatAreLeftOpenAreEnded()
    {
        // Each callback of the cancellation runs as code of its own, so its group does not join the one before.
        var other = Peer.Connect();
        var failures = new List<JsonRpcFailure>();
        List<Task> forgotten = [], callbacks = [];
        var (_, peer) = Peer.Connect(new JsonRpcOptions { OnFailure = failures.Add }, new HandWrittenService
        {
            SetTime = (_, cancellationToken) =>
            {
                for (var i = 0; i < 3; i++) cancellationToken.Register(() => callbacks.Add(ForgetAsync()));
                return new TaskCompletionSource().Task;
            },
        });
        await peer.SendAsync("""{"jsonrpc":"2.0","id":1,"method":"test.hand/setTime","params":["2026-12-22T18:00:00+00:00"]}""");
        await peer.SendAsync("""{"jsonrpc":"2.0","method":"$/cancelRequest","params":{"id":1}}""");
        Assert.HasCount(3, forgotten);
        Assert.HasCount(3, failures);
        foreach (var call in forgotten) await Expect.ErrorAsync(JsonRpcErrorCodes.WrongState, call);
        Assert.IsEmpty(other.Peer.Received);

        async Task ForgetAsync()
        {
            JsonRpcGroup.Begin();
            forgotten.Add(other.Connection.GetClient<IHandWritten>().SetTimeAsync(default, default));
            await Task.CompletedTask;
        }
    }

    [TestMethod]
    public async Task GroupThatAMethodLeavesOpenDoesNotTouchTheGroupOfTheCaller()
    {
        // With the memory transport the service runs on this thread, while the client cancels inside of its group.
        var other = Peer.Connect();
        var client = other.Connection.GetClient<IHandWritten>();
        Task? forgotten = null;
        var pair = new Pair(new HandWrittenService
        {
            SetTime = (_, cancellationToken) =>
            {
                cancellationToken.Register(() =>
                {
                    JsonRpcGroup.Begin();
                    forgotten = client.AddAsync(1, 2).AsTask();
                });
                return new TaskCompletionSource().Task;
            },
        });
        using var source = new CancellationTokenSource();
        var call = pair.Client.SetTimeAsync(default, source.Token);
        using (JsonRpcGroup.Begin())
        {
            source.Cancel();
            Assert.IsNotNull(forgotten);
            _ = client.SetTimeAsync(default, default);
            Assert.IsEmpty(other.Peer.Received);
        }
        await Expect.ErrorAsync(JsonRpcErrorCodes.WrongState, forgotten);
        Assert.HasCount(1, other.Peer.Received);
        await Expect.CancelledAsync(call);
    }

    [TestMethod]
    public void SecondDisposeThrows()
    {
        var twice = Assert.ThrowsExactly<InvalidOperationException>(static () =>
        {
            using var group = JsonRpcGroup.Begin();
            group.Dispose();
        });
        StringAssert.Contains(twice.Message, "already");
    }

    [TestMethod]
    public async Task CallsFailWhenAnotherThreadEndsTheGroup()
    {
        // The compiler does not allow it, so the test uses the object behind it.
        // There is no await here either while the group is open: other tests would get this thread, and their calls would join.
        var (connection, peer) = Peer.Connect();
        var open = OpenGroup.Begin()!;
        var call = connection.GetClient<IHandWritten>().SetTimeAsync(default, default);
        var thread = new Thread(() => Assert.ThrowsExactly<InvalidOperationException>(open.End));
        thread.Start();
        thread.Join();
        Assert.IsTrue(call.IsCompleted);
        Assert.IsEmpty(peer.Received);

        // This thread goes on without the group.
        Assert.IsFalse(JsonRpcGroup.IsOpen);
        _ = connection.GetClient<IHandWritten>().SetTimeAsync(default, default);
        Assert.HasCount(1, peer.Received);
        using (JsonRpcGroup.Begin()) Assert.IsTrue(JsonRpcGroup.IsOpen);
        Assert.IsFalse((await Expect.ErrorAsync(JsonRpcErrorCodes.WrongState, call)).MayHaveRun);
    }

    [TestMethod]
    public async Task CallsFailWhenAnAwaitHasLostTheGroup()
    {
        // With runtime async an await in the block compiles. After it the struct is empty, and the code can be on another thread.
        var (connection, peer) = Peer.Connect();
        var client = connection.GetClient<IHandWritten>();
        foreach (var isOtherThread in new[] { true, false })
        {
            _ = JsonRpcGroup.Begin();
            var call = client.SetTimeAsync(default, default);
            if (isOtherThread) Task.Factory.StartNew(End, default, TaskCreationOptions.LongRunning, TaskScheduler.Default).GetAwaiter().GetResult();
            else End();
            Assert.IsTrue(call.IsCompleted);
            Assert.IsFalse(JsonRpcGroup.IsOpen);
            Assert.IsEmpty(peer.Received);
            _ = client.SetTimeAsync(default, default);
            Assert.AreEqual("test.hand/setTime", JsonDocument.Parse(peer.Take()).RootElement.GetProperty("method").GetString());
            Assert.IsFalse((await Expect.ErrorAsync(JsonRpcErrorCodes.WrongState, call)).MayHaveRun);
        }
        End();

        static void End() => Assert.ThrowsExactly<InvalidOperationException>(static () => default(JsonRpcGroup).Dispose());
    }

    [TestMethod]
    public void OtherCodeOnTheThreadDoesNotJoin()
    {
        // As when the thread of the pool goes on with other work, while the code that has begun the group waits.
        var (connection, peer) = Peer.Connect();
        var client = connection.GetClient<IHandWritten>();
        var other = ExecutionContext.Capture()!;
        using (JsonRpcGroup.Begin())
        {
            _ = client.SetTimeAsync(default, default);
            ExecutionContext.Run(other, _ =>
            {
                Assert.IsTrue(JsonRpcGroup.IsOpen);
                client.SetTimeAsync(default, default);
                Assert.HasCount(1, peer.Received);
                using (JsonRpcGroup.Begin())
                {
                    client.SetTimeAsync(default, default);
                    client.SetTimeAsync(default, default);
                }
                Assert.HasCount(2, peer.Received);
            }, null);

            // The first group goes on.
            _ = client.SetTimeAsync(default, default);
            Assert.HasCount(2, peer.Received);
        }
        Assert.HasCount(3, peer.Received);
        Assert.IsFalse(JsonRpcGroup.IsOpen);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task OuterGroupSurvivesInnerGroupDisposedOnAnotherThread(bool hasCallAfter)
    {
        var (connection, peer) = Peer.Connect();
        var client = connection.GetClient<IHandWritten>();
        var other = ExecutionContext.Capture()!;
        Task first, innerCall = null!;
        Task? second = null;
        using (JsonRpcGroup.Begin())
        {
            first = client.SetTimeAsync(default, default);
            ExecutionContext.Run(other, _ =>
            {
                var inner = OpenGroup.Begin()!;
                innerCall = client.SetTimeAsync(default, default);
                var thread = new Thread(() => Assert.ThrowsExactly<InvalidOperationException>(inner.End));
                thread.Start();
                thread.Join();
            }, null);

            if (hasCallAfter) second = client.SetTimeAsync(default, default);
            Assert.IsEmpty(peer.Received);
        }

        Assert.IsFalse(JsonRpcGroup.IsOpen);
        await Expect.ErrorAsync(JsonRpcErrorCodes.WrongState, innerCall);
        Assert.HasCount(1, peer.Received);
        var sent = peer.Take();
        if (hasCallAfter)
        {
            using var doc = JsonDocument.Parse(sent);
            Assert.AreEqual(2, doc.RootElement.GetArrayLength());
            Assert.IsFalse(second!.IsCompleted);
        }
        Assert.IsFalse(first.IsCompleted);
    }

    [TestMethod]
    public async Task AttachmentsOfAGroup()
    {
        var all = new Handles();
        var (one, two) = JsonRpcMemoryTransport.CreatePair(4, static handle => ((Handle)handle).Copy());
        var messages = new List<string>();
        var service = new FileService(all);
        var connection = new JsonRpcConnection(new SendTransport(one, (message, send) => { messages.Add(Encoding.UTF8.GetString(message.Json.Span)); return send(); }));
        connection.Serve<IFiles>(service);
        connection.Start();
        var clientConnection = new JsonRpcConnection(new SendTransport(two, (message, send) => { messages.Add(Encoding.UTF8.GetString(message.Json.Span)); return send(); }));
        clientConnection.Start();
        var client = clientConnection.GetClient<IFiles>();
        using (var a = all.Create("a"))
        using (var b = all.Create("b"))
        using (var source = new CancellationTokenSource())
        {
            Task<string> read, refused;
            Task<Handle[]> open, cancelled, second;
            Task ping;
            using (JsonRpcGroup.Begin())
            {
                read = client.ReadAsync(a, b, default);
                ping = client.PingAsync(default);
                cancelled = client.OpenAsync(b, source.Token);
                source.Cancel();
                open = client.OpenAsync(b, default);
                second = client.OpenAsync(a, default);
                refused = client.ReadAsync(a, b, default);
            }
            await Expect.CancelledAsync(cancelled);
            await ping.WaitAsync(Expect.Limit);
            await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, refused);
            Assert.AreEqual("ab", await read.WaitAsync(Expect.Limit));
            foreach (var file in (await open.WaitAsync(Expect.Limit)).Concat(await second.WaitAsync(Expect.Limit))) file.Dispose();
            StringAssert.Contains(messages[0], """{"first":{"$fd":0},"second":{"$fd":1}},"attachments":2},""");
            StringAssert.Contains(messages[0], """{"folder":{"$fd":0}},"attachments":1},""");
            StringAssert.Contains(messages[1], """{"jsonrpc":"2.0","id":3,"result":[{"$fd":0},{"$fd":1}],"attachments":2}""");

            // What belongs to no part, to a broken part or to a part after the limit.
            foreach (var json in new[]
            {
                """[{"jsonrpc":"2.0","id":1,"method":"test.files/ping"}]""",
                """[{"jsonrpc":"2.0","id":1,"method":"test.files/open","params":[{"$fd":5}],"attachments":1},{"jsonrpc":"2.0","id":2,"method":"test.files/open","params":[{"$fd":0}],"attachments":3}]""",
                """[{"jsonrpc":"2.0","id":1,"result":1,"attachments":1},{"jsonrpc":"2.0","id":2,"method":"none","attachments":1}]""",
            })
            {
                var pair = JsonRpcMemoryTransport.CreatePair(4, static handle => ((Handle)handle).Copy());
                var raw = new JsonRpcConnection(pair.One);
                raw.Serve<IFiles>(service);
                raw.Start();
                _ = pair.Two.ReceiveAsync(int.MaxValue, default).AsTask();
                await pair.Two.SendAsync(new JsonRpcMessage(Encoding.UTF8.GetBytes(json), [a, b]), default);
                await pair.Two.DisposeAsync();
            }
        }
        await clientConnection.CloseAsync();
        all.AssertDisposedOnce();
    }

    [TestMethod]
    [Timeout(120_000)]
    public async Task RaceOfGroupsWithCancellationAndEnd()
    {
        var run = new ConcurrentDictionary<int, int>();
        var number = 0;
        var current = Create();
        var client = JsonRpcContract<IHandWritten>.Info.CreateClient(new Provider(() =>
        {
            var connection = Volatile.Read(ref current);
            if (!connection.Closed.IsCancellationRequested) return connection;
            var next = Create();
            return Interlocked.CompareExchange(ref current, next, connection) == connection ? next : Volatile.Read(ref current);
        }));

        await Task.WhenAll(Enumerable.Range(0, 4).Select(thread => Task.Run(async () =>
        {
            var random = new Random(thread);
            for (var i = 0; i < 1_500; i++)
            {
                using var source = new CancellationTokenSource();
                var numbers = Enumerable.Range(0, random.Next(1, 6)).Select(_ => Interlocked.Increment(ref number)).ToArray();
                var calls = new List<(int Number, Task Task)>();
                var isCancelled = random.Next(3) == 0;
                if (i % 50 == 25) _ = Task.Run(() => Volatile.Read(ref current).CloseAsync().AsTask());
                using (JsonRpcGroup.Begin())
                {
                    foreach (var one in numbers) calls.Add((one, client.SetTimeAsync(DateTimeOffset.UnixEpoch.AddSeconds(one), source.Token)));
                }
                if (isCancelled) source.Cancel();
                foreach (var (one, task) in calls)
                {
                    try
                    {
                        await task.WaitAsync(Expect.Limit);
                        Assert.AreEqual(1, run.GetValueOrDefault(one));
                    }
                    catch (OperationCanceledException)
                    {
                        Assert.IsTrue(isCancelled);
                    }
                    catch (JsonRpcException exception)
                    {
                        Assert.AreEqual(JsonRpcErrorCodes.Unavailable, exception.Code);
                        if (!exception.MayHaveRun) Assert.AreEqual(0, run.GetValueOrDefault(one));
                    }
                }
            }
        })));
        Assert.IsTrue(run.Values.All(static count => count == 1));

        JsonRpcConnection Create() => new Pair(new HandWrittenService
        {
            SetTime = async (time, _) =>
            {
                var one = (int)(time - DateTimeOffset.UnixEpoch).TotalSeconds;
                run.AddOrUpdate(one, 1, static (_, count) => count + 1);
                if (one % 3 == 0) await Task.Yield();
            },
        }).ClientConnection;
    }
}
