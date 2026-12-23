// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using XenoAtom.JsonRpc.Tests.HandWritten;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>Broken messages, many calls at once and races. Nothing of it throws out of a connection, answers twice or hangs.</summary>
[TestClass]
public sealed class RobustnessTests
{
    private static readonly string[] s_messages =
    [
        """{"jsonrpc":"2.0","id":7,"method":"test.hand/setTime","params":{"time":"2026-12-22T18:00:00+00:00"},"traceparent":"00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01"}""",
        """{"jsonrpc":"2.0","id":"ab\u00e4ü","method":"test.hand/find","params":{"kind":"Current","query":{"text":"ä\n","maximum":2},"age":"1.02:03:04","data":"AQL/"}}""",
        """{"jsonrpc":"2.0","id":9,"method":"test.hand/add","params":[1,2]}""",
        """{"jsonrpc":"2.0","method":"test.hand/log","params":{"message":"a","category":null}}""",
        """{"jsonrpc":"2.0","id":1,"result":{"now":"2026-12-22T18:00:00+00:00","isSynchronized":true}}""",
        """{"jsonrpc":"2.0","id":1,"error":{"code":-32010,"message":"Denied","data":{"permission":"test.hand/set"}}}""",
        """{"jsonrpc":"2.0","method":"$/cancelRequest","params":{"id":7}}""",
        """{"jsonrpc":"2.0","id":2,"result":{"token":7,"values":[1,2]}}""",
        """{"jsonrpc":"2.0","id":9,"method":"test.stream/watch"}""",
        """{"jsonrpc":"2.0","id":9,"method":"$/enumerator/next","params":{"token":1}}""",
        """{"jsonrpc":"2.0","method":"$/enumerator/abort","params":{"token":1}}""",
        """[{"jsonrpc":"2.0","id":9,"method":"test.hand/add","params":[1,2]},{"jsonrpc":"2.0","method":"test.hand/log","params":["a"]},{"jsonrpc":"2.0","id":10,"method":"none"}]""",
        """[{"jsonrpc":"2.0","id":2,"result":{"token":7,"values":[1]}},{"jsonrpc":"2.0","id":1,"error":{"code":5,"message":"a"}}]""",
        """{"jsonrpc":"2.0","method":"$/closed","params":{"code":-32010,"message":"Denied","data":{"permission":"a"},"last":17}}""",
    ];

    [TestMethod]
    public async Task MessageCutAtEachByte()
    {
        foreach (var message in s_messages)
        {
            var bytes = Encoding.UTF8.GetBytes(message);
            for (var length = 0; length < bytes.Length; length++)
            {
                var (connection, peer, failures) = Create();
                _ = peer.SendAsync(bytes[..length]);
                StringAssert.StartsWith(peer.Take(), """{"jsonrpc":"2.0","id":null,"error":{"code":-32700""");
                await Expect.ErrorAsync(JsonRpcErrorCodes.ParseError, connection.Completion);
                Assert.IsEmpty(failures);
            }
        }
    }

