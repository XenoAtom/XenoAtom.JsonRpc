// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using XenoAtom.JsonRpc.Generated;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>Attachments: each one is disposed exactly once, whatever happens to its message.</summary>
[TestClass]
public sealed class AttachmentTests
{
    private readonly Handles _all = new();

    /// <summary>What the tests sent themselves, without a connection.</summary>
    private readonly List<Handle> _sent = [];

    [TestCleanup]
    public void EachIsDisposedOnce()
    {
        foreach (var handle in _sent) handle.Dispose();
        _all.AssertDisposedOnce();
    }

    [TestMethod]
    public async Task ParametersAndResults()
    {
        var (service, _, client) = Connect();
        using var first = _all.Create("a");
        using var second = _all.Create("b");
        Assert.AreEqual("ab", await client.ReadAsync(first, second, default));
        Assert.AreEqual("aa", await client.ReadAsync(first, first, default));

        var files = await client.OpenAsync(first, default);
        CollectionAssert.AreEqual(new[] { "a/a", "a/b" }, files.Select(file => file.Name).ToArray());
        foreach (var file in files)
        {
            Assert.AreEqual(0, file.DisposeCount);
            file.Dispose();
        }

        await client.LogAsync(second, default);
        Assert.HasCount(4, service.Calls);

        // They still belong to the caller.
        Assert.AreEqual(0, first.DisposeCount + second.DisposeCount);
    }

