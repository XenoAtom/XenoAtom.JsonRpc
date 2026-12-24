// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text;
using System.Text.Json;
using XenoAtom.JsonRpc.Tests.HandWritten;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>What waits to be sent, and the limit <see cref="JsonRpcOptions.MaxQueuedBytes"/> for it.</summary>
[TestClass]
[DoNotParallelize] // It measures the memory of the process.
public sealed class WaitingMessageTests
{
    private const string Add = """{"jsonrpc":"2.0","id":1,"method":"test.hand/add","params":[1,2]}""";

    public TestContext TestContext { get; set; } = null!;

    /// <summary>Another side that calls and never reads must not cost more memory than the limit says.</summary>
    [TestMethod]
    [DataRow("results", Add)]
    [DataRow("errors", """{"jsonrpc":"2.0","id":1,"method":"none"}""")]
    [DataRow("groups", $"[{Add}]")]
    [DataRow("values of streams", """{"jsonrpc":"2.0","id":1,"method":"test.stream/count","params":[1]}""")]
    [DataRow("large results", """{"jsonrpc":"2.0","id":1,"method":"test.large/get","params":[33000]}""")]
    [DataRow("results with attachments", """{"jsonrpc":"2.0","id":1,"method":"test.files/open","params":[{"$fd":0}]}""")]
    public async Task AnswersHoldNoMoreThanTheLimit(string name, string call)
    {
        const int Limit = 1024 * 1024;
        var handles = new Handles();
        var file = handles.Create("a");
        var files = new FileService(handles) { Open = (_, _) => Task.FromResult<Handle[]>([file]) };
        var (one, two) = JsonRpcMemoryTransport.CreatePair(1, static handle => handle);
        var gate = new TaskCompletionSource();
        await using var connection = new JsonRpcConnection(new SendTransport(one, (_, _) => new ValueTask(gate.Task)), new JsonRpcOptions { MaxQueuedBytes = Limit });
        await using var peer = two; // Its end is first, so that the connection does not wait for it.
        connection.Serve<IHandWritten>(new HandWrittenService());
        connection.Serve<IStreams>(new StreamService());
        connection.Serve<ILarge>(new LargeService());
        connection.Serve<IFiles>(files);
        connection.Start();
        var message = new JsonRpcMessage(Encoding.UTF8.GetBytes(call), call.Contains("$fd") ? [file] : []);

        var before = GC.GetTotalMemory(forceFullCollection: true);
        var count = 0;
        while (two.SendAsync(message, default).IsCompleted)
        {
            // The service writes down each call.
            files.Calls.Clear();
            count++;
        }
        var bytes = GC.GetTotalMemory(forceFullCollection: true) - before;
        TestContext.WriteLine($"{count} {name} hold {bytes / 1024} KiB, {bytes / count} bytes each");
        Assert.IsGreaterThan(10, count);

        // The first one is with the transport, and the one that reaches the limit still comes.
        Assert.IsLessThan(Limit + Limit / 2, bytes);
        gate.SetResult();
    }

    [TestMethod]
    public async Task ReadingGoesOnWhenHalfOfTheLimitIsLeft()
    {
        // What one of these answers holds: an array of 64 bytes with its header, and its place in the queue.
        const int Answer = 168;
        var (one, two) = JsonRpcMemoryTransport.CreatePair();
        await using var connection = new JsonRpcConnection(one, new JsonRpcOptions { MaxQueuedBytes = 100 * Answer, TimeProvider = new ManualTime() });
        await using var peer = two; // Its end is first, so that the connection does not wait for it.
        connection.Serve<IHandWritten>(new HandWrittenService());
        connection.Start();

        // The first answer is with the transport. The last call is read, but this transport tells it only when the connection asks for the next one.
        var message = new JsonRpcMessage(Encoding.UTF8.GetBytes(Add));
        var waiting = 0;
        ValueTask call;
        while ((call = two.SendAsync(message, default)).IsCompleted) waiting++;
        var paused = call.AsTask();
        Assert.AreEqual(101, waiting);

        // The next answer leaves the queue when the one before is read.
        await two.ReceiveAsync(1024, default);
        for (; waiting > 51; waiting--) await two.ReceiveAsync(1024, default);

        // It would go on on another thread, a moment later.
        await Task.WhenAny(paused, Task.Delay(50));
        Assert.IsFalse(paused.IsCompleted);
        await two.ReceiveAsync(1024, default);
        await paused.WaitAsync(Expect.Limit);
        Assert.IsFalse(connection.Closed.IsCancellationRequested);
    }

