// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Diagnostics;
using XenoAtom.JsonRpc.Tests.HandWritten;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>Each message that exists, compared as text, in both directions.</summary>
[TestClass]
[DoNotParallelize] // Listeners of activities are global.
public sealed class MessageTests
{
    private const string StateJson = """{"now":"2026-12-22T18:00:00+00:00","isSynchronized":true}""";

    [TestMethod]
    public async Task ClientWritesCallAndReadsAnswer()
    {
        var (connection, peer) = Peer.Connect();
        var client = connection.GetClient<IHandWritten>();

        var set = client.SetTimeAsync(HandWrittenService.DefaultState.Now, default);
        Assert.AreEqual("""{"jsonrpc":"2.0","id":1,"method":"test.hand/setTime","params":{"time":"2026-12-22T18:00:00+00:00"}}""", peer.Take());
        Assert.IsFalse(set.IsCompleted);
        await peer.SendAsync("""{"jsonrpc":"2.0","id":1,"result":null}""");
        await set;

        var get = client.GetStateAsync(default);
        Assert.AreEqual("""{"jsonrpc":"2.0","id":2,"method":"test.hand/getState"}""", peer.Take());
        await peer.SendAsync("""{"result":{"later":[{}],"isSynchronized":true,"now":"2026-12-22T18:00:00+00:00"},"id":2,"error":null,"other":1,"jsonrpc":"2.0"}""");
        Assert.AreEqual(HandWrittenService.DefaultState, await get);
    }

    [TestMethod]
    public async Task ClientWritesAllKindsOfValues()
    {
        var (connection, peer) = Peer.Connect();
        var client = connection.GetClient<IHandWritten>();

        var first = client.FindAsync(StateKind.Previous, new Query("ä<b>\"'+", 3), new TimeSpan(1, 2, 3, 4), [1, 2, 255], default);
        Assert.AreEqual("""{"jsonrpc":"2.0","id":1,"method":"test.hand/find","params":{"kind":"Previous","query":{"text":"ä<b>\"'+","maximum":3},"age":"1.02:03:04","data":"AQL/"}}""", peer.Take());
        await peer.SendAsync("""{"jsonrpc":"2.0","id":1,"result":null}""");
        Assert.IsNull(await first);

        var second = client.FindAsync(StateKind.Current, new Query(""), null, [], default);
        Assert.AreEqual("""{"jsonrpc":"2.0","id":2,"method":"test.hand/find","params":{"kind":"Current","query":{"text":"","maximum":10},"age":null,"data":""}}""", peer.Take());
        await peer.SendAsync($$"""{"jsonrpc":"2.0","id":2,"result":{{StateJson}}}""");
        Assert.AreEqual(HandWrittenService.DefaultState, await second);
    }

    [TestMethod]
    public async Task ServiceReadsCallAndWritesAnswer()
    {
        var times = new List<DateTimeOffset>();
        var (_, peer) = Peer.Connect(service: new HandWrittenService { SetTime = (time, _) => { times.Add(time); return Task.CompletedTask; } });

        await peer.SendAsync("""{"jsonrpc":"2.0","id":7,"method":"test.hand/setTime","params":{"time":"2026-12-22T18:00:00+00:00"}}""");
        Assert.AreEqual("""{"jsonrpc":"2.0","id":7,"result":null}""", peer.Take());
        await peer.SendAsync("""{"params":["2026-12-22T18:00:00+00:00"],"method":"test.hand\u002fsetTime","id":"a\"\u00e4","jsonrpc":"2.0"}""");
        Assert.AreEqual("""{"jsonrpc":"2.0","id":"a\"ä","result":null}""", peer.Take());
        await peer.SendAsync("""{"jsonrpc":"2.0","id":-9,"method":"test.hand/getState","params":{}}""");
        Assert.AreEqual($$"""{"jsonrpc":"2.0","id":-9,"result":{{StateJson}}}""", peer.Take());
        await peer.SendAsync("""{"jsonrpc":"2.0","id":10,"method":"test.hand/getState","params":[]}""");
        Assert.AreEqual($$"""{"jsonrpc":"2.0","id":10,"result":{{StateJson}}}""", peer.Take());
        CollectionAssert.AreEqual(new[] { HandWrittenService.DefaultState.Now, HandWrittenService.DefaultState.Now }, times);
    }

