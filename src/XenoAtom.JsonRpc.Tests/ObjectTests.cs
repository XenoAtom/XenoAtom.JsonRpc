// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using XenoAtom.JsonRpc.Generated;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>The objects that have a connection of their own.</summary>
[TestClass]
public sealed class ObjectTests
{
    [TestMethod]
    public async Task ObjectIsUsedAsAContract()
    {
        var handles = new Handles();
        var pair = new RoomPair(options: new JsonRpcOptions { Authorize = authorization => authorization.Permission != "test.rooms/clear" });
        var room = await pair.Client.OpenAsync("a", default).WaitAsync(Expect.Limit);
        Assert.AreEqual(2, await room.AddAsync(2, default).WaitAsync(Expect.Limit));
        Assert.AreEqual(5, await room.AddAsync(3, default).WaitAsync(Expect.Limit));
        await room.LogAsync("hello", default).WaitAsync(Expect.Limit);
        using (var file = handles.Create("file")) Assert.AreEqual("a:file", await room.SendAsync(file, default).WaitAsync(Expect.Limit));
        Assert.IsTrue(pair.Service.Rooms.TryPeek(out var instance));
        Assert.AreEqual("hello", instance.Texts.Single());
        Assert.AreEqual("test.rooms/clear", (await Expect.ErrorAsync(JsonRpcErrorCodes.Denied, room.ClearAsync(default))).Permission);

        var values = new List<int>();
        await foreach (var value in room.CountAsync(3, default))
        {
            values.Add(value);
            if (value == 2) break;
        }
        CollectionAssert.AreEqual(new[] { 0, 1, 2 }, values);

        // Each one has its own state and connection.
        var other = await pair.Client.OpenAsync("b", default).WaitAsync(Expect.Limit);
        Assert.AreEqual(1, await other.AddAsync(1, default).WaitAsync(Expect.Limit));
        Assert.HasCount(2, pair.Created);

        await room.DisposeAsync().AsTask().WaitAsync(Expect.Limit);
        SpinWait.SpinUntil(() => instance.DisposeCount > 0, Expect.Limit);
        Assert.AreEqual(1, instance.DisposeCount);
        await room.DisposeAsync().AsTask().WaitAsync(Expect.Limit);
        await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, room.AddAsync(1, default));

