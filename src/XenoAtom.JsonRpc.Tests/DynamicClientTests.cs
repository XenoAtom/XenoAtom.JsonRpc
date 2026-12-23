// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text;
using System.Text.Json;

namespace XenoAtom.JsonRpc.Tests;

[TestClass]
public class DynamicClientTests
{
    private static readonly JsonRpcDynamicMethod s_getPosition = new("test.robot.v2/getPosition");
    private static readonly JsonRpcDynamicMethod s_move = new("test.robot.v2/move");
    private static readonly JsonRpcDynamicMethod s_findName = new("test.robot.v2/findName");
    private static readonly JsonRpcDynamicMethod s_measure = new("test.robot.v2/measure") { IsIdempotent = true };
    private static readonly JsonRpcDynamicMethod s_log = new("test.robot.v2/log");
    private static readonly JsonRpcDynamicMethod s_count = new("test.robot.v2/count");
    private static readonly JsonRpcDynamicMethod s_watch = new("test.robot.v2/watch") { IsIdempotent = true };

    [TestMethod]
    public async Task Calls()
    {
        var client = new RobotPair().Client;
        AssertJson("""{"x":1,"y":2}""", await client.CallAsync(s_getPosition, null, default));
        AssertJson("""{"x":3,"y":4}""", await client.CallAsync(s_move, Parse("""{"y":4,"x":3}"""), default));
        AssertJson("""{"x":3,"y":7}""", await client.CallAsync(s_move, Parse("""{"x":3}"""), default));
        AssertJson("""{"x":5,"y":6}""", await client.CallAsync(s_move, Parse("[5,6]"), default));
        AssertJson("\"one\"", await client.CallAsync(s_findName, Parse("[1]"), default));

        // Without parameters can also be written like this.
        AssertJson("""{"x":1,"y":2}""", await client.CallAsync(s_getPosition, Parse("{}"), default));
        AssertJson("""{"x":1,"y":2}""", await client.CallAsync(s_getPosition, Parse("[]"), default));

        // A null result, and a method without a result.
        AssertJson("null", await client.CallAsync(s_findName, Parse("[2]"), default));
        AssertJson("null", await client.CallAsync(new("test.robot.v2/reset"), null, default));
    }

    [TestMethod]
    public async Task Messages()
    {
        var (connection, peer) = Peer.Connect();
        await using var _ = connection;
        var client = new JsonRpcDynamicClient(connection);
        var method = new JsonRpcDynamicMethod("other \"é\"/x");
        var call = client.CallAsync(method, null, default);
        Assert.AreEqual("""{"jsonrpc":"2.0","id":1,"method":"other \"é\"/x"}""", peer.Take());
        await peer.SendAsync("""{"jsonrpc":"2.0","id":1,"result":[1.50,{"a":null}]}""");
        AssertJson("""[1.50,{"a":null}]""", await call);

        var named = client.CallAsync(method, Parse("""{ "b": 1.0, "a": [ "é<" ] }"""), default);
        Assert.AreEqual("""{"jsonrpc":"2.0","id":2,"method":"other \"é\"/x","params":{"b":1.0,"a":["é<"]}}""", peer.Take());
        var positional = client.CallAsync(method, Parse("[ 1, {} ]"), default);
        Assert.AreEqual("""{"jsonrpc":"2.0","id":3,"method":"other \"é\"/x","params":[1,{}]}""", peer.Take());
        await client.SendOneWayAsync(method, Parse("[]"), default);
        Assert.AreEqual("""{"jsonrpc":"2.0","method":"other \"é\"/x","params":[]}""", peer.Take());
    }

    [TestMethod]
    public async Task ParametersAreCopied()
    {
        var stream = new TestStream<Position>();
        stream.Finish();
        var client = new RobotPair(new Robot { Count = _ => stream }).Client;
        Task<JsonElement> call;
        IAsyncEnumerable<JsonElement> values;
        using (var document = JsonDocument.Parse("[1]"))
        {
            values = client.StreamAsync(s_count, document.RootElement, default);
            call = client.CallAsync(s_move, document.RootElement, default);
        }
        Assert.AreEqual(1, (await call).GetProperty("x").GetInt32());
        Assert.IsEmpty(await ReadAsync(values));
    }