    [TestMethod]
    public async Task ServiceReadsAllKindsOfValues()
    {
        (StateKind, Query, TimeSpan?, string)? seen = null;
        var service = new HandWrittenService { Find = (kind, query, age, data, _) => { seen = (kind, query, age, Convert.ToHexString(data)); return Task.FromResult<State?>(HandWrittenService.DefaultState); } };
        var (_, peer) = Peer.Connect(service: service);

        await peer.SendAsync("""{"jsonrpc":"2.0","id":1,"method":"test.hand/find","params":{"data":"AQL/","age":"1.02:03:04","query":{"text":"ä"},"kind":"Previous"}}""");
        Assert.AreEqual($$"""{"jsonrpc":"2.0","id":1,"result":{{StateJson}}}""", peer.Take());
        Assert.AreEqual((StateKind.Previous, new Query("ä"), new TimeSpan(1, 2, 3, 4), "0102FF"), seen);
        await peer.SendAsync("""{"jsonrpc":"2.0","id":2,"method":"test.hand/find","params":["Current",{"text":"b","maximum":2},null,""]}""");
        Assert.AreEqual((StateKind.Current, new Query("b", 2), null, ""), seen);
    }

    [TestMethod]
    public async Task ErrorIsWrittenAndRead()
    {
        var (_, service) = Peer.Connect(new JsonRpcOptions { Authorize = _ => false }, new HandWrittenService());
        await service.SendAsync("""{"jsonrpc":"2.0","id":7,"method":"test.hand/setTime","params":{"time":"2026-12-22T18:00:00+00:00"}}""");
        const string Error = """{"jsonrpc":"2.0","id":7,"error":{"code":-32010,"message":"Denied","data":{"permission":"test.hand/set"}}}""";
        Assert.AreEqual(Error, service.Take());

        var (connection, client) = Peer.Connect();
        var call = connection.GetClient<IHandWritten>().SetTimeAsync(default, default);
        await client.SendAsync(Error.Replace("\"id\":7", "\"id\":1", StringComparison.Ordinal));
        var exception = await Expect.ErrorAsync(JsonRpcErrorCodes.Denied, call);
        Assert.AreEqual("Denied", exception.Message);
        Assert.AreEqual("test.hand/set", exception.Permission);
        Assert.IsFalse(exception.MayHaveRun);
    }

    [TestMethod]
    [DataRow("""{"code":5,"message":"x","data":[1,{"permission":"p"}]}""", 5, "x")]
    [DataRow("""{"data":{"type":"System.Exception","permission":7,"stack":{"reference":"r"}},"code":-3,"other":{},"message":null}""", -3, "")]
    [DataRow("""{"code":"5","message":"x"}""", JsonRpcErrorCodes.InternalError, null)]
    [DataRow("""{}""", JsonRpcErrorCodes.InternalError, null)]
    [DataRow("""[5]""", JsonRpcErrorCodes.InternalError, null)]
    [DataRow("5", JsonRpcErrorCodes.InternalError, null)]
    public async Task ErrorOfAnotherLibraryIsRead(string error, int code, string? message)
    {
        var (connection, peer) = Peer.Connect();
        var call = connection.GetClient<IHandWritten>().GetStateAsync(default);
        await peer.SendAsync($$"""{"jsonrpc":"2.0","id":1,"error":{{error}}}""");
        var exception = await Expect.ErrorAsync(code, call);
        if (message is not null) Assert.AreEqual(message, exception.Message);
        Assert.IsNull(exception.Permission);
        Assert.IsNull(exception.Reference);
    }