        Assert.AreEqual(2, await other.AddAsync(1, default).WaitAsync(Expect.Limit));
        await pair.Client.PingAsync(default).WaitAsync(Expect.Limit);
        await pair.ClientConnection.CloseAsync().AsTask().WaitAsync(Expect.Limit);
        pair.Service.AssertDisposedOnce(2);
        handles.AssertDisposedOnce();
        Assert.IsEmpty(pair.Failures);
    }

    [TestMethod]
    public async Task Messages()
    {
        var (one, two) = JsonRpcMemoryTransport.CreatePair(1, static item => item);
        var service = new RoomService();
        await using var connection = new JsonRpcConnection(one, new JsonRpcOptions { CreateObjectPair = static () => JsonRpcMemoryTransport.CreateObjectPair(1, static item => item) });
        connection.Serve<IRooms>(service);
        connection.Start();

        var answer = await AskAsync(two, """{"jsonrpc":"2.0","id":1,"method":"test.rooms/open","params":["a"]}""");
        Assert.AreEqual("""{"jsonrpc":"2.0","id":1,"result":{"$object":0}}""", Encoding.UTF8.GetString(answer.Json.Span));
        var room = JsonRpcMemoryTransport.OpenObject(answer.Attachments.Single());
        answer = await AskAsync(room, """{"jsonrpc":"2.0","id":1,"method":"test.rooms/room.add","params":{"value":3}}""");
        Assert.AreEqual("""{"jsonrpc":"2.0","id":1,"result":3}""", Encoding.UTF8.GetString(answer.Json.Span));

        // The methods of the contract are not there, and those of the object only here.
        const string notFound = """{"jsonrpc":"2.0","id":2,"error":{"code":-32601,"message":"Method not found"}}""";
        Assert.AreEqual(notFound, Encoding.UTF8.GetString((await AskAsync(room, """{"jsonrpc":"2.0","id":2,"method":"test.rooms/ping"}""")).Json.Span));
        Assert.AreEqual(notFound, Encoding.UTF8.GetString((await AskAsync(two, """{"jsonrpc":"2.0","id":2,"method":"test.rooms/room.add","params":[1]}""")).Json.Span));

        answer = await AskAsync(two, """{"jsonrpc":"2.0","id":3,"method":"test.rooms/find","params":["none"]}""");
        Assert.AreEqual("""{"jsonrpc":"2.0","id":3,"result":null}""", Encoding.UTF8.GetString(answer.Json.Span));
        await two.DisposeAsync();
        service.AssertDisposedOnce(1);

        // The end of the first connection is also the one of the object.
        Assert.IsNull(await room.ReceiveAsync(int.MaxValue, default).AsTask().WaitAsync(Expect.Limit));

        static async Task<JsonRpcMessage> AskAsync(IJsonRpcTransport transport, string json)
        {
            await transport.SendAsync(new JsonRpcMessage(Encoding.UTF8.GetBytes(json)), default);
            return (await transport.ReceiveAsync(int.MaxValue, default).AsTask().WaitAsync(Expect.Limit))!.Value;
        }
    }

    [TestMethod]
    [DataRow("client")]
    [DataRow("other end")]
    [DataRow("own end")]
    [DataRow("method")]
    [DataRow("connection of the client")]
    [DataRow("connection of the service")]
    [DataRow("transport")]
    public async Task ObjectIsDisposedOnceAfterItsMethods(string end)
    {
        var pair = new RoomPair();
        var room = await pair.Client.OpenAsync("a", default).WaitAsync(Expect.Limit);
        Assert.IsTrue(pair.Service.Rooms.TryPeek(out var instance));
        var runningAtTheEnd = -1;
        pair.Service.Disposing = async disposed =>
        {
            runningAtTheEnd = disposed.RunningCount;
            await Task.Yield();
        };

        // A method that stops slowly, and a stream that waits.
        var canStop = new TaskCompletionSource();
        instance.Add = async (value, token) =>
        {
            if (value == 1) _ = JsonRpcConnection.Current!.CloseAsync(new JsonRpcException(7, "over"));
            await Task.Delay(Timeout.Infinite, token).ContinueWith(static _ => { });
            await canStop.Task;
            return value;
        };
        var call = room.AddAsync(0, default);
        await using var values = room.CountAsync(1, default).GetAsyncEnumerator();
        Assert.IsTrue(await values.MoveNextAsync().AsTask().WaitAsync(Expect.Limit));
        var next = values.MoveNextAsync().AsTask();
        SpinWait.SpinUntil(() => Volatile.Read(ref instance.RunningCount) == 2, Expect.Limit);

        var code = JsonRpcErrorCodes.Unavailable;
        Task closing = Task.CompletedTask;
        switch (end)
        {
            case "client": closing = room.DisposeAsync().AsTask(); break;
            case "other end": closing = pair.Opened.Single().DisposeAsync().AsTask(); break;
            case "own end": closing = pair.Created.Single().DisposeAsync().AsTask(); break;
            case "method": _ = room.AddAsync(1, default); code = 7; break;
            case "connection of the client": closing = pair.ClientConnection.CloseAsync().AsTask(); break;
            case "connection of the service": closing = pair.ServiceConnection.CloseAsync(new JsonRpcException(8, "end")).AsTask(); code = 8; break;
            case "transport": closing = pair.ServiceConnection.DisposeAsync().AsTask(); break;
        }

        await Expect.ErrorAsync(code, call);
        await Expect.ErrorAsync(code, next);
        await Expect.ErrorAsync(code, room.AddAsync(5, default));
        await Task.Delay(20);
        Assert.AreEqual(0, instance.DisposeCount);
        canStop.SetResult();
        pair.Service.AssertDisposedOnce(1);
        Assert.AreEqual(0, runningAtTheEnd);
        await closing.WaitAsync(Expect.Limit);

        if (end is "client" or "other end" or "own end" or "method")
        {
            // The others go on.
            await pair.Client.PingAsync(default).WaitAsync(Expect.Limit);
            await (await pair.Client.OpenAsync("b", default).WaitAsync(Expect.Limit)).DisposeAsync();
            pair.Service.AssertDisposedOnce(2);
        }
        await pair.ClientConnection.CloseAsync().AsTask().WaitAsync(Expect.Limit);
        Assert.IsEmpty(pair.Failures);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CompletionWaitsForAnObjectBeingOpened(bool failsToOpen)
    {
        var disposing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completedDuringOpen = false;
        RoomPair? pair = null;
        pair = new RoomPair(open: attachment =>
        {
            _ = pair!.ClientConnection.CloseAsync();
            completedDuringOpen = pair.ClientConnection.Completion.IsCompleted;
            if (failsToOpen) throw new IOException("open");
            var transport = JsonRpcMemoryTransport.OpenObject(attachment);
            return new SlowDisposeTransport(transport, disposing, release.Task);
        });
        var result = new TaskCompletionSource<IRoom>(TaskCreationOptions.RunContinuationsAsynchronously);
        pair.Service.Open = (_, _) => result.Task;

        try
        {
            var call = pair.Client.OpenAsync("a", default);
            result.SetResult(pair.Service.Create("a"));
            if (failsToOpen)
            {
                await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, call);
            }
            else
            {
                _ = await call.WaitAsync(Expect.Limit);
                await disposing.Task.WaitAsync(Expect.Limit);
                Assert.IsFalse(pair.ClientConnection.Completion.IsCompleted, "The object's transport is still being disposed.");
            }
            Assert.IsFalse(completedDuringOpen, "The answer is still being opened.");
        }
        finally
        {
            release.TrySetResult();
            await pair.ClientConnection.CloseAsync().AsTask().WaitAsync(Expect.Limit);
            await pair.ClientConnection.Completion.WaitAsync(Expect.Limit);
            await pair.ServiceConnection.Completion.WaitAsync(Expect.Limit);
        }

        pair.Service.AssertDisposedOnce(1);
        Assert.IsEmpty(pair.Failures);
    }

    [TestMethod]
    public async Task ResultOfAnEndedCallIsDisposed()
    {
        var gate = new TaskCompletionSource<IRoom>();
        var pair = new RoomPair();
        pair.Service.Open = (_, _) => gate.Task;
        using var source = new CancellationTokenSource();
        var call = pair.Client.OpenAsync("a", source.Token);
        pair.Service.WaitForOpen(1);
        source.Cancel();
        await Expect.CancelledAsync(call);
        gate.SetResult(pair.Service.Create("cancelled"));
        pair.Service.AssertDisposedOnce(1);

        gate = new TaskCompletionSource<IRoom>();
        call = pair.Client.OpenAsync("b", default);
        pair.Service.WaitForOpen(2);
        await pair.ClientConnection.CloseAsync().AsTask().WaitAsync(Expect.Limit);
        await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, call);
        var disposal = new TaskCompletionSource();
        pair.Service.Disposing = _ => new ValueTask(disposal.Task);
        gate.SetResult(pair.Service.Create("closed"));
        pair.Service.AssertDisposedOnce(2);

        // The connection waits for the disposal.
        await Task.Delay(20);
        Assert.IsFalse(pair.ServiceConnection.Completion.IsCompleted);
        disposal.SetResult();
        await pair.ServiceConnection.Completion.WaitAsync(Expect.Limit);
        Assert.IsEmpty(pair.Created);
    }

    [TestMethod]
    public async Task AnswerThatArrivesAfterTheCancellationEndsTheObject()
    {
        var release = new TaskCompletionSource();
        var isSending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pair = new RoomPair(wrapService: inner => new SendTransport(inner, async (message, send) =>
        {
            if (message.Attachments.Count > 0)
            {
                isSending.SetResult();
                await release.Task;
            }
            await send();
        }));
        using var source = new CancellationTokenSource();
        var call = pair.Client.OpenAsync("a", source.Token);
        await isSending.Task.WaitAsync(Expect.Limit);
        source.Cancel();
        await Expect.CancelledAsync(call);
        Assert.IsTrue(pair.Service.Rooms.TryPeek(out var instance));
        Assert.AreEqual(0, instance.DisposeCount);
        release.SetResult();
        pair.Service.AssertDisposedOnce(1);
        Assert.IsEmpty(pair.Opened);
        await pair.Client.PingAsync(default).WaitAsync(Expect.Limit);
        await pair.ClientConnection.CloseAsync().AsTask().WaitAsync(Expect.Limit);
        Assert.IsEmpty(pair.Failures);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task AnswerThatCannotBeSentDisposesTheObject(bool isRefusing)
    {
        FailingTransport? transport = null;
        var pair = new RoomPair(wrapService: inner => new SendTransport(transport = new FailingTransport(inner), static (_, send) => send()) { MaxAttachments = 1 });
        pair.Service.Open = (name, _) =>
        {
            transport!.Fail(isRefusing);
            return Task.FromResult<IRoom>(pair.Service.Create(name));
        };
        var call = pair.Client.OpenAsync("a", default);
        if (isRefusing) await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, call);
        else await call.ContinueWith(static _ => { }).WaitAsync(Expect.Limit);
        pair.Service.AssertDisposedOnce(1);
        await Assert.ThrowsAsync<JsonRpcException>(() => pair.ServiceConnection.Completion.WaitAsync(Expect.Limit));
        await pair.ClientConnection.CloseAsync().AsTask().WaitAsync(Expect.Limit);
    }

    [TestMethod]
    public async Task ObjectWithoutAWayToTheOtherSideIsDisposed()
    {
        // The method that opens it throws.
        var pair = new RoomPair(open: static _ => throw new IOException("open"));
        var exception = await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, pair.Client.OpenAsync("a", default));
        Assert.IsInstanceOfType<IOException>(exception.InnerException);
        pair.Service.AssertDisposedOnce(1);
        await pair.Client.PingAsync(default).WaitAsync(Expect.Limit);
        Assert.IsEmpty(pair.Failures);

        // The one that creates the pair throws, or gives only one end.
        var ownEnd = JsonRpcMemoryTransport.CreatePair();
        var results = new Queue<Func<(IJsonRpcTransport, IDisposable)>>([static () => throw new IOException("pair"), () => (ownEnd.One, null!), static () => (null!, new Handles().Create("a"))]);
        var service = new RoomService();
        var failures = new ConcurrentQueue<JsonRpcFailure>();
        var (one, two) = JsonRpcMemoryTransport.CreatePair(1, static item => item);
        await using var serviceConnection = new JsonRpcConnection(one, new JsonRpcOptions { CreateObjectPair = () => results.Dequeue()(), OnFailure = failures.Enqueue, MaxObjects = 1 });
        serviceConnection.Serve<IRooms>(service);
        serviceConnection.Start();
        await using var connection = new JsonRpcConnection(two, new JsonRpcOptions { OpenObject = JsonRpcMemoryTransport.OpenObject });
        connection.Start();
        for (var i = 1; i <= 3; i++)
        {
            await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, connection.GetClient<IRooms>().OpenAsync("a", default));
            service.AssertDisposedOnce(i);
            Assert.HasCount(i, failures);
        }
        Assert.IsNull(await ownEnd.Two.ReceiveAsync(100, default).AsTask().WaitAsync(Expect.Limit));
    }

    [TestMethod]
    public async Task SideThatCannotHaveObjects()
    {
        // The service is not asked.
        foreach (var pair in new[] { new RoomPair(canCreate: false), new RoomPair(maxAttachments: 0) })
        {
            await Expect.ErrorAsync(JsonRpcErrorCodes.MethodNotFound, pair.Client.OpenAsync("a", default));
            await pair.Client.PingAsync(default).WaitAsync(Expect.Limit);
            Assert.IsEmpty(pair.Service.Rooms);
        }

        // Nothing is sent.
        var client = new RoomPair(canOpen: false);
        Assert.IsFalse((await Expect.ErrorAsync(JsonRpcErrorCodes.WrongState, client.Client.OpenAsync("a", default))).MayHaveRun);
        Assert.IsEmpty(client.Service.Rooms);
        await client.Client.PingAsync(default).WaitAsync(Expect.Limit);
    }

    [TestMethod]
    public async Task LimitOfObjects()
    {
        var pair = new RoomPair(options: new JsonRpcOptions { MaxObjects = 3 });
        var disposal = new TaskCompletionSource();
        var first = await pair.Client.OpenAsync("a", default).WaitAsync(Expect.Limit);
        var second = await pair.Client.OpenAsync("b", default).WaitAsync(Expect.Limit);

        // Those of an object count for the first connection.
        var inner = await first.OpenInnerAsync("c", default).WaitAsync(Expect.Limit);
        await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, pair.Client.OpenAsync("d", default));
        await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, second.OpenInnerAsync("d", default));
        await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, inner.OpenInnerAsync("d", default));
        Assert.HasCount(3, pair.Service.Rooms);

        // An object counts until it is disposed.
        pair.Service.Disposing = _ => new ValueTask(disposal.Task);
        await second.DisposeAsync().AsTask().WaitAsync(Expect.Limit);
        await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, pair.Client.OpenAsync("d", default));
        disposal.SetResult();
        await OpenSoonAsync("d");

        // It frees the place of its own ones too.
        await first.DisposeAsync().AsTask().WaitAsync(Expect.Limit);
        await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, inner.AddAsync(1, default));
        await OpenSoonAsync("e");
        await OpenSoonAsync("f");
        await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, pair.Client.OpenAsync("g", default));
        await pair.ClientConnection.CloseAsync().AsTask().WaitAsync(Expect.Limit);
        pair.Service.AssertDisposedOnce(6);

        async Task OpenSoonAsync(string name)
        {
            for (var start = Environment.TickCount64;;)
            {
                try
                {
                    await pair.Client.OpenAsync(name, default).WaitAsync(Expect.Limit);
                    return;
                }
                catch (JsonRpcException exception) when (exception.Code == JsonRpcErrorCodes.Exhausted && Environment.TickCount64 - start < Expect.Limit.TotalMilliseconds)
                {
                    await Task.Delay(1);
                }
            }
        }
    }

    [TestMethod]
    public async Task CallWithoutAnObjectFreesItsPlace()
    {
        var pair = new RoomPair(options: new JsonRpcOptions { MaxObjects = 1 });
        pair.Service.Open = static (_, _) => throw new JsonRpcException(5, "no");
        for (var i = 0; i < 3; i++)
        {
            await Expect.ErrorAsync(5, pair.Client.OpenAsync("a", default));
            Assert.IsNull(await pair.Client.FindAsync("none", default).AsTask().WaitAsync(Expect.Limit));
        }
        pair.Service.Open = static (_, _) => Task.FromResult<IRoom>(null!);
        await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, pair.Client.OpenAsync("a", default));
        Assert.HasCount(1, pair.Failures);
        await using var room = await pair.Client.FindAsync("b", default).AsTask().WaitAsync(Expect.Limit);
        Assert.AreEqual(1, await room!.AddAsync(1, default).WaitAsync(Expect.Limit));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ObjectsOfAGroupThatNobodyWaitsForAreDisposed(bool isCancelled)
    {
        var time = new ManualTime();
        var late = new TaskCompletionSource<IRoom>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pair = new RoomPair(maxAttachments: 2, options: new JsonRpcOptions { TimeProvider = time, Deadline = TimeSpan.FromSeconds(1), MaxObjects = 2 });
        pair.Service.Open = (name, _) => name == "late" ? late.Task : Task.FromResult<IRoom>(pair.Service.Create(name));
        using var readySource = new CancellationTokenSource();
        using var lateSource = new CancellationTokenSource();
        Task<IRoom>[] calls;
        using (JsonRpcGroup.Begin()) calls = [pair.Client.OpenAsync("ready", readySource.Token), pair.Client.OpenAsync("late", lateSource.Token)];
        pair.Service.WaitForOpen(2);

        // The first object exists, but its answer waits for the one of the other call.
        Assert.IsFalse(calls[0].IsCompleted);
        if (isCancelled)
        {
            // In this order: the end of the late call sends the answers of the group.
            readySource.Cancel();
            lateSource.Cancel();
        }
        else
        {
            time.Advance(TimeSpan.FromSeconds(1.1));
        }

        foreach (var call in calls)
        {
            if (isCancelled) await Expect.CancelledAsync(call);
            else Assert.IsTrue((await Expect.ErrorAsync(JsonRpcErrorCodes.DeadlineExceeded, call)).MayHaveRun);
        }
        pair.Service.AssertDisposedOnce(1);
        late.SetResult(pair.Service.Create("late"));
        pair.Service.AssertDisposedOnce(2);
        Assert.IsEmpty(pair.Opened);

        // Their places are free again, shortly after they are disposed.
        var rooms = new List<IRoom>();
        var end = Environment.TickCount64 + (long)Expect.Limit.TotalMilliseconds;
        while (rooms.Count < 2)
        {
            try
            {
                rooms.Add(await pair.Client.OpenAsync("next", default).WaitAsync(Expect.Limit));
            }
            catch (JsonRpcException exception) when (exception.Code == JsonRpcErrorCodes.Exhausted && Environment.TickCount64 < end)
            {
                await Task.Yield();
            }
        }
        await pair.ClientConnection.CloseAsync().AsTask().WaitAsync(Expect.Limit);
        await pair.ServiceConnection.Completion.WaitAsync(Expect.Limit);
        pair.Service.AssertDisposedOnce(4);
        Assert.IsEmpty(pair.Failures);
    }

    [TestMethod]
    public async Task GroupOfObjects()
    {
        // Each message has place for one attachment.
        var pair = new RoomPair();
        Task<IRoom>[] rooms;
        using (JsonRpcGroup.Begin()) rooms = [pair.Client.OpenAsync("a", default), pair.Client.OpenAsync("b", default), pair.Client.OpenAsync("c", default)];
        var opened = await Task.WhenAll(rooms).WaitAsync(Expect.Limit);
        Task<int>[] sums;
        using (JsonRpcGroup.Begin()) sums = [opened[0].AddAsync(1, default), opened[1].AddAsync(2, default), opened[0].AddAsync(3, default)];
        CollectionAssert.AreEqual(new[] { 1, 2, 4 }, await Task.WhenAll(sums).WaitAsync(Expect.Limit));
        await pair.ClientConnection.CloseAsync().AsTask().WaitAsync(Expect.Limit);
        pair.Service.AssertDisposedOnce(3);
    }

    [TestMethod]
    public async Task ServiceWithAContextUsesItsObjectsOnlyThere()
    {
        using var context = new QueueContext();
        var threads = new ConcurrentQueue<(string What, int Thread, bool HasConnection)>();
        void Note(string what) => threads.Enqueue((what, Environment.CurrentManagedThreadId, JsonRpcConnection.Current is not null));

        var pair = new RoomPair(options: new JsonRpcOptions { Context = context });
        pair.Service.Disposing = async room =>
        {
            Note("dispose " + room.Name);
            await Task.Yield();
            Note("disposed " + room.Name);
        };
        var gate = new TaskCompletionSource<IRoom>(TaskCreationOptions.RunContinuationsAsynchronously);
        pair.Service.Open = async (name, _) => name == "late" ? await gate.Task : pair.Service.Create(name);
        var room = await pair.Client.OpenAsync("a", default).WaitAsync(Expect.Limit);
        Assert.IsTrue(pair.Service.Rooms.TryPeek(out var instance));
        instance.Add = (value, _) =>
        {
            Note("add");
            return Task.FromResult(value);
        };
        await room.AddAsync(1, default).WaitAsync(Expect.Limit);
        await room.DisposeAsync().AsTask().WaitAsync(Expect.Limit);

        using var source = new CancellationTokenSource();
        var late = pair.Client.OpenAsync("late", source.Token);
        pair.Service.WaitForOpen(2);
        source.Cancel();
        await Expect.CancelledAsync(late);
        gate.SetResult(pair.Service.Create("late"));
        _ = await pair.Client.OpenAsync("b", default).WaitAsync(Expect.Limit);
        await pair.ClientConnection.CloseAsync().AsTask().WaitAsync(Expect.Limit);
        await pair.ServiceConnection.Completion.WaitAsync(Expect.Limit);
        pair.Service.AssertDisposedOnce(3);
        CollectionAssert.AreEquivalent(new[] { "add", "dispose a", "disposed a", "dispose late", "disposed late", "dispose b", "disposed b" }, threads.Select(static item => item.What).ToArray());
        foreach (var (what, thread, hasConnection) in threads)
        {
            Assert.AreEqual(context.ThreadId, thread, what);
            Assert.IsTrue(hasConnection, what);
        }
    }

    [TestMethod]
    public async Task FailuresOfAnObjectAreReported()
    {
        IJsonRpcTransport? raw = null;
        var pair = new RoomPair(open: attachment => raw = JsonRpcMemoryTransport.OpenObject(attachment), options: new JsonRpcOptions { State = "state" });
        pair.Service.Disposing = static room => throw new IOException(room.Name);
        await (await pair.Client.OpenAsync("a", default).WaitAsync(Expect.Limit)).DisposeAsync().AsTask().WaitAsync(Expect.Limit);
        pair.Service.AssertDisposedOnce(1);
        SpinWait.SpinUntil(() => pair.Failures.Count == 1, Expect.Limit);
        Assert.IsTrue(pair.Failures.TryDequeue(out var failure));
        Assert.IsInstanceOfType<IOException>(failure.Exception);

        // Nobody else would learn that a caller sends messages that are not allowed.
        pair.Service.Disposing = null;
        _ = await pair.Client.OpenAsync("b", default).WaitAsync(Expect.Limit);
        await raw!.SendAsync(new JsonRpcMessage("{"u8.ToArray()), default).AsTask().ContinueWith(static _ => { });
        pair.Service.AssertDisposedOnce(2);
        SpinWait.SpinUntil(() => pair.Failures.Count == 1, Expect.Limit);
        Assert.IsTrue(pair.Failures.TryDequeue(out failure));
        Assert.AreEqual(JsonRpcErrorCodes.ParseError, ((JsonRpcException)failure.Exception).Code);
        await pair.Client.PingAsync(default).WaitAsync(Expect.Limit);
    }

    [TestMethod]
    public async Task RaceOfAllEnds()
    {
        var end = Environment.TickCount64 + 1_000;
        await Task.WhenAll(Enumerable.Range(0, 4).Select(worker => Task.Run(async () =>
        {
            var random = new Random(worker);
            while (Environment.TickCount64 < end)
            {
                var pair = new RoomPair(options: new JsonRpcOptions { MaxObjects = 4 });
                using var source = new CancellationTokenSource();
                var opening = Enumerable.Range(0, 5).Select(i => Task.Run(async () =>
                {
                    try
                    {
                        var room = await pair.Client.OpenAsync("a", source.Token);
                        var inner = i % 2 == 0 ? await room.OpenInnerAsync("b", source.Token) : null;
                        await room.AddAsync(1, source.Token);
                        if (i > 2) await room.DisposeAsync();
                        if (inner is not null) await inner.AddAsync(1, source.Token);
                    }
                    catch (Exception exception) when (exception is JsonRpcException or OperationCanceledException)
                    {
                        if (exception is JsonRpcException { Code: not (JsonRpcErrorCodes.Unavailable or JsonRpcErrorCodes.Exhausted or 9) }) throw;
                    }
                })).ToArray();
                Thread.SpinWait(random.Next(20_000));
                switch (random.Next(4))
                {
                    case 0: source.Cancel(); break;
                    case 1: _ = pair.ClientConnection.CloseAsync(); break;
                    case 2: _ = pair.ServiceConnection.CloseAsync(new JsonRpcException(9, "end")); break;
                    case 3: _ = pair.ServiceConnection.DisposeAsync(); break;
                }
                await Task.WhenAll(opening).WaitAsync(Expect.Limit);
                await pair.ClientConnection.CloseAsync().AsTask().WaitAsync(Expect.Limit);
                foreach (var connection in new[] { pair.ClientConnection, pair.ServiceConnection })
                {
                    await connection.Completion.ContinueWith(static _ => { }).WaitAsync(Expect.Limit);
                }

                // Completion waits for the disposals.
                foreach (var room in pair.Service.Rooms) Assert.AreEqual(1, room.DisposeCount);
                Assert.IsEmpty(pair.Failures);
            }
        })));
    }

    private sealed class SlowDisposeTransport(IJsonRpcTransport inner, TaskCompletionSource disposing, Task release) : IJsonRpcTransport
    {
        public int MaxAttachments => inner.MaxAttachments;

        public ValueTask SendAsync(JsonRpcMessage message, CancellationToken cancellationToken) => inner.SendAsync(message, cancellationToken);

        public ValueTask<JsonRpcMessage?> ReceiveAsync(int maxBytes, CancellationToken cancellationToken) => inner.ReceiveAsync(maxBytes, cancellationToken);

        public async ValueTask DisposeAsync()
        {
            disposing.TrySetResult();
            await release;
            await inner.DisposeAsync();
        }
    }

    /// <summary>The library disposes the attachment, until there is a transport that owns it. After that, it disposes the transport.</summary>
    [TestMethod]
    [DataRow("no attachment", 0)]
    [DataRow("no position", 0)]
    [DataRow("other position", 0)]
    [DataRow("no transport", 0)]
    [DataRow("transport", 1)]
    [DataRow("client", 1)]
    public async Task AnswerThatCannotBeOpenedLeavesNothingBehind(string fault, int expectedTransports)
    {
        var (one, two) = JsonRpcMemoryTransport.CreatePair(1, static item => item);
        int attachmentDisposals = 0, transportDisposals = 0;
        await using var connection = new JsonRpcConnection(one, new JsonRpcOptions
        {
            OpenObject = attachment => fault == "no transport" ? null! : new OwningTransport(attachment, isFailing: fault == "transport", () => Interlocked.Increment(ref transportDisposals)),
        });
        connection.Start();

        var call = fault == "client" ? new RoomsWithoutClient.Client(connection).OpenAsync(default) : connection.GetClient<IRooms>().OpenAsync("a", default);
        await two.ReceiveAsync(int.MaxValue, default).AsTask().WaitAsync(Expect.Limit);
        var result = fault switch { "no position" => "{}", "other position" => """{"$object":1}""", _ => """{"$object":0}""" };
        IDisposable[] attachments = fault == "no attachment" ? [] : [new Attachment(() => Interlocked.Increment(ref attachmentDisposals))];
        await two.SendAsync(new JsonRpcMessage(Encoding.UTF8.GetBytes($$"""{"jsonrpc":"2.0","id":1,"result":{{result}}}"""), attachments), default);
        await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, call);

        // Completion would wait for an object that is still open.
        var closing = connection.CloseAsync();
        await two.DisposeAsync();
        await closing.AsTask().WaitAsync(Expect.Limit);
        await connection.Completion.WaitAsync(Expect.Limit);
        Assert.AreEqual(expectedTransports, Volatile.Read(ref transportDisposals));
        Assert.AreEqual(attachments.Length, Volatile.Read(ref attachmentDisposals));
    }

    /// <summary>The caller got the error, and the service must hear of it too, whatever ends the first connection meanwhile.</summary>
    [TestMethod]
    public async Task InvalidMessageOnAnObjectIsReportedWhenTheCallerThenClosesWithAReason()
    {
        IJsonRpcTransport? transport = null;
        var pair = new RoomPair(open: attachment => transport = JsonRpcMemoryTransport.OpenObject(attachment));
        var room = await pair.Client.OpenAsync("a", default).WaitAsync(Expect.Limit);
        var transportOfRoom = transport!;
        Assert.IsTrue(pair.Service.Rooms.TryPeek(out var instance));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        instance.Add = async (value, _) =>
        {
            started.TrySetResult();
            await release.Task;
            return value;
        };
        var call = room.AddAsync(1, default);
        await started.Task.WaitAsync(Expect.Limit);

        // The object has ended with the error, but its method still runs, so nothing is reported yet.
        // The send can fail, because the service closes the transport while it reads this.
        await transportOfRoom.SendAsync(new JsonRpcMessage("{"u8.ToArray()), default).AsTask().ContinueWith(static _ => { }, TaskScheduler.Default);
        await Expect.ErrorAsync(JsonRpcErrorCodes.ParseError, call);
        Assert.IsEmpty(pair.Failures);

        // The connection ends its objects in the order in which they were opened, so the first one has the reason when the second one is disposed.
        await pair.Client.OpenAsync("b", default).WaitAsync(Expect.Limit);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        pair.Service.Disposing = disposed =>
        {
            if (disposed.Name == "b") ended.TrySetResult();
            return default;
        };
        await pair.ClientConnection.CloseAsync(new JsonRpcException(7, "bye")).AsTask().WaitAsync(Expect.Limit);
        await ended.Task.WaitAsync(Expect.Limit);

        release.SetResult();
        await Expect.ErrorAsync(7, pair.ServiceConnection.Completion);
        pair.Service.AssertDisposedOnce(2);
        Assert.IsTrue(pair.Failures.Single().Exception is JsonRpcException { Code: JsonRpcErrorCodes.ParseError });
    }

    private sealed class Attachment(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }

    private sealed class OwningTransport(IDisposable attachment, bool isFailing, Action onDispose) : IJsonRpcTransport
    {
        private readonly TaskCompletionSource<JsonRpcMessage?> _end = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int MaxAttachments => isFailing ? throw new InvalidOperationException("No limit.") : 0;

        public ValueTask SendAsync(JsonRpcMessage message, CancellationToken cancellationToken) => default;

        public ValueTask<JsonRpcMessage?> ReceiveAsync(int maxBytes, CancellationToken cancellationToken) => new(_end.Task);

        public ValueTask DisposeAsync()
        {
            onDispose();
            attachment.Dispose();
            _end.TrySetResult(null);
            return default;
        }
    }

    /// <summary>A contract whose objects have no client, which a generated one always has.</summary>
    private sealed class RoomsWithoutClient() : JsonRpcContractInfo<IRoom>("test.rooms/room", 1, 0, "")
    {
        private static readonly JsonRpcMethodInfo s_open = new("test.rooms/open", JsonRpcMethodFlags.Object) { MaxAttachments = 1 };
        private static readonly RoomsWithoutClient s_info = new();

        public override IReadOnlyList<JsonRpcMethodInfo> Methods => [];

        public override string Description => "{}";

        public override IRoom CreateClient(IJsonRpcConnectionProvider provider) => throw new InvalidOperationException("No client.");

        public override void Invoke(IRoom service, int method, ref Utf8JsonReader json, JsonRpcCall call) => throw new NotSupportedException();

        internal sealed class Client(IJsonRpcConnectionProvider provider) : JsonRpcClient(provider)
        {
            internal Task<IRoom> OpenAsync(CancellationToken cancellationToken) => Begin(s_open, cancellationToken).SendObjectAsync(s_info);
        }
    }
}