    /// <summary>An answer waits in its group for the slowest call, and its own call does not count anymore. The other side can open many groups with a call that does not end.</summary>
    [TestMethod]
    [DataRow(true, DisplayName = "The other side reads")]
    [DataRow(false, DisplayName = "The other side does not read")]
    public async Task AnswersInOpenGroupsHoldNoMoreThanTheLimit(bool isReading)
    {
        const int Groups = 100, Calls = 63, Limit = 256 * 1024;
        var slow = new TaskCompletionSource<int>();
        var (connection, peer) = Peer.Connect(new JsonRpcOptions { MaxQueuedBytes = Limit }, new HandWrittenService { Add = (left, _, _) => left < 0 ? new ValueTask<int>(slow.Task) : new ValueTask<int>(left) }, isReading);
        await using var lifetime = connection;
        var before = GC.GetTotalMemory(forceFullCollection: true);
        for (var group = 0; group < Groups; group++)
        {
            // The slow call is the first one.
            var first = group * (Calls + 1);
            var sending = peer.SendAsync("[" + string.Join(',', Enumerable.Range(0, Calls + 1).Select(i => $$$"""{"jsonrpc":"2.0","id":{{{first + i}}},"method":"test.hand/add","params":[{{{(i == 0 ? -1 : i)}}},0]}""")) + "]");
            if (!sending.IsCompleted) break;
        }
        var texts = peer.Received.Sum(static text => 2L * text.Length);
        var bytes = GC.GetTotalMemory(forceFullCollection: true) - before - texts;
        TestContext.WriteLine($"The answers in open groups hold {bytes / 1024} KiB");

        // With the slow calls, which take about 1 KiB each.
        Assert.IsLessThan(3 * Limit, bytes);
        if (isReading)
        {
            // Each call gets one answer.
            slow.SetResult(0);
            Assert.IsTrue(SpinWait.SpinUntil(() => GetAnswerCount(peer) == Groups * (Calls + 1), Expect.Limit));
            var ids = peer.Received.SelectMany(static text => JsonDocument.Parse(text).RootElement.EnumerateArray()).Select(static answer => answer.GetProperty("id").GetInt32()).Order().ToArray();
            CollectionAssert.AreEqual(Enumerable.Range(0, Groups * (Calls + 1)).ToArray(), ids);
        }
        await peer.CloseAsync();
    }

    /// <summary>Each group has only one answer that waits, and its array has 64 KiB. So three groups can wait, and with the fourth one the answers of all of them leave.</summary>
    [TestMethod]
    [DataRow(true, DisplayName = "The other side reads")]
    [DataRow(false, DisplayName = "The other side does not read")]
    public async Task AnswersOfAllOpenGroupsLeaveAtTheLimit(bool isReading)
    {
        const int Groups = 10;
        var slow = new TaskCompletionSource<int>();
        var (connection, peer) = Peer.Connect(new JsonRpcOptions { MaxQueuedBytes = 256 * 1024 }, new object[] { new HandWrittenService { Add = (_, _, _) => new ValueTask<int>(slow.Task) }, new LargeService() }, isReading);
        await using var lifetime = connection;
        var sending = new List<Task>();
        for (var group = 0; group < Groups; group++)
        {
            sending.Add(peer.SendAsync($$"""[{"jsonrpc":"2.0","id":{{2 * group}},"method":"test.hand/add","params":[1,2]},{"jsonrpc":"2.0","id":{{2 * group + 1}},"method":"test.large/get","params":[40000]}]"""));
        }

        if (isReading)
        {
            // Those of the last two groups wait.
            Assert.AreEqual(8, GetAnswerCount(peer));
        }
        else
        {
            // One is with the transport, and the next four are in the queue. So the connection has read the fifth group, and not the sixth.
            Assert.AreEqual(4, sending.Count(static task => task.IsCompleted));
            peer.Read();
        }

        slow.SetResult(0);
        await Task.WhenAll(sending).WaitAsync(Expect.Limit);
        Assert.IsTrue(SpinWait.SpinUntil(() => GetAnswerCount(peer) == 2 * Groups, Expect.Limit));
        await peer.CloseAsync();
    }

    private static int GetAnswerCount(Peer peer) => peer.Received.Sum(static text => JsonDocument.Parse(text).RootElement.GetArrayLength());

    /// <summary>One-way calls do not count for <see cref="JsonRpcOptions.MaxCalls"/>, so only the bytes limit them. The memory for each one is not a part of this limit.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CallsCountWithTheirLength(bool doAnswersWait)
    {
        const int Limit = 1024 * 1024;
        var (one, two) = JsonRpcMemoryTransport.CreatePair();
        await using var connection = new JsonRpcConnection(one, new JsonRpcOptions { MaxQueuedBytes = Limit, Deadline = Timeout.InfiniteTimeSpan });
        await using var peer = two; // Its end is first, so that the connection does not wait for it.
        connection.Serve<IHandWritten>(new HandWrittenService());
        connection.Start();
        var client = connection.GetClient<IHandWritten>();
        var answers = 0;
        if (doAnswersWait)
        {
            // The first one is with the transport.
            for (; answers < 1000; answers++) await two.SendAsync(new JsonRpcMessage(Encoding.UTF8.GetBytes(Add)), default);
            answers--;
        }
        else
        {
            _ = client.LogAsync("", null, default);
        }

        var before = GC.GetTotalMemory(forceFullCollection: true);
        var calls = new List<Task>();
        while (client.LogAsync("", null, default).AsTask() is { IsFaulted: false } call) calls.Add(call);
        var bytes = GC.GetTotalMemory(forceFullCollection: true) - before;
        TestContext.WriteLine($"{calls.Count} calls hold {bytes / 1024} KiB, {bytes / calls.Count} bytes each");
        Assert.AreEqual((Limit - answers * """{"jsonrpc":"2.0","id":1,"result":3}""".Length) / """{"jsonrpc":"2.0","method":"test.hand/log","params":{"message":"","category":null}}""".Length, calls.Count);
        Assert.IsLessThan(700, bytes / calls.Count);

        // They leave complete and in their order.
        for (var i = 0; i < answers + 1; i++) await two.ReceiveAsync(1024, default);
        for (var i = 0; i < 100; i++) Assert.AreEqual("""{"jsonrpc":"2.0","method":"test.hand/log","params":{"message":"","category":null}}""", Encoding.UTF8.GetString((await two.ReceiveAsync(1024, default))!.Value.Json.Span));
        await Task.WhenAll(calls[..99]).WaitAsync(Expect.Limit);
    }
}
