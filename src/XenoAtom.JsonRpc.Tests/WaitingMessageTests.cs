// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text;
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