    [TestMethod]
    public async Task WrongArguments()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => new JsonRpcDynamicClient(null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => new JsonRpcDynamicMethod(null!));
        Assert.ThrowsExactly<ArgumentException>(() => new JsonRpcDynamicMethod(""));
        Assert.ThrowsExactly<ArgumentException>(() => new JsonRpcDynamicMethod("$/cancelRequest"));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new JsonRpcDynamicMethod("a") { Deadline = TimeSpan.FromSeconds(-1) });

        var (connection, peer) = Peer.Connect();
        await using var _ = connection;
        var client = new JsonRpcDynamicClient(connection);
        Assert.ThrowsExactly<ArgumentNullException>(() => { client.CallAsync(null!, null, default); });
        foreach (var json in new[] { "null", "1", "\"{}\"", "true" })
        {
            Assert.ThrowsExactly<ArgumentException>(() => { client.CallAsync(s_move, Parse(json), default); }, json);
            Assert.ThrowsExactly<ArgumentException>(() => { client.SendOneWayAsync(s_move, Parse(json), default); }, json);
            Assert.ThrowsExactly<ArgumentException>(() => client.StreamAsync(s_move, Parse(json), default), json);
        }
        Assert.ThrowsExactly<ArgumentException>(() => { client.CallAsync(s_move, default(JsonElement), default); });
        Assert.IsEmpty(peer.Received);
    }

    [TestMethod]
    public async Task Errors()
    {
        var pair = new RobotPair(new Robot { Measure = _ => throw new JsonRpcException(7, "Broken") }, new JsonRpcOptions { Authorize = static _ => false });
        var client = pair.Client;
        var denied = await Expect.ErrorAsync(JsonRpcErrorCodes.Denied, client.CallAsync(s_move, Parse("[1]"), default));
        Assert.AreEqual("test.robot/move", denied.Permission);
        Assert.AreEqual("Broken", (await Expect.ErrorAsync(7, client.CallAsync(s_measure, null, default))).Message);

        await Expect.ErrorAsync(JsonRpcErrorCodes.MethodNotFound, client.CallAsync(new("test.robot/getPosition"), null, default));
        await Expect.ErrorAsync(JsonRpcErrorCodes.MethodNotFound, ReadAsync(client.StreamAsync(new("test.robot.v2/none"), null, default)));
        await Expect.ErrorAsync(JsonRpcErrorCodes.InvalidParams, client.CallAsync(s_findName, null, default));
        await Expect.ErrorAsync(JsonRpcErrorCodes.InvalidParams, client.CallAsync(s_findName, Parse("""{"id":"one"}"""), default));
        await Expect.ErrorAsync(JsonRpcErrorCodes.InvalidParams, client.CallAsync(s_findName, Parse("""{"id":1,"other":1}"""), default));

        await pair.ClientConnection.CloseAsync();
        await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, client.CallAsync(s_getPosition, null, default));
        await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, client.SendOneWayAsync(s_log, Parse("[\"a\"]"), default));
        await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, ReadAsync(client.StreamAsync(s_watch, null, default)));
    }

    [TestMethod]
    public async Task CancellationDeadlineAndLimits()
    {
        var time = new ManualTime();
        var tokens = new List<CancellationToken>();
        var robot = new Robot
        {
            Measure = token =>
            {
                tokens.Add(token);
                return new TaskCompletionSource<int>().Task.WaitAsync(token);
            },
        };
        var client = new RobotPair(robot, clientOptions: new JsonRpcOptions { TimeProvider = time, MaxMessageBytes = 1024, MaxCalls = 2 }).Client;

        using var source = new CancellationTokenSource();
        var cancelled = client.CallAsync(s_measure, null, source.Token);
        source.Cancel();
        await Expect.CancelledAsync(cancelled);
        await Expect.CancelledAsync(client.CallAsync(s_measure, null, source.Token));
        Assert.HasCount(1, tokens);
        Assert.IsTrue(tokens[0].IsCancellationRequested);

        // The deadline of the method, and the one of the connection.
        var early = client.CallAsync(new(s_measure.Name) { Deadline = TimeSpan.FromSeconds(2) }, null, default);
        var late = client.CallAsync(s_measure, null, default);
        await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, client.CallAsync(s_measure, null, default));
        time.Advance(TimeSpan.FromSeconds(3));
        await Expect.ErrorAsync(JsonRpcErrorCodes.DeadlineExceeded, early);
        Assert.IsFalse(late.IsCompleted);
        time.Advance(TimeSpan.FromSeconds(8));
        await Expect.ErrorAsync(JsonRpcErrorCodes.DeadlineExceeded, late);

        await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, client.CallAsync(s_log, Parse($"[\"{new string('a', 1100)}\"]"), default));
    }

    [TestMethod]
    public async Task IdempotentCallGoesToTheNextConnection()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new RobotPair(new Robot { Measure = _ => { started.TrySetResult(); return new TaskCompletionSource<int>().Task; } });
        var second = new RobotPair(new Robot { Measure = _ => Task.FromResult(2) });
        var client = new JsonRpcDynamicClient(new Provider(() => (first.ClientConnection.Closed.IsCancellationRequested ? second : first).ClientConnection));

        var idempotent = client.CallAsync(s_measure, null, default);
        var other = client.CallAsync(new(s_measure.Name), null, default);
        await started.Task.WaitAsync(Expect.Limit);
        await first.ClientConnection.CloseAsync();
        AssertJson("2", await idempotent.WaitAsync(Expect.Limit));
        Assert.IsTrue((await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, other)).MayHaveRun);
    }

    [TestMethod]
    public async Task OneWay()
    {
        var robot = new Robot();
        var client = new RobotPair(robot).Client;
        await client.SendOneWayAsync(s_log, Parse("""{"text":"hello"}"""), default);
        Assert.AreEqual("hello", await robot.Logged.Task.WaitAsync(Expect.Limit));

        // Nobody learns that the method does not exist.
        await client.SendOneWayAsync(new("test.robot.v2/none"), null, default);

        // A caller that wants an answer gets one.
        AssertJson("null", await client.CallAsync(s_log, Parse("[\"again\"]"), default));
    }

    [TestMethod]
    public async Task Stream()
    {
        var stream = new TestStream<Position>();
        var client = new RobotPair(new Robot { Count = _ => stream }).Client;
        stream.Send(new Position(1, 1));
        stream.Send(new Position(2, 2));
        var values = client.StreamAsync(s_count, Parse("[2]"), default);
        Assert.AreEqual(0, stream.MoveCount);
        stream.Finish();
        CollectionAssert.AreEqual(new[] { """{"x":1,"y":1}""", """{"x":2,"y":2}""" }, await ReadAsync(values));
        await stream.Disposed.Task.WaitAsync(Expect.Limit);
        Assert.IsNull(stream.Error);
    }

    [TestMethod]
    public async Task StreamWithAnEarlyStop()
    {
        var stream = new TestStream<Position>();
        var client = new RobotPair(new Robot { Count = _ => stream }).Client;
        stream.Send(new Position(1, 1));
        await foreach (var value in client.StreamAsync(s_count, Parse("""{"count":2}"""), default))
        {
            AssertJson("""{"x":1,"y":1}""", value);
            break;
        }
        await stream.Disposed.Task.WaitAsync(Expect.Limit);
        Assert.IsNull(stream.Error);

        // The token of the method, and that of an enumeration.
        using var source = new CancellationTokenSource();
        var waiting = new TestStream<int?>();
        client = new RobotPair(new Robot { Watch = _ => waiting }).Client;
        var values = ReadAsync(client.StreamAsync(s_watch, null, source.Token));
        source.Cancel();
        await Expect.CancelledAsync(values);
        await waiting.Disposed.Task.WaitAsync(Expect.Limit);
    }

    [TestMethod]
    public async Task IdempotentStreamGoesOnAfterARestart()
    {
        var pairs = new List<RobotPair>();
        var client = new JsonRpcDynamicClient(new Provider(() =>
        {
            if (pairs.Count == 0 || pairs[^1].ClientConnection.Closed.IsCancellationRequested)
            {
                var watch = new TestStream<int?>();
                watch.Send(pairs.Count == 1 ? null : pairs.Count);
                var count = new TestStream<Position>();
                count.Send(new Position(pairs.Count, 0));
                pairs.Add(new RobotPair(new Robot { Watch = _ => watch, Count = _ => count }));
            }
            return pairs[^1].ClientConnection;
        }));

        await using var values = client.StreamAsync(s_watch, null, default).GetAsyncEnumerator();
        foreach (var expected in new[] { "0", "null", "2" })
        {
            Assert.IsTrue(await values.MoveNextAsync().AsTask().WaitAsync(Expect.Limit));
            AssertJson(expected, values.Current);
            if (pairs.Count < 3) await pairs[^1].ServiceConnection.CloseAsync();
        }

        // Without IsIdempotent it ends.
        await using var other = client.StreamAsync(s_count, Parse("[1]"), default).GetAsyncEnumerator();
        Assert.IsTrue(await other.MoveNextAsync());
        await pairs[^1].ServiceConnection.CloseAsync();
        await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, other.MoveNextAsync().AsTask());
        Assert.HasCount(3, pairs);
    }

    [TestMethod]
    public async Task OtherResultsAreNoStreams()
    {
        var client = new RobotPair().Client;
        foreach (var (method, json) in new[] { (s_getPosition, "[]"), (s_measure, "[]"), (s_findName, "[2]") })
        {
            var error = await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, ReadAsync(client.StreamAsync(method, Parse(json), default)));
            Assert.Contains(method.Name, error.Message);
        }

        // Another library can leave out all members of a stream that is empty.
        var (connection, peer) = Peer.Connect();
        await using var _ = connection;
        peer.OnMessage = _ => peer.SendAsync("""{"jsonrpc":"2.0","id":1,"result":{}}""");
        Assert.IsEmpty(await ReadAsync(new JsonRpcDynamicClient(connection).StreamAsync(new("x"), null, default)));
    }

    [TestMethod]
    public async Task Discover()
    {
        var client = new RobotPair().Client;
        var description = await client.CallAsync(new("rpc.discover"), null, default);
        Assert.AreEqual("test.robot", description.GetProperty("info").GetProperty("title").GetString());
        Assert.IsTrue(JsonElement.DeepEquals(description, await client.CallAsync(new("rpc.discover"), Parse("""{"contract":"test.robot.v2"}"""), default)));

        // What it says is enough for the calls of the other tests.
        var methods = description.GetProperty("methods").EnumerateArray().ToDictionary(static method => method.GetProperty("name").GetString()!);
        Assert.IsTrue(methods[s_watch.Name].GetProperty("x-stream").GetBoolean());
        Assert.IsTrue(methods[s_watch.Name].GetProperty("x-idempotent").GetBoolean());
        Assert.IsTrue(methods[s_log.Name].GetProperty("x-one-way").GetBoolean());
    }

    [TestMethod]
    public async Task AttachmentsAreRefusedAndDisposed()
    {
        var all = new Handles();
        var (one, two) = JsonRpcMemoryTransport.CreatePair(3, static handle => ((Handle)handle).Copy());
        var service = new FileService(all);
        await using var serviceConnection = new JsonRpcConnection(one);
        serviceConnection.Serve<IFiles>(service);
        serviceConnection.Start();
        await using var clientConnection = new JsonRpcConnection(two);
        clientConnection.Start();
        var client = new JsonRpcDynamicClient(clientConnection);

        // The parameters need one.
        var error = await Expect.ErrorAsync(JsonRpcErrorCodes.InvalidParams, client.CallAsync(new("test.files/open"), Parse("""{"folder":{"$fd":0}}"""), default));
        Assert.Contains("'folder'", error.Message);
        Assert.IsEmpty(service.Calls);
        AssertJson("null", await client.CallAsync(new("test.files/ping"), null, default));
        Assert.AreEqual(0, all.Count);
    }

    [TestMethod]
    public async Task ObjectsAreRefusedAndDisposed()
    {
        var pair = new RoomPair();
        var client = new JsonRpcDynamicClient(pair.ClientConnection);
        var error = await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, client.CallAsync(new("test.rooms/open"), Parse("""{"name":"a"}"""), default));
        Assert.AreEqual("The answer of test.rooms/open has 1 attachment, but the client can take none.", error.Message);
        pair.Service.AssertDisposedOnce(1);

        // A method that returns no object this time is no problem.
        AssertJson("null", await client.CallAsync(new("test.rooms/find"), Parse("""["none"]"""), default));
        await pair.ClientConnection.CloseAsync().AsTask().WaitAsync(Expect.Limit);
        Assert.IsEmpty(pair.Failures);
        Assert.IsEmpty(pair.Opened);
    }

    [TestMethod]
    public async Task AttachmentsOfAnswersAreRefusedAndDisposed()
    {
        var all = new Handles();
        var (one, two) = JsonRpcMemoryTransport.CreatePair(3, static handle => ((Handle)handle).Copy());
        await using var clientConnection = new JsonRpcConnection(one);
        clientConnection.Start();
        var client = new JsonRpcDynamicClient(clientConnection);

        // The other side needs no attachment in the call, but answers with some.
        var call = client.CallAsync(new("test/get"), null, default);
        await AnswerAsync("""[{"$fd":0},{"$fd":1}]""", 2);
        var error = await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, call);
        Assert.AreEqual("The answer of test/get has 2 attachments, but the client can take none.", error.Message);

        // A stream is stopped there, whichever answer has them.
        var values = ReadAsync(client.StreamAsync(new("test/watch"), null, default));
        await AnswerAsync("""{"token":5,"values":[{"$fd":0}]}""", 1);
        await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, values);
        Assert.Contains("\"$/enumerator/abort\",\"params\":{\"token\":5}", await TakeAsync());

        values = ReadAsync(client.StreamAsync(new("test/watch"), null, default));
        await AnswerAsync("""{"token":6,"values":[]}""", 0);
        await AnswerAsync("""{"values":[{"$fd":0}],"finished":false}""", 1);
        await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, values);
        Assert.Contains("\"$/enumerator/abort\",\"params\":{\"token\":6}", await TakeAsync());

        Assert.AreEqual(8, all.Count);
        all.AssertDisposedOnce();

        async Task AnswerAsync(string result, int count)
        {
            var id = Parse(await TakeAsync()).GetProperty("id").GetInt64();
            var handles = Enumerable.Range(0, count).Select(index => all.Create($"{result} {index}")).ToArray();
            await two.SendAsync(new JsonRpcMessage(Encoding.UTF8.GetBytes($$"""{"jsonrpc":"2.0","id":{{id}},"result":{{result}}}"""), handles), default);
            foreach (var handle in handles) handle.Dispose();
        }

        async Task<string> TakeAsync()
        {
            var message = await two.ReceiveAsync(int.MaxValue, default).AsTask().WaitAsync(Expect.Limit);
            return Encoding.UTF8.GetString(message!.Value.Json.Span);
        }
    }

    private static JsonElement Parse(string json) => JsonElement.Parse(json);

    private static void AssertJson(string expected, JsonElement actual) => Assert.AreEqual(expected, actual.GetRawText());

    private static async Task<string[]> ReadAsync(IAsyncEnumerable<JsonElement> values)
    {
        var all = new List<string>();
        await foreach (var value in values) all.Add(value.GetRawText());
        return [.. all];
    }
}