    [TestMethod]
    [Timeout(120_000)]
    public async Task RandomChangesOfBytes()
    {
        var random = new Random(20261222);
        var ended = 0;
        for (var i = 0; i < 100_000; i++)
        {
            // Each connection leaves some work to the pool of threads. This waits until it is done, otherwise the tests beside this one wait behind thousands of items, longer than their deadlines.
            if (i % 100 == 0) await Task.Yield();
            var bytes = Encoding.UTF8.GetBytes(s_messages[random.Next(s_messages.Length)]).ToList();
            for (var change = random.Next(1, 4); change > 0; change--)
            {
                var position = random.Next(bytes.Count);
                switch (random.Next(5))
                {
                    case 0: bytes[position] = (byte)random.Next(256); break;
                    case 1: bytes.RemoveAt(position); break;
                    case 2: bytes.Insert(position, (byte)"{}[]\",:\\0-n"[random.Next(11)]); break;
                    case 3: bytes[position] = (byte)random.Next(32, 127); break;
                    case 4:
                        var count = random.Next(1, Math.Min(12, bytes.Count - position + 1));
                        bytes.InsertRange(random.Next(bytes.Count), bytes.GetRange(position, count));
                        break;
                }
            }

            var message = bytes.ToArray();
            var text = Encoding.UTF8.GetString(message);
            var (connection, peer, failures) = Create();
            var send = peer.SendAsync(message);
            var isJson = IsJson(message);

            // Whatever is sent is JSON again, and each message has at most one answer. Before the end there is $/closed, and the stream of the client asks for more values.
            var answers = peer.Received.Where(IsAnswer).ToArray();
            Assert.IsLessThanOrEqualTo(1, answers.Length, text);
            foreach (var answer in peer.Received) JsonDocument.Parse(answer).Dispose();
            Assert.IsEmpty(failures.Where(failure => failure.Exception is not JsonRpcException), text);
            if (!isJson) Assert.IsTrue(connection.Closed.IsCancellationRequested, text);

            if (connection.Closed.IsCancellationRequested)
            {
                ended++;
                if (!isJson) await Expect.ErrorAsync(JsonRpcErrorCodes.ParseError, connection.Completion);
                _ = send.Exception;
            }
            else
            {
                Assert.IsTrue(send.IsCompletedSuccessfully, text);
                peer.Received.Clear();
                await peer.SendAsync("""{"jsonrpc":"2.0","id":50,"method":"test.hand/add","params":[1,2]}""");

                // The stream of the client can ask for its next value on another thread at this moment, which then also sends the answers to both messages.
                const string last = """{"jsonrpc":"2.0","id":50,"result":3}""";
                Assert.IsTrue(SpinWait.SpinUntil(() => peer.Received.Contains(last), Expect.Limit), text);
                var late = peer.Received.Where(IsAnswer).ToArray();
                Assert.AreEqual(last, late[^1], text);
                Assert.IsLessThanOrEqualTo(2, answers.Length + late.Length, text);
            }
        }
        Assert.IsGreaterThan(1000, ended);
        Assert.IsLessThan(99_000, ended);

        static bool IsAnswer(string message) => !message.Contains("\"method\"", StringComparison.Ordinal);
    }

    [TestMethod]
    [DataRow("""{"jsonrpc":"2.0","id":7,"method":"test.hand/add","params":DEEP}""", "7")]
    [DataRow("""{"id":"a","params":[DEEP],"jsonrpc":"2.0","method":"test.hand/add"}""", "\"a\"")]
    [DataRow("""{"jsonrpc":"2.0","method":"test.hand/log","params":DEEP}""", "null")]
    [DataRow("DEEP", "null")]
    public async Task DeepMessageIsAnInvalidRequest(string message, string id)
    {
        foreach (var depth in new[] { 40, 1_000, 15_000 })
        {
            foreach (var (open, close) in new[] { ("[", "]"), ("{\"a\":", "}") })
            {
                var (connection, peer, _) = Create();
                var deep = string.Concat(Enumerable.Repeat(open, depth)) + "1" + string.Concat(Enumerable.Repeat(close, depth));
                if (deep.Length > 60_000) continue;
                await peer.SendAsync(message.Replace("DEEP", deep, StringComparison.Ordinal));
                var error = $$$"""{"jsonrpc":"2.0","id":{{{id}}},"error":{"code":-32600,"message":"Invalid request"}}""";

                // An array is a group, here with one part that is no call.
                Assert.AreEqual(message == "DEEP" && open == "[" ? $"[{error}]" : error, peer.Take());
                Assert.IsFalse(connection.Completion.IsCompleted);
            }
        }
    }

    [TestMethod]
    public async Task DepthIsAllowedUpToItsLimit()
    {
        var (_, peer) = Peer.Connect(new JsonRpcOptions { MaxDepth = 8 }, new HandWrittenService());

        // The message is the first level and its parameters the second.
        await peer.SendAsync("""{"jsonrpc":"2.0","id":1,"method":"test.hand/add","params":[[[[[[[]]]]]]]}""");
        StringAssert.Contains(peer.Take(), "-32602");
        await peer.SendAsync("""{"jsonrpc":"2.0","id":1,"method":"test.hand/add","params":[[[[[[[[]]]]]]]]}""");
        StringAssert.Contains(peer.Take(), "-32600");
    }