    [TestMethod]
    public async Task OneWayCallHasNoIdAndNoAnswer()
    {
        var (connection, peer) = Peer.Connect();
        var call = connection.GetClient<IHandWritten>().LogAsync("hello", null, default);
        Assert.IsTrue(call.IsCompletedSuccessfully);
        const string Message = """{"jsonrpc":"2.0","method":"test.hand/log","params":{"message":"hello","category":null}}""";
        Assert.AreEqual(Message, peer.Take());

        var log = new List<string>();
        var (_, service) = Peer.Connect(service: new HandWrittenService { Log = (message, category, _) => { log.Add($"{message} {category}"); return ValueTask.CompletedTask; } });
        await service.SendAsync(Message);
        await service.SendAsync("""{"jsonrpc":"2.0","method":"test.hand/log","params":["a","b"]}""");
        CollectionAssert.AreEqual(new[] { "hello ", "a b" }, log);
        Assert.IsEmpty(service.Received);
    }

    [TestMethod]
    public async Task CancelIsWrittenAndRead()
    {
        var (connection, peer) = Peer.Connect();
        using var source = new CancellationTokenSource();
        var call = connection.GetClient<IHandWritten>().GetStateAsync(source.Token);
        peer.Take();
        await source.CancelAsync();
        Assert.AreEqual("""{"jsonrpc":"2.0","method":"$/cancelRequest","params":{"id":1}}""", peer.Take());
        await Expect.CancelledAsync(call);

        var token = default(CancellationToken);
        var (_, service) = Peer.Connect(service: new HandWrittenService { GetState = async cancel => { token = cancel; await Task.Delay(Timeout.Infinite, cancel); return HandWrittenService.DefaultState; } });
        await service.SendAsync("""{"jsonrpc":"2.0","id":"x","method":"test.hand/getState"}""");
        await service.SendAsync("""{"jsonrpc":"2.0","method":"$/cancelRequest","params":{"other":{"id":1},"id":"x"}}""");
        Assert.AreEqual("""{"jsonrpc":"2.0","id":"x","error":{"code":-32800,"message":"Cancelled"}}""", service.Take());
        Assert.IsTrue(token.IsCancellationRequested);
        Assert.IsEmpty(service.Received);
    }

    [TestMethod]
    public async Task ClosedIsWritten()
    {
        var (connection, peer) = Peer.Connect(service: new HandWrittenService());
        await connection.CloseAsync();
        Assert.AreEqual("""{"jsonrpc":"2.0","method":"$/closed","params":{"last":0}}""", peer.Take());

        (connection, peer) = Peer.Connect(service: new HandWrittenService());
        await peer.SendAsync("""{"jsonrpc":"2.0","id":17,"method":"test.hand/getState"}""");
        await peer.SendAsync("""{"jsonrpc":"2.0","id":3,"method":"test.hand/getState"}""");
        await peer.SendAsync("""{"jsonrpc":"2.0","id":"99","method":"test.hand/getState"}""");
        await peer.SendAsync("""{"jsonrpc":"2.0","id":100,"method":"test.hand/other"}""");
        peer.Received.Clear();
        await connection.CloseAsync(new JsonRpcException(JsonRpcErrorCodes.Denied, "Denied") { Permission = "sample.clock" });
        Assert.AreEqual("""{"jsonrpc":"2.0","method":"$/closed","params":{"code":-32010,"message":"Denied","data":{"permission":"sample.clock"},"last":17}}""", peer.Take());
        await peer.Closed.Task.WaitAsync(Expect.Limit);
        await connection.Completion.WaitAsync(Expect.Limit);
    }