    [TestMethod]
    public async Task QueuedGroupCountsAttachmentMetadata()
    {
        const int limit = 1024;
        const string part = """{"jsonrpc":"2.0","method":"test.files/log","params":{"file":{"$fd":0}},"attachments":1}""";
        const string following = """{"jsonrpc":"2.0","method":"test.hand/log","params":{"message":"","category":null}}""";
        var (one, two) = CreatePair(64);
        var service = new FileService(_all);
        await using var server = new JsonRpcConnection(one);
        server.Serve<IFiles>(service);
        server.Serve<HandWritten.IHandWritten>(new HandWrittenService());
        server.Start();
        await using var connection = new JsonRpcConnection(two, new JsonRpcOptions { MaxQueuedBytes = limit });
        var client = connection.GetClient<IFiles>();
        using var file = _all.Create("a");
        Task[] calls;
        using (JsonRpcGroup.Begin()) calls = [client.LogAsync(file, default).AsTask(), client.LogAsync(file, default).AsTask()];

        var tooLarge = connection.GetClient<HandWritten.IHandWritten>().LogAsync(new string('x', limit - (2 * part.Length + 3) - following.Length + 1), null, default).AsTask();
        Assert.IsTrue(tooLarge.IsFaulted);
        await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, tooLarge);
        Assert.IsTrue(calls.All(static call => !call.IsCompleted));
        connection.Start();
        await Task.WhenAll(calls).WaitAsync(Expect.Limit);
        Assert.HasCount(2, service.Calls);
    }

    [TestMethod]
    public async Task Messages()
    {
        var sent = new List<string>();
        var (one, two) = CreatePair();
        var connection = new JsonRpcConnection(new SendTransport(one, (message, send) =>
        {
            sent.Add($"{Encoding.UTF8.GetString(message.Json.Span)} {string.Join(',', message.Attachments.Cast<Handle>().Select(handle => handle.Name))}");
            return send();
        }));
        connection.Serve<IFiles>(new FileService(_all));
        connection.Start();
        _ = TakeAllAsync(two);
        using var file = _all.Create("a");
        using var other = _all.Create("b");
        var call = connection.GetClient<IFiles>().ReadAsync(file, other, default);
        await two.SendAsync(Message("""{"jsonrpc":"2.0","id":5,"method":"test.files/open","params":{"folder":{"$fd":0}}}""", "c"), default);
        CollectionAssert.AreEqual(new[]
        {
            """{"jsonrpc":"2.0","id":1,"method":"test.files/read","params":{"first":{"$fd":0},"second":{"$fd":1}}} a,b""",
            """{"jsonrpc":"2.0","id":5,"result":[{"$fd":0},{"$fd":1}]} c/a,c/b""",
        }, sent);
        await connection.CloseAsync();
        await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, call);
        await two.DisposeAsync();
    }

    [TestMethod]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":"test.files/read","params":{"first":{"$fd":0},"second":7}}""", "InvalidParams")]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":"test.files/read","params":{"first":{"$fd":0},"second":{"$fd":0}}}""", "InvalidParams")]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":"test.files/read","params":{"first":{"$fd":0},"second":{"$fd":2}}}""", "InvalidParams")]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":"test.files/read","params":{"first":{"$fd":-1},"second":{"$fd":0}}}""", "InvalidParams")]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":"test.files/read","params":{"first":{"$fd":0}}}""", "InvalidParams")]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":"test.files/read","params":{"first":{"$fd":0},"second":{"$fd":1},"third":1}}""", "InvalidParams")]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":"test.files/read","params":[{"$fd":1},{"$fd":0}]}""", null)]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":"test.files/open","params":[{"$fd":1}]}""", "Denied")]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":"test.files/other","params":[{"$fd":1}]}""", "MethodNotFound")]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":"test.files/ping"}""", "Exhausted")]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":"rpc.discover"}""", "Exhausted")]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":"$/enumerator/next","params":{"token":1}}""", "Exhausted")]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":"test.files/read","params":[{"$fd":1},{"$fd":[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[0]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]}]}""", "InvalidRequest")]
    [DataRow("""{"jsonrpc":"1.0","id":1,"method":"test.files/read","params":[{"$fd":1},{"$fd":0}]}""", "InvalidRequest")]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":"test.files/read","params":[{"$fd":1},{"$fd":0}]""", "ParseError")]
    [DataRow("""{"jsonrpc":"2.0","method":"test.files/log","params":[{"$fd":1}]}""", null)]
    [DataRow("""{"jsonrpc":"2.0","method":"test.files/other","params":[{"$fd":1}]}""", null)]
    [DataRow("""{"jsonrpc":"2.0","method":"$/other"}""", null)]
    [DataRow("""{"jsonrpc":"2.0","method":"$/cancelRequest","params":{"id":1}}""", null)]
    [DataRow("""{"jsonrpc":"2.0","method":"$/closed"}""", null)]
    [DataRow("""{"jsonrpc":"2.0","id":1,"result":[{"$fd":1}]}""", null)]
    public async Task ReceivedAreDisposed(string json, string? error)
    {
        var (one, two) = CreatePair(3);
        var connection = new JsonRpcConnection(one, new JsonRpcOptions { Authorize = authorization => false });
        connection.Serve<IFiles>(new FileService(_all));
        connection.Start();
        var receive = two.ReceiveAsync(int.MaxValue, default).AsTask();
        using (var first = _all.Create("a"))
        using (var second = _all.Create("b"))
        {
            _ = two.SendAsync(new JsonRpcMessage(Encoding.UTF8.GetBytes(json), [first, second]), default).AsTask();
        }
        if (error is not null)
        {
            var code = (int)typeof(JsonRpcErrorCodes).GetField(error)!.GetValue(null)!;
            var answer = (await receive.WaitAsync(Expect.Limit))!.Value;
            StringAssert.Contains(Encoding.UTF8.GetString(answer.Json.Span), $"\"code\":{code}");
        }
        _ = connection.CloseAsync();
        await two.DisposeAsync();
    }

    [TestMethod]
    [DataRow("""{"jsonrpc":"2.0","id":ID,"result":[{"$fd":0},{"$fd":0}]}""")]
    [DataRow("""{"jsonrpc":"2.0","id":ID,"result":[{"$fd":0},{"$fd":1},7]}""")]
    [DataRow("""{"jsonrpc":"2.0","id":ID,"result":null}""")]
    [DataRow("""{"jsonrpc":"2.0","id":ID}""")]
    [DataRow("""{"jsonrpc":"2.0","id":ID,"error":{"code":5,"message":"a"}}""")]
    public async Task ReceivedOfAnUnreadableAnswerAreDisposed(string json)
    {
        var (one, two) = CreatePair();
        var connection = new JsonRpcConnection(one);
        connection.Start();
        using var folder = _all.Create("f");
        var client = connection.GetClient<IFiles>();
        var open = client.OpenAsync(folder, default);
        await using var values = client.WatchAsync(folder, default).GetAsyncEnumerator();
        var move = values.MoveNextAsync().AsTask();

        // An answer counts only when its call has left.
        for (var i = 0; i < 2; i++)
        {
            foreach (var attachment in (await two.ReceiveAsync(int.MaxValue, default))!.Value.Attachments) attachment.Dispose();
        }
        var third = TakeAllAsync(two, "\"id\":3");
        await two.SendAsync(Message(json.Replace("ID", "1"), "a", "b"), default);
        await two.SendAsync(Message(json.Replace("ID", "2").Replace("[", """{"token":1,"values":[[""").Replace("]", "]]}"), "a", "b"), default);
        var code = json.Contains("error") ? 5 : JsonRpcErrorCodes.InternalError;
        await Expect.ErrorAsync(code, open);
        await Expect.ErrorAsync(code, move);

        // The connection goes on, also after more attachments than the contract allows.
        var next = client.OpenAsync(folder, default);
        await third.WaitAsync(Expect.Limit);
        _ = TakeAllAsync(two);
        await two.SendAsync(Message("""{"jsonrpc":"2.0","id":3,"result":[]}""", "a", "b", "c", "d"), default);
        Assert.AreEqual("The answer of test.files/open has 4 attachments, but the client can take only 3.", (await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, next)).Message);
        await connection.CloseAsync();
    }

    [TestMethod]
    public async Task CallThatEndsBeforeItIsSent()
    {
        var (one, two) = CreatePair();
        var connection = new JsonRpcConnection(one);
        using var file = _all.Create("a");
        using var source = new CancellationTokenSource();
        var client = connection.GetClient<IFiles>();
        await Expect.CancelledAsync(client.OpenAsync(file, new CancellationToken(true)));
        var call = client.OpenAsync(file, source.Token);
        source.Cancel();
        await Expect.CancelledAsync(call);
        call = client.OpenAsync(file, default);
        await connection.CloseAsync();
        await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, call);
        await two.DisposeAsync();
        Assert.AreEqual(1, _all.Count);
    }

    [TestMethod]
    public async Task ResultOfACancelledCallIsDisposed()
    {
        var gate = new TaskCompletionSource<Handle[]>();
        var (service, pair, client) = Connect();
        service.Open = (_, _) => gate.Task;
        using var file = _all.Create("a");
        using var source = new CancellationTokenSource();
        var call = client.OpenAsync(file, source.Token);
        source.Cancel();
        await Expect.CancelledAsync(call);
        gate.SetResult([_all.Create("b"), _all.Create("c")]);

        // The same after the end of the connection.
        gate = new TaskCompletionSource<Handle[]>();
        call = client.OpenAsync(file, default);
        await pair.CloseAsync();
        gate.SetResult([_all.Create("d")]);
        await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, call);
    }

    [TestMethod]
    public async Task NotificationWithAttachmentResultSendsNoAnswerAndDisposesIt()
    {
        var (one, two) = CreatePair();
        var service = new FileService(_all);
        await using var server = new JsonRpcConnection(one);
        server.Serve<IFiles>(service);
        server.Start();

        // Calling a method that returns attachments without an id is a notification: no answer may leave, and the returned attachments must be disposed.
        await two.SendAsync(Message("""{"jsonrpc":"2.0","method":"test.files/open","params":{"folder":{"$fd":0}}}""", "a"), default);
        await two.SendAsync(new JsonRpcMessage("""{"jsonrpc":"2.0","id":5,"method":"test.files/ping"}"""u8.ToArray()), default);

        var received = (await two.ReceiveAsync(int.MaxValue, default).AsTask().WaitAsync(Expect.Limit))!.Value;
        try
        {
            Assert.AreEqual("""{"jsonrpc":"2.0","id":5,"result":null}""", Encoding.UTF8.GetString(received.Json.Span));
            Assert.IsEmpty(received.Attachments);
        }
        finally
        {
            foreach (var attachment in received.Attachments) attachment.Dispose();
        }
        await two.DisposeAsync();
    }

    [TestMethod]
    [DataRow("bad", JsonRpcErrorCodes.InternalError)]
    [DataRow("too many", JsonRpcErrorCodes.Exhausted)]
    [DataRow("too large", JsonRpcErrorCodes.Exhausted)]
    public async Task ResultThatCannotBeSentIsDisposed(string kind, int code)
    {
        var (one, two) = JsonRpcMemoryTransport.CreatePair(kind == "too large" ? 100 : 2, static handle => ((Handle)handle).Copy());
        var service = new FileService(_all);
        var connection = new JsonRpcConnection(one, new JsonRpcOptions { MaxMessageBytes = 1024 });
        connection.Serve<IFiles>(service);
        connection.Start();
        var clientConnection = new JsonRpcConnection(two);
        clientConnection.Start();
        var client = clientConnection.GetClient<IFiles>();
        Handle[] Create() => [.. Enumerable.Range(0, kind == "too large" ? 200 : 3).Select(i => _all.Create(i == 2 && kind == "bad" ? "bad" : "ok"))];
        service.Open = (_, _) => Task.FromResult(Create());
        service.Watch = _ => OneAsync(Create());
        using var file = _all.Create("a");
        await Expect.ErrorAsync(code, client.OpenAsync(file, default));
        await using (var values = client.WatchAsync(file, default).GetAsyncEnumerator())
        {
            await Expect.ErrorAsync(code, values.MoveNextAsync().AsTask());
        }
        await client.PingAsync(default);

        static async IAsyncEnumerable<Handle[]> OneAsync(Handle[] value)
        {
            yield return value;
            await Task.CompletedTask;
        }
    }

    [TestMethod]
    public void ContractTellsItsMostAttachments()
    {
        // The method ping has none.
        Assert.AreEqual(3, JsonRpcContract<IFiles>.Info.MaxAttachments);
        Assert.AreEqual(0, JsonRpcContract<IStreams>.Info.MaxAttachments);
    }

    [TestMethod]
    public async Task OlderClientRefusesAnswersAboveItsPublishedAttachmentLimit()
    {
        var (_, connection, _) = Connect();
        using var folder = _all.Create("folder");
        var error = await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, CallWithOlderLimit());
        Assert.Contains("only 1", error.Message);

        Task<Handle[]> CallWithOlderLimit()
        {
            var method = new JsonRpcMethodInfo("test.files/open", JsonRpcMethodFlags.None, "folder") { MaxAttachments = 1 };
            var request = new JsonRpcRequest(connection, method, default);
            request.Json.WritePropertyName("folder");
            JsonSerializer.Serialize(request.Json, folder, JsonRpcTypes.Attachment(new HandleConverter()));
            return request.SendAsync(JsonRpcTypes.Attachment(new HandlesConverter()));
        }
    }

    [TestMethod]
    public async Task CallWithTooManyAttachments()
    {
        foreach (var pair in new[] { JsonRpcMemoryTransport.CreatePair(), JsonRpcMemoryTransport.CreatePair(1, static handle => ((Handle)handle).Copy()) })
        {
            var connection = new JsonRpcConnection(pair.One);
            connection.Start();
            using var file = _all.Create("a");
            var exception = await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, connection.GetClient<IFiles>().ReadAsync(file, file, default));
            Assert.IsTrue(exception.IsFromClient);
            Assert.IsFalse(exception.MayHaveRun);
            await connection.CloseAsync();
        }
    }

    [TestMethod]
    public async Task CallThatGoesToAnotherConnectionHasThemAgain()
    {
        // Tracing writes the call once more.
        using var activity = new System.Diagnostics.Activity("test").Start();
        var (_, next, _) = Connect();
        foreach (var hasLeft in new[] { false, true })
        {
            var (one, two) = CreatePair();
            var connection = new JsonRpcConnection(new SendTransport(one, (_, send) =>
            {
                if (!hasLeft) throw new JsonRpcException(JsonRpcErrorCodes.Unavailable, "EPIPE");
                return send();
            }));
            connection.Start();
            _ = TakeAllAsync(two);
            var client = JsonRpcContract<IFiles>.Info.CreateClient(new Provider(() => connection.Closed.IsCancellationRequested ? next : connection));
            using var folder = _all.Create("a");
            var call = client.OpenAsync(folder, default);
            await two.DisposeAsync();
            foreach (var file in await call.WaitAsync(Expect.Limit)) file.Dispose();
        }
    }

    [TestMethod]
    public async Task AnswerWhoseSendFails()
    {
        foreach (var isBlocked in new[] { false, true })
        {
            var gate = new TaskCompletionSource();
            var (one, two) = CreatePair();
            var connection = new JsonRpcConnection(new SendTransport(one, (_, _) => isBlocked ? new ValueTask(gate.Task) : throw new IOException()));
            connection.Serve<IFiles>(new FileService(_all));
            connection.Start();

            // The second answer waits behind the first one.
            for (var id = 1; id <= 2; id++) _ = two.SendAsync(Message($$$"""{"jsonrpc":"2.0","id":{{{id}}},"method":"test.files/open","params":[{"$fd":0}]}""", "a"), default).AsTask();
            await two.DisposeAsync();
            gate.TrySetException(new IOException());
            try
            {
                await connection.Completion.WaitAsync(Expect.Limit);
            }
            catch (JsonRpcException)
            {
            }
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task WaitingAnswersAreDisposedOutsideOfTheLock(bool isSendFailing)
    {
        // The disposal can wait for another thread, and this one can need the same connection.
        var gate = new TaskCompletionSource();
        var (one, two) = CreatePair();
        var connection = new JsonRpcConnection(new SendTransport(one, (_, _) => new ValueTask(gate.Task)));
        var disposals = new ConcurrentQueue<bool>();
        connection.Serve<IFiles>(new FileService(_all) { Open = (_, _) => Task.FromResult(new[] { _all.Create("a", UseConnection) }) });
        connection.Start();
        for (var id = 1; id <= 3; id++) await two.SendAsync(Message($$$"""{"jsonrpc":"2.0","id":{{{id}}},"method":"test.files/open","params":[{"$fd":0}]}""", "a"), default);
        await two.DisposeAsync();
        if (isSendFailing) gate.SetException(new IOException());
        try
        {
            await connection.Completion.WaitAsync(Expect.Limit);
        }
        catch (JsonRpcException)
        {
        }
        gate.TrySetResult();
        SpinWait.SpinUntil(() => disposals.Count == 3, Expect.Limit);
        CollectionAssert.AreEqual(new[] { true, true, true }, disposals.ToArray());

        void UseConnection() => disposals.Enqueue(CanBeUsedByAnotherThread(connection));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task WaitingAnswerOfAGroupAtTheEndOfTheConnection(bool isClosing)
    {
        // The answer of the first call waits for the second one, which does not end before the connection.
        var gate = new TaskCompletionSource<Handle[]>();
        var (one, two) = CreatePair();
        var connection = new JsonRpcConnection(one);
        var disposals = new ConcurrentQueue<bool>();
        var service = new FileService(_all) { Open = (name, _) => name == "a" ? Task.FromResult(new[] { _all.Create("file", UseConnection) }) : gate.Task };
        connection.Serve<IFiles>(service);
        connection.Start();
        await two.SendAsync(Message("""[{"jsonrpc":"2.0","id":1,"method":"test.files/open","params":[{"$fd":0}],"attachments":1},{"jsonrpc":"2.0","id":2,"method":"test.files/open","params":[{"$fd":0}],"attachments":1}]""", "a", "b"), default);
        SpinWait.SpinUntil(() => service.Calls.Count == 2, Expect.Limit);
        Assert.IsEmpty(disposals);
        if (isClosing)
        {
            _ = connection.CloseAsync();
            var answer = (await two.ReceiveAsync(int.MaxValue, default).AsTask().WaitAsync(Expect.Limit))!.Value;
            StringAssert.Contains(Encoding.UTF8.GetString(answer.Json.Span), "\"id\":1");
            Assert.HasCount(1, answer.Attachments);
            answer.Attachments[0].Dispose();
            _ = TakeAllAsync(two);
        }
        else
        {
            await two.DisposeAsync();
        }
        SpinWait.SpinUntil(() => disposals.Count == 1, Expect.Limit);
        CollectionAssert.AreEqual(new[] { true }, disposals.ToArray());
        gate.SetResult([]);
        await connection.Completion.WaitAsync(Expect.Limit);

        // The disposal can wait for another thread that needs the same connection.
        void UseConnection() => disposals.Enqueue(CanBeUsedByAnotherThread(connection));
    }

    [TestMethod]
    public async Task ValuesOfAStream()
    {
        var (service, _, client) = Connect();
        var stream = new TestStream<Handle[]>();
        service.Watch = _ => stream;

        // At most three attachments go with one answer: 2, then 1 and 2, then 3, then one without any.
        foreach (var count in new[] { 2, 1, 2, 3, 0 }) stream.Send([.. Enumerable.Range(0, count).Select(i => _all.Create($"{i}"))]);
        using var folder = _all.Create("f");
        await using var values = client.WatchAsync(folder, default).GetAsyncEnumerator();
        foreach (var count in new[] { 2, 1, 2, 3, 0 })
        {
            Assert.IsTrue(await values.MoveNextAsync().AsTask().WaitAsync(Expect.Limit));
            Assert.HasCount(count, values.Current);
            foreach (var file in values.Current)
            {
                Assert.AreEqual(0, file.DisposeCount);
                file.Dispose();
            }
        }
        Assert.IsNull(stream.Error);
    }

    [TestMethod]
    public async Task ValuesThatNobodyAsksForAreDisposed()
    {
        foreach (var isAtOnce in new[] { true, false })
        {
            var (service, _, client) = Connect();
            var stream = new TestStream<Handle[]>();
            service.Watch = _ => stream;
            void SendAll()
            {
                for (var i = 0; i < 6; i++) stream.Send([_all.Create($"{i}")]);
            }

            // Three come with an answer, the fourth is left over in the service, and the others are never produced.
            if (isAtOnce) SendAll();
            using var folder = _all.Create("f");
            var values = client.WatchAsync(folder, default).GetAsyncEnumerator();
            var move = values.MoveNextAsync();
            if (!isAtOnce) SendAll();
            Assert.IsTrue(await move);
            values.Current[0].Dispose();
            if (!isAtOnce)
            {
                // The first answer has one, the next three.
                Assert.IsTrue(await values.MoveNextAsync());
                values.Current[0].Dispose();
            }
            await values.DisposeAsync();
            await stream.Disposed.Task.WaitAsync(Expect.Limit);
            Assert.IsNull(stream.Error);
            foreach (var value in stream.TakeRest()) value[0].Dispose();
        }
    }

    [TestMethod]
    public async Task ValueThatComesAfterTheStopIsDisposed()
    {
        var (service, _, client) = Connect();
        var stream = new TestStream<Handle[]> { IsCancellable = false };
        service.Watch = _ => stream;
        using var folder = _all.Create("f");
        var values = client.WatchAsync(folder, default).GetAsyncEnumerator();
        var move = values.MoveNextAsync();
        await values.DisposeAsync();
        Assert.IsFalse(await move);
        stream.Send([_all.Create("late")]);
        await stream.Disposed.Task.WaitAsync(Expect.Limit);
        Assert.IsNull(stream.Error);
    }

    [TestMethod]
    public async Task StreamThatGoesOnHasTheAttachmentsOfItsCallAgain()
    {
        var pairs = new List<(FileService Service, JsonRpcConnection Client)>();
        var client = JsonRpcContract<IFiles>.Info.CreateClient(new Provider(() =>
        {
            if (pairs.Count == 0 || pairs[^1].Client.Closed.IsCancellationRequested)
            {
                var (service, connection, _) = Connect();
                var stream = new TestStream<Handle[]>();
                stream.Send([_all.Create("a")]);
                service.Watch = _ => stream;
                pairs.Add((service, connection));
            }
            return pairs[^1].Client;
        }));
        using var folder = _all.Create("f");
        await using var values = client.WatchAsync(folder, default).GetAsyncEnumerator();
        for (var i = 0; i < 3; i++)
        {
            Assert.IsTrue(await values.MoveNextAsync().AsTask().WaitAsync(Expect.Limit));
            values.Current[0].Dispose();
            await pairs[^1].Client.CloseAsync();
        }
        foreach (var (service, _) in pairs) Assert.AreEqual("watch f", service.Calls.Single());
    }

    [TestMethod]
    [Timeout(120_000)]
    public async Task CallerDisposesAfterACancellationWhileTheTransportCopies()
    {
        // When the copy failed, the whole connection would end.
        var (_, connection, client) = Connect();
        await Task.WhenAll(Enumerable.Range(0, 4).Select(thread => Task.Run(async () =>
        {
            var random = new Random(thread);
            for (var i = 0; i < 3_000; i++)
            {
                using var source = new CancellationTokenSource();
                var file = _all.Create("a");
                var spins = random.Next(200);
                var cancel = Task.Run(() =>
                {
                    Thread.SpinWait(spins);
                    source.Cancel();
                });
                try
                {
                    foreach (var opened in await client.OpenAsync(file, source.Token)) opened.Dispose();
                }
                catch (OperationCanceledException)
                {
                }
                file.Dispose();
                await cancel;
            }
        }))).WaitAsync(TimeSpan.FromSeconds(60));
        Assert.IsFalse(connection.Closed.IsCancellationRequested);
    }

    [TestMethod]
    public async Task CancelledCallEndsWhenTheTransportHasTakenTheAttachments()
    {
        var taking = new TaskCompletionSource();
        using var isCancelled = new ManualResetEventSlim();
        var (one, two) = CreatePair();
        var connection = new JsonRpcConnection(new SendTransport(one, (_, send) =>
        {
            taking.TrySetResult();
            isCancelled.Wait(Expect.Limit);
            return send();
        }));
        connection.Start();
        _ = TakeAllAsync(two);
        using var source = new CancellationTokenSource();
        using var file = _all.Create("a");
        Task? call = null;
        var calling = Task.Run(() => call = connection.GetClient<IFiles>().OpenAsync(file, source.Token));
        await taking.Task.WaitAsync(Expect.Limit);
        source.Cancel();
        isCancelled.Set();
        await Expect.CancelledAsync(calling);
        Assert.IsFalse(connection.Closed.IsCancellationRequested);
        await two.DisposeAsync();
    }

    [TestMethod]
    [DataRow("result")]
    [DataRow("unreadable")]
    [DataRow("stream")]
    public async Task AnsweredCallEndsWhenTheTransportHasTakenTheAttachments(string kind)
    {
        var taking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var (nextOne, nextTwo) = CreatePair();
        JsonRpcConnection? nextServer = null;
        if (kind != "unreadable")
        {
            var nextService = new FileService(_all) { Watch = _ => OneAsync([_all.Create("s")]) };
            nextServer = new JsonRpcConnection(nextOne);
            nextServer.Serve<IFiles>(nextService);
            nextServer.Start();
        }
        await using var nextConnection = new JsonRpcConnection(nextTwo);
        nextConnection.Start();

        var (one, two) = CreatePair();
        var firstConnection = new JsonRpcConnection(new SendTransport(one, (message, send) =>
        {
            taking.TrySetResult();
            release.Wait(Expect.Limit);
            // The caller must not have disposed the attachment while this transport still takes it.
            foreach (var attachment in message.Attachments) ((Handle)attachment).Copy().Dispose();
            return send();
        }));
        _ = TakeAllAsync(two);

        var client = JsonRpcContract<IFiles>.Info.CreateClient(new Provider(() => firstConnection.Closed.IsCancellationRequested ? nextConnection : firstConnection));
        using var file = _all.Create("a");
        IAsyncEnumerator<Handle[]>? enumerator = null;
        Task call = kind == "stream"
            ? (enumerator = client.WatchAsync(file, default).GetAsyncEnumerator()).MoveNextAsync().AsTask()
            : client.OpenAsync(file, default);
        var starting = Task.Run(firstConnection.Start);
        try
        {
            await taking.Task.WaitAsync(Expect.Limit);

            // The first connection ends while its transport still takes the attachment; the idempotent call moves to the second one and gets answered there.
            await two.DisposeAsync();
            if (kind == "unreadable")
            {
                var received = (await nextOne.ReceiveAsync(int.MaxValue, default).AsTask().WaitAsync(Expect.Limit))!.Value;
                foreach (var attachment in received.Attachments) attachment.Dispose();
                await nextOne.SendAsync(new JsonRpcMessage("""{"jsonrpc":"2.0","id":1,"result":[7]}"""u8.ToArray()), default);
            }

            // Wait until the second connection has processed the answer.
            await Task.Delay(50);
            Assert.IsFalse(call.IsCompleted, "The call ended while the first transport still held its attachments.");
        }
        finally
        {
            release.Set();
        }
        await starting.WaitAsync(Expect.Limit);
        if (kind == "unreadable")
        {
            await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, call);
            await nextOne.DisposeAsync();
        }
        else if (kind == "stream")
        {
            Assert.IsTrue(await ((Task<bool>)call).WaitAsync(Expect.Limit));
            foreach (var opened in enumerator!.Current) opened.Dispose();
            await enumerator.DisposeAsync();
        }
        else
        {
            foreach (var opened in await ((Task<Handle[]>)call).WaitAsync(Expect.Limit)) opened.Dispose();
        }
        if (nextServer is not null) await nextServer.DisposeAsync();
        await firstConnection.Completion.WaitAsync(Expect.Limit);

        static async IAsyncEnumerable<Handle[]> OneAsync(Handle[] value)
        {
            yield return value;
            await Task.CompletedTask;
        }
    }

    [TestMethod]
    public async Task MemoryTransportDisposesItsCopies()
    {
        // A message that waits, one that is too large, and one to a side that has closed.
        var (one, two) = CreatePair();
        var waiting = one.SendAsync(Message("{}", "a"), default).AsTask();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await one.SendAsync(Message("{}", "b"), default));
        await two.DisposeAsync();
        await waiting.WaitAsync(Expect.Limit);
        await one.SendAsync(Message("{}", "c"), default);
        await one.DisposeAsync();
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(async () => await one.SendAsync(Message("{}", "d"), default));

        foreach (var isReceiverFirst in new[] { true, false })
        {
            (one, two) = CreatePair();
            var receive = isReceiverFirst ? two.ReceiveAsync(1, default).AsTask() : null;
            _ = one.SendAsync(Message("{}", "e"), default).AsTask();
            await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, receive ?? two.ReceiveAsync(1, default).AsTask());
        }

        (one, _) = JsonRpcMemoryTransport.CreatePair(2, static handle => ((Handle)handle).Name == "bad" ? throw new IOException() : ((Handle)handle).Copy());
        Assert.IsFalse((await Assert.ThrowsExactlyAsync<JsonRpcException>(async () => await one.SendAsync(Message("{}", "f", "bad"), default))).MayHaveRun);
        await Assert.ThrowsExactlyAsync<JsonRpcException>(async () => await one.SendAsync(Message("{}", "g", "h", "i"), default));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => JsonRpcMemoryTransport.CreatePair(-1, static handle => handle));
        Assert.ThrowsExactly<ArgumentNullException>(() => JsonRpcMemoryTransport.CreatePair(1, null!));
    }

    [TestMethod]
    public void AddAndTakeNeedAMessage()
    {
        using var file = _all.Create("a");
        Assert.ThrowsExactly<InvalidOperationException>(() => JsonRpcAttachments.Add(file));
        Assert.ThrowsExactly<InvalidOperationException>(() => JsonRpcAttachments.Take<Handle>(0));
        Assert.ThrowsExactly<ArgumentNullException>(() => JsonRpcAttachments.Add(null!));
    }

    /// <summary>Creates a message whose attachments stay here, as the transport copies them.</summary>
    private JsonRpcMessage Message(string json, params string[] names)
    {
        var handles = names.Select(name => _all.Create(name)).ToArray();
        _sent.AddRange(handles);
        return new JsonRpcMessage(Encoding.UTF8.GetBytes(json), handles);
    }

    private static (IJsonRpcTransport One, IJsonRpcTransport Two) CreatePair(int maxAttachments = 4) => JsonRpcMemoryTransport.CreatePair(maxAttachments, static handle => ((Handle)handle).Copy());

    private (FileService Service, JsonRpcConnection ClientConnection, IFiles Client) Connect()
    {
        var (one, two) = CreatePair();
        var service = new FileService(_all);
        var connection = new JsonRpcConnection(one);
        connection.Serve<IFiles>(service);
        connection.Start();
        var clientConnection = new JsonRpcConnection(two);
        clientConnection.Start();
        return (service, clientConnection, clientConnection.GetClient<IFiles>());
    }

    /// <summary>Checks that the lock of the connection is free. The thread is a new one, because the pool can need seconds for one more.</summary>
    private static bool CanBeUsedByAnotherThread(JsonRpcConnection connection)
    {
        var thread = new Thread(() => _ = connection.GetClient<IFiles>().PingAsync(default));
        thread.Start();
        return thread.Join(TimeSpan.FromSeconds(3));
    }

    /// <summary>Reads what comes, and disposes its attachments.</summary>
    /// <param name="last">A text of the last message to read. Without it, this reads until the end of the transport.</param>
    private static async Task TakeAllAsync(IJsonRpcTransport transport, string? last = null)
    {
        while (await transport.ReceiveAsync(int.MaxValue, default) is { } message)
        {
            var isLast = last is not null && Encoding.UTF8.GetString(message.Json.Span).Contains(last, StringComparison.Ordinal);
            foreach (var attachment in message.Attachments) attachment.Dispose();
            if (isLast) return;
        }
    }
}