    [TestMethod]
    [Timeout(120_000)]
    public async Task TenThousandCallsAtOnce()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = new JsonRpcOptions { MaxCalls = 10_000 };
        var pair = new Pair(new HandWrittenService { Add = async (left, right, _) => { await gate.Task; return left + right; } }, options, options);
        var calls = new ConcurrentBag<Task<bool>>();
        await Parallel.ForAsync(0, 10_000, (i, _) =>
        {
            calls.Add(AddAsync(i));
            return ValueTask.CompletedTask;
        });
        await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, pair.Client.GetStateAsync(default));
        gate.SetResult();
        Assert.HasCount(10_000, await Task.WhenAll(calls).WaitAsync(Expect.Limit));
        Assert.IsTrue(calls.All(call => call.Result));
        Assert.AreEqual(3, await AddOneAsync());

        async Task<bool> AddAsync(int i) => await pair.Client.AddAsync(i, 5) == i + 5;
        async Task<int> AddOneAsync() => await pair.Client.AddAsync(1, 2);
    }

    [TestMethod]
    [Timeout(120_000)]
    public async Task ManyThreadsCallInBothDirections()
    {
        var (one, two) = JsonRpcMemoryTransport.CreatePair();
        var connections = new[] { new JsonRpcConnection(one), new JsonRpcConnection(two) };
        foreach (var connection in connections)
        {
            connection.Serve<IHandWritten>(new HandWrittenService { Add = async (left, right, _) => { if (left % 3 == 0) await Task.Yield(); return left + right; } });
            connection.Start();
        }

        await Task.WhenAll(Enumerable.Range(0, 16).Select(thread => Task.Run(async () =>
        {
            var client = connections[thread % 2].GetClient<IHandWritten>();
            for (var i = 0; i < 2_000; i++) Assert.AreEqual(i + thread, await client.AddAsync(i, thread));
        }))).WaitAsync(TimeSpan.FromSeconds(60));
    }

    [TestMethod]
    [Timeout(120_000)]
    public async Task RaceOfAnswerCancellationDeadlineAndEnd()
    {
        for (var round = 0; round < 1_000; round++)
        {
            var gates = new ConcurrentQueue<TaskCompletionSource<int>>();
            var time = new ManualTime();
            FailingTransport transport = null!;
            var pair = new Pair(new HandWrittenService
            {
                Add = (_, _, cancel) =>
                {
                    var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                    if (round % 2 == 0) cancel.Register(() => gate.TrySetCanceled(cancel));
                    gates.Enqueue(gate);
                    return new ValueTask<int>(gate.Task);
                },
            }, clientOptions: new JsonRpcOptions { TimeProvider = time }, wrapClient: inner => transport = new FailingTransport(inner));
            using var source = new CancellationTokenSource();
            var calls = new List<Task>();
            for (var i = 0; i < 4; i++) calls.Add(pair.Client.AddAsync(i, 0, i % 2 == 0 ? source.Token : default).AsTask());
            using var barrier = new Barrier(5);

            var racers = new Action[]
            {
                () => { foreach (var gate in gates) gate.TrySetResult(1); },
                source.Cancel,
                () => { if (round % 3 != 0) time.Advance(TimeSpan.FromSeconds(3)); },
                () => { if (round % 4 == 0) _ = pair.ClientConnection.CloseAsync(); else if (round % 4 == 1) _ = pair.ServiceConnection.CloseAsync(); else if (round % 4 == 2) transport.Fail(isRefusing: round % 8 == 2); },
                () => { lock (calls) calls.Add(pair.Client.LogAsync("a", null, source.Token).AsTask()); },
            }.Select(action => Task.Factory.StartNew(() => { barrier.SignalAndWait(); action(); }, default, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
            await Task.WhenAll(racers).WaitAsync(Expect.Limit);
            foreach (var gate in gates) gate.TrySetResult(1);

            // The other side does not close, so only the limit ends the calls after a failed send.
            time.Advance(TimeSpan.FromSeconds(1));
            foreach (var call in calls)
            {
                try
                {
                    await call.WaitAsync(Expect.Limit);
                }
                catch (JsonRpcException exception)
                {
                    Assert.IsTrue(exception.Code is JsonRpcErrorCodes.Unavailable or JsonRpcErrorCodes.DeadlineExceeded or JsonRpcErrorCodes.Cancelled, exception.ToString());
                }
                catch (OperationCanceledException) when (source.IsCancellationRequested)
                {
                }
            }

            await pair.ClientConnection.CloseAsync().AsTask().WaitAsync(Expect.Limit);
            await pair.ServiceConnection.CloseAsync().AsTask().WaitAsync(Expect.Limit);
            await Task.WhenAll(IgnoreAsync(pair.ClientConnection.Completion), IgnoreAsync(pair.ServiceConnection.Completion)).WaitAsync(Expect.Limit);
        }

        static async Task IgnoreAsync(Task task) => await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    [TestMethod]
    [Timeout(120_000)]
    public async Task CallsGoOnWhileConnectionsAreReplaced()
    {
        // Every call is idempotent, and each connection lives for a while, so nearly all of them succeed. None has a wrong result, for example from a buffer that was used again.
        var gate = new Lock();
        Pair? current = null;
        var client = JsonRpcContract<IHandWritten>.Info.CreateClient(new Provider(GetConnection));
        using var stop = new CancellationTokenSource();
        var closer = Task.Run(async () =>
        {
            for (var i = 0; i < 200; i++)
            {
                await Task.Delay(2);
                Pair? pair;
                lock (gate) pair = current;
                if (pair is not null) await (i % 2 == 0 ? pair.ClientConnection : pair.ServiceConnection).CloseAsync();
            }
            await stop.CancelAsync();
        });

        var succeeded = 0;
        var failed = 0;
        await Task.WhenAll(Enumerable.Range(0, 8).Select(thread => Task.Run(async () =>
        {
            for (var i = 0; !stop.IsCancellationRequested; i++)
            {
                try
                {
                    Assert.AreEqual((i * 8) + thread, await client.AddAsync(i * 8, thread).AsTask().WaitAsync(Expect.Limit));
                    Interlocked.Increment(ref succeeded);
                }
                catch (JsonRpcException exception)
                {
                    Assert.AreEqual(JsonRpcErrorCodes.Unavailable, exception.Code, exception.ToString());
                    Interlocked.Increment(ref failed);
                }
            }
        }))).WaitAsync(TimeSpan.FromSeconds(100));
        await closer;
        Assert.IsGreaterThan(failed * 10, succeeded, $"{succeeded} calls succeeded and {failed} failed.");

        JsonRpcConnection GetConnection()
        {
            lock (gate)
            {
                if (current is null || current.ClientConnection.Closed.IsCancellationRequested)
                {
                    current = new Pair(new HandWrittenService { Add = async (left, right, _) => { if (left % 16 == 0) await Task.Yield(); return left + right; } });
                }
                return current.ClientConnection;
            }
        }
    }

    [TestMethod]
    [Timeout(120_000)]
    public async Task CallsRunAtMostOnceWhileSendsFail()
    {
        // Each call has a number. The services count how often it ran, and this must fit to what its caller was told.
        const int threadCount = 8;
        const int callCount = 4_000;
        var runs = new int[threadCount * callCount];
        var gate = new Lock();
        var random = new Random(4711);
        Pair? current = null;
        var connectionCount = 0;
        var callsUntilFailure = 0;
        FailingTransport transport = null!;
        var service = new HandWrittenService
        {
            SetTime = async (time, _) =>
            {
                Interlocked.Increment(ref runs[(int)time.Ticks]);
                if (time.Ticks % 5 == 0) await Task.Yield();
            },
        };
        var client = JsonRpcContract<IHandWritten>.Info.CreateClient(new Provider(GetConnection));

        var succeeded = 0;
        await Task.WhenAll(Enumerable.Range(0, threadCount).Select(thread => Task.Run(async () =>
        {
            for (var i = 0; i < callCount; i++)
            {
                var number = (thread * callCount) + i;
                try
                {
                    await client.SetTimeAsync(new DateTimeOffset(number, TimeSpan.Zero), default).WaitAsync(Expect.Limit);
                    Assert.AreEqual(1, Volatile.Read(ref runs[number]));
                    Interlocked.Increment(ref succeeded);
                }
                catch (JsonRpcException exception)
                {
                    Assert.AreEqual(JsonRpcErrorCodes.Unavailable, exception.Code, exception.ToString());
                    Assert.IsLessThanOrEqualTo(exception.MayHaveRun ? 1 : 0, Volatile.Read(ref runs[number]), exception.ToString());
                }
            }
        }))).WaitAsync(TimeSpan.FromSeconds(100));
        Assert.IsTrue(runs.All(count => count <= 1));
        Assert.IsGreaterThan(10, connectionCount);
        Assert.IsGreaterThan(threadCount * callCount / 2, succeeded);

        JsonRpcConnection GetConnection()
        {
            lock (gate)
            {
                if (current is null || current.ClientConnection.Closed.IsCancellationRequested)
                {
                    connectionCount++;
                    var pair = current = new Pair(service, wrapClient: inner => transport = new FailingTransport(inner));
                    callsUntilFailure = random.Next(200);
                    pair.ClientConnection.Closed.Register(() => _ = Task.Run(() => pair.ServiceConnection.CloseAsync().AsTask()));
                }
                if (callsUntilFailure-- == 0) transport.Fail(isRefusing: connectionCount % 2 == 0);
                return current.ClientConnection;
            }
        }
    }

    [TestMethod]
    [Timeout(120_000)]
    public async Task EndWithAReasonNeverHangs()
    {
        for (var i = 0; i < 1_000; i++)
        {
            var pair = new Pair(new HandWrittenService { GetState = _ => new TaskCompletionSource<State>().Task });
            var calls = Task.Run(() => Enumerable.Range(0, 20).Select(_ => pair.Client.GetStateAsync(default)).ToArray());
            var first = Task.Run(() => pair.ServiceConnection.CloseAsync(new JsonRpcException(5, "Bye")).AsTask());
            var second = i % 2 == 0 ? Task.Run(() => pair.ClientConnection.CloseAsync().AsTask()) : Task.CompletedTask;
            await Task.WhenAll(first, second).WaitAsync(Expect.Limit);
            foreach (var call in await calls)
            {
                var exception = await Assert.ThrowsExactlyAsync<JsonRpcException>(() => call.WaitAsync(Expect.Limit));
                Assert.IsTrue(exception.Code is 5 or JsonRpcErrorCodes.Unavailable, exception.ToString());
            }
        }
    }

    private static (JsonRpcConnection Connection, Peer Peer, ConcurrentQueue<JsonRpcFailure> Failures) Create()
    {
        var failures = new ConcurrentQueue<JsonRpcFailure>();
        var (connection, peer) = Peer.Connect(new JsonRpcOptions { OnFailure = failures.Enqueue }, new object[] { new HandWrittenService(), new StreamService { Watch = static _ => new TestStream<int>() } });

        // A call and a stream that wait for the answers above, and an open stream of the service.
        _ = connection.GetClient<IHandWritten>().GetStateAsync(default);
        _ = connection.GetClient<IStreams>().WatchAsync(default).GetAsyncEnumerator().MoveNextAsync();
        _ = peer.SendAsync("""{"jsonrpc":"2.0","id":8,"method":"test.stream/watch"}""");
        peer.Received.Clear();
        return (connection, peer, failures);
    }

    private static bool IsJson(byte[] message)
    {
        try
        {
            var reader = new Utf8JsonReader(message, new JsonReaderOptions { MaxDepth = 1000 });
            while (reader.Read())
            {
            }
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