    [TestMethod]
    public async Task ClosedIsRead()
    {
        var (connection, peer) = Peer.Connect();
        _ = peer.SendAsync("""{"jsonrpc":"2.0","method":"$/closed","params":{"later":{"code":1},"last":0,"message":"Denied","code":-32010,"data":{"permission":"sample.clock","x":[]}}}""");
        var exception = await Expect.ErrorAsync(JsonRpcErrorCodes.Denied, connection.Completion);
        Assert.AreEqual("Denied", exception.Message);
        Assert.AreEqual("sample.clock", exception.Permission);
        await peer.Closed.Task.WaitAsync(Expect.Limit);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow(""","params":{}""")]
    [DataRow(""","params":{"last":0}""")]
    [DataRow(""","params":[]""")]
    [DataRow(""","params":null""")]
    public async Task ClosedWithoutReasonIsNoFailure(string parameters)
    {
        var (connection, peer) = Peer.Connect();
        _ = peer.SendAsync($$"""{"jsonrpc":"2.0","method":"$/closed"{{parameters}}}""");
        await connection.Completion.WaitAsync(Expect.Limit);
    }

    [TestMethod]
    public async Task TraceIsWrittenAndRead()
    {
        using var listener = new ActivityListener { ShouldListenTo = source => source.Name is "XenoAtom.JsonRpc" or "Tests", Sample = (ref _) => ActivitySamplingResult.AllData };
        ActivitySource.AddActivityListener(listener);
        using var source = new ActivitySource("Tests");

        var (connection, peer) = Peer.Connect();
        using (var activity = source.StartActivity("caller")!)
        {
            activity.TraceStateString = "a=\"b\"";
            _ = connection.GetClient<IHandWritten>().SetTimeAsync(HandWrittenService.DefaultState.Now, default);
            Assert.AreEqual($$$"""{"jsonrpc":"2.0","id":1,"method":"test.hand/setTime","params":{"time":"2026-12-22T18:00:00+00:00"},"traceparent":"{{{activity.Id}}}","tracestate":"a=\"b\""}""", peer.Take());
            Assert.AreEqual(activity, Activity.Current);
        }

        // The activity that is current at the start of the connection is not the one of its calls.
        Activity? seen = null, afterwards = null;
        Peer service;
        using (source.StartActivity("start"))
        {
            (_, service) = Peer.Connect(service: new HandWrittenService { GetState = async _ => { seen = Activity.Current; await Task.Yield(); afterwards = Activity.Current; throw new JsonRpcException(1, "x"); } });
        }
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.OnMessage = _ => answer.TrySetResult();
        await service.SendAsync("""{"jsonrpc":"2.0","id":1,"traceparent":"00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01","method":"test.hand/getState","tracestate":"c=d"}""");
        await answer.Task.WaitAsync(Expect.Limit);
        Assert.IsNotNull(seen);
        Assert.AreSame(seen, afterwards);
        Assert.AreEqual("test.hand/getState", seen.OperationName);
        Assert.AreEqual(ActivityKind.Server, seen.Kind);
        Assert.AreEqual("00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01", seen.ParentId);
        Assert.AreEqual("c=d", seen.TraceStateString);
        Assert.AreEqual(ActivityStatusCode.Error, seen.Status);
        Assert.AreEqual("1", seen.GetTagItem("rpc.response.status_code"));
        Assert.IsTrue(seen.IsStopped);

        // Without a parent it is a root, also when the sender has an activity of its own.
        using (source.StartActivity("sender")) await service.SendAsync("""{"jsonrpc":"2.0","id":2,"method":"test.hand/getState"}""");
        Assert.IsNull(seen.ParentId);
    }

    [TestMethod]
    public async Task TracingCanBeTurnedOff()
    {
        using var listener = new ActivityListener { ShouldListenTo = source => source.Name is "XenoAtom.JsonRpc" or "Tests", Sample = (ref _) => ActivitySamplingResult.AllData };
        ActivitySource.AddActivityListener(listener);
        using var source = new ActivitySource("Tests");
        var options = new JsonRpcOptions { IsTracingEnabled = false };

        var (connection, peer) = Peer.Connect(options);
        using (source.StartActivity("caller")) _ = connection.GetClient<IHandWritten>().GetStateAsync(default);
        Assert.AreEqual("""{"jsonrpc":"2.0","id":1,"method":"test.hand/getState"}""", peer.Take());

        var seen = new Activity("none");
        (_, peer) = Peer.Connect(options, new HandWrittenService { GetState = _ => { seen = Activity.Current; return Task.FromResult(HandWrittenService.DefaultState); } });
        await peer.SendAsync("""{"jsonrpc":"2.0","id":1,"method":"test.hand/getState","traceparent":"00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01"}""");
        Assert.IsNull(seen);
    }

    [TestMethod]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":"test.hand/other"}""", """{"jsonrpc":"2.0","id":1,"error":{"code":-32601,"message":"Method not found"}}""")]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":"$/cancelRequest","params":{"id":1}}""", """{"jsonrpc":"2.0","id":1,"error":{"code":-32601,"message":"Method not found"}}""")]
    [DataRow("""{"jsonrpc":"2.0","id":1}""", null)]
    [DataRow("""{"jsonrpc":"1.0","id":1,"method":"test.hand/getState"}""", null)]
    [DataRow("""{"jsonrpc":2.0,"id":1,"method":"test.hand/getState"}""", null)]
    [DataRow("""{"id":1,"method":"test.hand/getState"}""", null)]
    [DataRow("""{"jsonrpc":"2.0","id":null,"method":"test.hand/getState"}""", null)]
    [DataRow("""{"jsonrpc":"2.0","id":1.5,"method":"test.hand/getState"}""", null)]
    [DataRow("""{"jsonrpc":"2.0","id":99999999999999999999,"method":"test.hand/getState"}""", null)]
    [DataRow("""{"jsonrpc":"2.0","id":[1],"method":"test.hand/getState"}""", null)]
    [DataRow("""{"jsonrpc":"2.0","id":"\ud800","method":"test.hand/getState"}""", null)]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":7}""", null)]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":"\ud800"}""", null)]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":"test.hand/getState","other":1}""", null)]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":"test.hand/getState","\ud800":1}""", null)]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":"test.hand/getState","method":"test.hand/getState"}""", null)]
    [DataRow("""{"jsonrpc":"2.0","id":1,"i\u0064":2,"method":"test.hand/getState"}""", null)]
    [DataRow("""{"jsonrpc":"2.0","jsonrpc":"2.0","id":1,"method":"test.hand/getState"}""", null)]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":"test.hand/add","params":[1],"params":[2]}""", null)]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":"test.hand/getState","traceparent":"a","traceparent":"a"}""", null)]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":"test.hand/getState","result":1}""", null)]
    [DataRow("""{"jsonrpc":"2.0","id":1,"method":"test.hand/getState","traceparent":1}""", null)]
    [DataRow("""{}""", null)]
    [DataRow("""[]""", null)]
    [DataRow("""7""", null)]
    [DataRow("""null""", null)]
    public async Task WrongCallGetsAnError(string message, string? answer)
    {
        var (connection, peer) = Peer.Connect(service: new HandWrittenService());
        await peer.SendAsync(message);
        Assert.AreEqual(answer ?? """{"jsonrpc":"2.0","id":null,"error":{"code":-32600,"message":"Invalid request"}}""", peer.Take());

        // The connection goes on.
        await peer.SendAsync("""{"jsonrpc":"2.0","id":2,"method":"test.hand/add","params":{"left":1}}""");
        Assert.AreEqual("""{"jsonrpc":"2.0","id":2,"result":2}""", peer.Take());
        Assert.IsFalse(connection.Completion.IsCompleted);
    }

    [TestMethod]
    [DataRow("""{"jsonrpc":"2.0","id":1}""", true)]
    [DataRow("""{"jsonrpc":"2.0","id":1,"error":null}""", true)]
    [DataRow("""[{"jsonrpc":"2.0","id":1}]""", true)]
    [DataRow("""{"jsonrpc":"2.0","id":2}""", false)]
    [DataRow("""{"jsonrpc":"2.0","id":"1"}""", false)]
    [DataRow("""{"jsonrpc":"2.0","id":1,"params":[]}""", false)]
    public async Task AnswerWithoutAResultEndsItsCall(string message, bool isAnswer)
    {
        var (connection, peer) = Peer.Connect();
        var call = connection.GetClient<IHandWritten>().SetTimeAsync(default, default);
        peer.Take();
        await peer.SendAsync(message);
        Assert.AreEqual(isAnswer, call.IsCompleted);
        if (isAnswer) Assert.AreEqual("The answer of test.hand/setTime cannot be read.", (await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, call)).Message);
        else Assert.AreEqual("""{"jsonrpc":"2.0","id":null,"error":{"code":-32600,"message":"Invalid request"}}""", peer.Take());
        Assert.IsEmpty(peer.Received);
        Assert.IsFalse(connection.Completion.IsCompleted);
    }

    [TestMethod]
    [DataRow("""{"left":1,"right":2,"other":3}""", "The parameter 'other' is unknown")]
    [DataRow("""{"left":1,"left":2}""", "The parameter 'left' is there twice")]
    [DataRow("""{"right":1}""", "The parameter 'left' is missing")]
    [DataRow("""[]""", "The parameter 'left' is missing")]
    [DataRow("""[1,2,3]""", "There are too many parameters")]
    [DataRow("""{"left":"1"}""", "The parameter 'left' has a wrong value")]
    [DataRow("""{"left":1,"right":99999999999}""", "The parameter 'right' has a wrong value")]
    [DataRow("""{"left":null}""", "The parameter 'left' has a wrong value")]
    [DataRow("""{"left":1,"right":{}}""", "The parameter 'right' has a wrong value")]
    [DataRow("7", "The parameters are not an object or an array")]
    [DataRow("null", "The parameters are not an object or an array")]
    [DataRow("""{"\ud800":1}""", "A parameter is unknown")]
    public async Task WrongParameterGetsAnError(string parameters, string message)
    {
        var (_, peer) = Peer.Connect(service: new HandWrittenService());
        await peer.SendAsync($$"""{"jsonrpc":"2.0","id":1,"method":"test.hand/add","params":{{parameters}}}""");
        Assert.AreEqual($$$"""{"jsonrpc":"2.0","id":1,"error":{"code":-32602,"message":"{{{message}}}"}}""", peer.Take());
    }

    [TestMethod]
    [DataRow("""{"kind":"Current","query":{"text":"a","other":1},"age":null,"data":""}""", "query")]
    [DataRow("""{"kind":"Current","query":{"text":"a","text":"b"},"age":null,"data":""}""", "query")]
    [DataRow("""{"kind":"Current","query":{"maximum":1},"age":null,"data":""}""", "query")]
    [DataRow("""{"kind":"Current","query":{"text":null},"age":null,"data":""}""", "query")]
    [DataRow("""{"kind":"Current","query":null,"age":null,"data":""}""", "query")]
    [DataRow("""{"kind":"Nothing","query":{"text":"a"},"age":null,"data":""}""", "kind")]
    [DataRow("""{"kind":"Current","query":{"text":"a"},"age":"soon","data":""}""", "age")]
    [DataRow("""{"kind":"Current","query":{"text":"a"},"age":null,"data":"%"}""", "data")]
    [DataRow("""{"kind":"Current","query":{"text":"a"},"age":null,"data":null}""", "data")]
    public async Task WrongObjectIsNeverHalfUnderstood(string parameters, string name)
    {
        var (_, peer) = Peer.Connect(service: new HandWrittenService());
        await peer.SendAsync($$"""{"jsonrpc":"2.0","id":1,"method":"test.hand/find","params":{{parameters}}}""");
        Assert.AreEqual($$$"""{"jsonrpc":"2.0","id":1,"error":{"code":-32602,"message":"The parameter '{{{name}}}' has a wrong value"}}""", peer.Take());
    }

    [TestMethod]
    [DataRow("""{"radius":3}""")]
    [DataRow("""{"$type":"square"}""")]
    [DataRow("null")]
    public async Task ObjectOfAnUnknownTypeIsAWrongParameter(string shape)
    {
        var failures = new List<JsonRpcFailure>();
        var service = new ShapeService();
        var (_, peer) = Peer.Connect(new JsonRpcOptions { OnFailure = failures.Add }, service);
        await peer.SendAsync($$"""{"jsonrpc":"2.0","id":1,"method":"test.shape/draw","params":[{{shape}}]}""");
        Assert.AreEqual("""{"jsonrpc":"2.0","id":1,"error":{"code":-32602,"message":"The parameter 'shape' has a wrong value"}}""", peer.Take());
        Assert.IsEmpty(failures);

        await peer.SendAsync("""{"jsonrpc":"2.0","id":2,"method":"test.shape/draw","params":[{"$type":"circle","radius":3}]}""");
        Assert.AreEqual("""{"jsonrpc":"2.0","id":2,"result":null}""", peer.Take());
        Assert.AreEqual(new Circle(3), service.Shapes.Single());
    }

    [TestMethod]
    [DataRow(""" "result":7 """)]
    [DataRow(""" "result":null """)]
    [DataRow(""" "result":{"now":"2026-12-22T18:00:00+00:00"} """)]
    [DataRow(""" "result":{"now":"x","isSynchronized":true} """)]
    [DataRow(""" "result":{"now":"2026-12-22T18:00:00+00:00","isSynchronized":true},"result":1 """)]
    [DataRow(""" "result":[[[[[[[[[[]]]]]]]]]] """)]
    [DataRow(""" "id":2,"result":{"now":"2026-12-22T18:00:00+00:00","isSynchronized":true} """)]
    [DataRow(""" "error":{"code":5,"message":"a"},"error":{"code":6,"message":"b"} """)]
    public async Task UnreadableAnswerEndsItsCall(string result)
    {
        var (connection, peer) = Peer.Connect(new JsonRpcOptions { MaxDepth = 8 });
        var call = connection.GetClient<IHandWritten>().GetStateAsync(default);
        await peer.SendAsync($$"""{"jsonrpc":"2.0","id":1,{{result}}}""");
        await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, call);
        Assert.IsFalse(connection.Completion.IsCompleted);
    }

    [TestMethod]
    [DataRow("""{"jsonrpc":"2.0","id":5,"result":null}""")]
    [DataRow("""{"jsonrpc":"2.0","id":null,"error":{"code":-32600,"message":"Invalid request"}}""")]
    [DataRow("""{"jsonrpc":"2.0","id":"1","result":null}""")]
    [DataRow("""{"jsonrpc":"2.0","id":{},"result":null}""")]
    [DataRow("""{"jsonrpc":"2.0","result":null}""")]
    [DataRow("""{"jsonrpc":"2.0","method":"$/other","params":{"id":1}}""")]
    [DataRow("""{"jsonrpc":"2.0","method":"$/cancelRequest"}""")]
    [DataRow("""{"jsonrpc":"2.0","method":"$/cancelRequest","params":[1]}""")]
    [DataRow("""{"jsonrpc":"2.0","method":"$/cancelRequest","params":{"id":{}}}""")]
    [DataRow("""{"jsonrpc":"2.0","method":"$/cancelRequest","params":{"id":44}}""")]
    public async Task MessageThatNobodyWaitsForIsIgnored(string message)
    {
        var (connection, peer) = Peer.Connect(service: new HandWrittenService());
        var call = connection.GetClient<IHandWritten>().GetStateAsync(default);
        peer.Take();
        await peer.SendAsync(message);
        Assert.IsEmpty(peer.Received);
        Assert.IsFalse(call.IsCompleted);
        Assert.IsFalse(connection.Completion.IsCompleted);
    }
}
