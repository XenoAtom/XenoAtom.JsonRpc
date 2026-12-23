// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Collections.Concurrent;
using System.Text;
using XenoAtom.JsonRpc.Tests.HandWritten;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>The rules of calls while the connection lives.</summary>
[TestClass]
public sealed class CallTests
{
    [TestMethod]
    public async Task CallsRunOnTheThreadOfTheCaller()
    {
        var threads = new List<int>();
        var pair = new Pair(new HandWrittenService { Add = (left, right, _) => { threads.Add(Environment.CurrentManagedThreadId); return new(left * right); } });

        // The whole call is over when its task is returned.
        var call = pair.Client.AddAsync(6, 7);
        Assert.IsTrue(call.IsCompletedSuccessfully);
        Assert.AreEqual(42, await call);
        Assert.AreEqual(5, await pair.Client.AddAsync(5));
        Assert.HasCount(2, threads);
        Assert.AreEqual(HandWrittenService.DefaultState, await pair.Client.GetStateAsync(default));
        Assert.IsNull(await pair.Client.FindAsync(StateKind.Current, new Query("x"), null, [], default));
    }

    [TestMethod]
    public async Task CallsStartInTheirOrderAndOverlap()
    {
        var started = new List<int>();
        var gates = new List<TaskCompletionSource<int>>();
        var pair = new Pair(new HandWrittenService { Add = (left, _, _) => { started.Add(left); gates.Add(new()); return new(gates[^1].Task); } });

        var calls = Enumerable.Range(0, 5).Select(i => pair.Client.AddAsync(i).AsTask()).ToArray();
        CollectionAssert.AreEqual(new[] { 0, 1, 2, 3, 4 }, started);
        for (var i = 4; i >= 0; i--)
        {
            Assert.IsFalse(calls[i].IsCompleted);
            gates[i].SetResult(i * 10);
            Assert.AreEqual(i * 10, await calls[i].WaitAsync(Expect.Limit));
        }
    }

    [TestMethod]
    public async Task ErrorOfTheServiceReachesTheCaller()
    {
        var pair = new Pair();
        pair.Service.GetState = _ => throw new JsonRpcException(3, "No state", new InvalidOperationException("secret")) { Reference = "r" };
        var exception = await Expect.ErrorAsync(3, pair.Client.GetStateAsync(default));
        Assert.AreEqual("No state", exception.Message);
        Assert.AreEqual("r", exception.Reference);
        Assert.IsNull(exception.InnerException);

        pair.Service.GetState = async _ => { await Task.Yield(); throw new JsonRpcException(4, "Later"); };
        await Expect.ErrorAsync(4, pair.Client.GetStateAsync(default));

        // An error that would be larger than a message keeps its code.
        pair.Service.GetState = _ => throw new JsonRpcException(5, new string('x', 100_000));
        await Expect.ErrorAsync(5, pair.Client.GetStateAsync(default));
    }

    [TestMethod]
    public async Task UnexpectedExceptionStaysInside()
    {
        var failures = new List<JsonRpcFailure>();
        var pair = new Pair(serviceOptions: new JsonRpcOptions { OnFailure = failure => { failures.Add(failure); throw new InvalidOperationException("ignored"); } });
        pair.Service.GetState = _ => throw new InvalidOperationException("secret");
        var exception = await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, pair.Client.GetStateAsync(default));
        Assert.DoesNotContain("secret", exception.ToString());
        Assert.HasCount(1, failures);
        Assert.AreEqual(exception.Reference, failures[0].Reference);
        Assert.AreEqual("secret", failures[0].Exception.Message);
        Assert.AreEqual("test.hand/getState", failures[0].Method!.Name);
        Assert.AreSame(pair.ServiceConnection, failures[0].Connection);

        // A null that is not allowed is found where it is made.
        pair.Service.GetState = _ => Task.FromResult<State>(null!);
        await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, pair.Client.GetStateAsync(default));
        pair.Service.GetState = _ => null!;
        await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, pair.Client.GetStateAsync(default));
        Assert.HasCount(3, failures);
        Assert.HasCount(3, failures.Select(failure => failure.Reference).Distinct().ToArray());

        // An InvalidOperationException of the service is not one of the parameters.
        pair.Service.Add = (_, _, _) => throw new FormatException();
        await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, pair.Client.AddAsync(1).AsTask());
    }

    [TestMethod]
    public async Task ExceptionOfAClientDoesNotPassThroughAService()
    {
        var inner = new Pair(serviceOptions: new JsonRpcOptions { Authorize = _ => false });
        var failures = new List<JsonRpcFailure>();
        var outer = new Pair(new HandWrittenService { SetTime = inner.Client.SetTimeAsync }, new JsonRpcOptions { OnFailure = failures.Add });

        var exception = await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, outer.Client.SetTimeAsync(default, default));
        Assert.IsNull(exception.Permission);
        Assert.AreEqual(JsonRpcErrorCodes.Denied, ((JsonRpcException)failures.Single().Exception).Code);

        // The same for a provider without a connection.
        var client = JsonRpcContract<IHandWritten>.Info.CreateClient(new Provider(() => throw new JsonRpcException(JsonRpcErrorCodes.Denied, "No")));
        outer.Service.SetTime = client.SetTimeAsync;
        await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, outer.Client.SetTimeAsync(default, default));
    }

    [TestMethod]
    public async Task OneWayFailuresAreReported()
    {
        var failures = new List<JsonRpcFailure>();
        var (connection, peer) = Peer.Connect(new JsonRpcOptions { OnFailure = failures.Add }, new HandWrittenService { Log = (_, _, _) => throw new JsonRpcException(1, "x") });
        await peer.SendAsync("""{"jsonrpc":"2.0","method":"test.hand/log","params":["a","b"]}""");
        await peer.SendAsync("""{"jsonrpc":"2.0","method":"test.hand/log","params":[]}""");
        await peer.SendAsync("""{"jsonrpc":"2.0","method":"test.hand/other","params":[]}""");
        Assert.IsEmpty(peer.Received);
        CollectionAssert.AreEqual(new[] { 1, JsonRpcErrorCodes.InvalidParams, JsonRpcErrorCodes.MethodNotFound }, failures.Select(failure => ((JsonRpcException)failure.Exception).Code).ToArray());
        Assert.IsNull(failures[2].Method);
        Assert.IsFalse(connection.Completion.IsCompleted);
    }

    [TestMethod]
    public async Task PermissionIsAskedBeforeTheParametersAreRead()
    {
        var asked = new List<JsonRpcAuthorization>();
        var answer = true;
        var state = new object();
        var called = 0;
        var service = new HandWrittenService { SetTime = (_, _) => { called++; return Task.CompletedTask; } };
        var (connection, peer) = Peer.Connect(new JsonRpcOptions { State = state, Authorize = authorization => { asked.Add(authorization); return answer; } }, service);

        await peer.SendAsync("""{"jsonrpc":"2.0","id":1,"method":"test.hand/getState"}""");
        Assert.IsEmpty(asked);
        await peer.SendAsync("""{"jsonrpc":"2.0","id":2,"method":"test.hand/setTime","params":["2026-12-22T18:00:00Z"]}""");
        Assert.AreEqual(1, called);
        Assert.AreEqual("test.hand/set", asked.Single().Permission);
        Assert.AreEqual("test.hand/setTime", asked[0].Method.Name);
        Assert.AreSame(connection, asked[0].Connection);
        Assert.AreSame(state, asked[0].Connection.State);

        answer = false;
        peer.Received.Clear();
        await peer.SendAsync("""{"jsonrpc":"2.0","id":3,"method":"test.hand/setTime","params":"wrong"}""");
        StringAssert.Contains(peer.Take(), "-32010");

        var failures = 0;
        (_, peer) = Peer.Connect(new JsonRpcOptions { Authorize = _ => throw new InvalidOperationException(), OnFailure = _ => failures++ }, service);
        await peer.SendAsync("""{"jsonrpc":"2.0","id":3,"method":"test.hand/setTime","params":["2026-12-22T18:00:00Z"]}""");
        StringAssert.Contains(peer.Take(), "-32010");
        Assert.AreEqual(1, failures);
        Assert.AreEqual(1, called);
    }

    [TestMethod]
    public async Task CancellationEndsTheCallAtOnce()
    {
        var gate = new TaskCompletionSource<State>();
        var token = default(CancellationToken);
        var pair = new Pair(new HandWrittenService { GetState = cancel => { token = cancel; return gate.Task; } }, new JsonRpcOptions { MaxCalls = 1 });
        using var source = new CancellationTokenSource();

        var call = pair.Client.GetStateAsync(source.Token);
        await source.CancelAsync();
        await Expect.CancelledAsync(call);
        Assert.IsTrue(token.IsCancellationRequested);

        // The method still runs and still counts.
        await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, pair.Client.AddAsync(1).AsTask());
        gate.SetResult(HandWrittenService.DefaultState);
        Assert.AreEqual(2, await pair.Client.AddAsync(1));

        // Never sent.
        var count = 0;
        pair.Service.GetState = _ => { count++; return gate.Task; };
        await Expect.CancelledAsync(pair.Client.GetStateAsync(source.Token));
        Assert.AreEqual(0, count);

        // The token of a call stays usable after its end, and later cancellations do not reach it.
        pair.Service.GetState = cancel => { token = cancel; return gate.Task; };
        using var second = new CancellationTokenSource();
        await pair.Client.GetStateAsync(second.Token);
        await second.CancelAsync();
        Assert.IsFalse(token.IsCancellationRequested);
        using (token.Register(() => { })) { }
        Assert.IsFalse(token.WaitHandle.WaitOne(0));
    }

    [TestMethod]
    public async Task CancellationOfTheServiceIsAnError()
    {
        var pair = new Pair(new HandWrittenService { GetState = async _ => { await Task.Yield(); throw new OperationCanceledException(); } });
        var call = pair.Client.GetStateAsync(default);
        await Expect.ErrorAsync(JsonRpcErrorCodes.Cancelled, call);
        Assert.IsFalse(call.IsCanceled);
    }

    [TestMethod]
    public async Task ResultWinsOverALaterCancellation()
    {
        var (_, peer) = Peer.Connect(service: new HandWrittenService());
        await peer.SendAsync("""{"jsonrpc":"2.0","id":1,"method":"test.hand/add","params":[1]}""");
        await peer.SendAsync("""{"jsonrpc":"2.0","method":"$/cancelRequest","params":{"id":1}}""");
        StringAssert.Contains(peer.Received.Single(), "\"result\":2");

        // Cancelled while its answer is on its way.
        (_, peer) = Peer.Connect(service: new HandWrittenService());
        peer.OnMessage = answer => _ = peer.SendAsync("""{"jsonrpc":"2.0","method":"$/cancelRequest","params":{"id":1}}""");
        await peer.SendAsync("""{"jsonrpc":"2.0","id":1,"method":"test.hand/add","params":[1]}""");
        StringAssert.Contains(peer.Received.Single(), "\"result\":2");
    }

    [TestMethod]
    public async Task ExceptionInACallbackOfTheTokenIsReported()
    {
        var failures = new List<JsonRpcFailure>();
        var service = new HandWrittenService { GetState = cancel => { cancel.Register(() => throw new InvalidOperationException("callback")); return new TaskCompletionSource<State>().Task; } };
        var pair = new Pair(service, new JsonRpcOptions { OnFailure = failures.Add });
        using var source = new CancellationTokenSource();
        var call = pair.Client.GetStateAsync(source.Token);
        await source.CancelAsync();
        await Expect.CancelledAsync(call);
        Assert.IsInstanceOfType<AggregateException>(failures.Single().Exception);
        Assert.AreEqual(2, await pair.Client.AddAsync(1));
    }

    [TestMethod]
    public async Task DeadlineEndsTheCall()
    {
        var time = new ManualTime();
        var token = default(CancellationToken);
        var pair = new Pair(new HandWrittenService { GetState = cancel => { token = cancel; return new TaskCompletionSource<State>().Task; }, Add = (_, _, _) => new(new TaskCompletionSource<int>().Task) }, clientOptions: new JsonRpcOptions { TimeProvider = time });

        var state = pair.Client.GetStateAsync(default);
        time.Advance(TimeSpan.FromSeconds(1));

        // This one has [Deadline(2.5)].
        var add = pair.Client.AddAsync(1).AsTask();
        time.Advance(TimeSpan.FromSeconds(2.4999));
        Assert.IsFalse(add.IsCompleted);
        time.Advance(TimeSpan.FromMilliseconds(1));
        var exception = await Expect.ErrorAsync(JsonRpcErrorCodes.DeadlineExceeded, add);
        Assert.IsTrue(exception.MayHaveRun);
        Assert.IsFalse(token.IsCancellationRequested);

        time.Advance(TimeSpan.FromSeconds(6.4));
        Assert.IsFalse(state.IsCompleted);
        time.Advance(TimeSpan.FromSeconds(0.1));
        await Expect.ErrorAsync(JsonRpcErrorCodes.DeadlineExceeded, state);
        Assert.IsTrue(token.IsCancellationRequested);
    }

    [TestMethod]
    public async Task OneTimerServesAllDeadlines()
    {
        var time = new ManualTime();
        var pair = new Pair(clientOptions: new JsonRpcOptions { TimeProvider = time });
        await pair.Client.GetStateAsync(default);
        var count = time.ChangeCount;
        for (var i = 0; i < 100; i++) await pair.Client.GetStateAsync(default);
        Assert.AreEqual(count, time.ChangeCount);

        // It stops when no call is open.
        time.Advance(TimeSpan.FromSeconds(10));
        time.Advance(TimeSpan.FromSeconds(10));
        Assert.AreEqual(count, time.ChangeCount);

        var open = new Pair(new HandWrittenService { GetState = _ => new TaskCompletionSource<State>().Task }, clientOptions: new JsonRpcOptions { TimeProvider = time, Deadline = Timeout.InfiniteTimeSpan }).Client.GetStateAsync(default);
        time.Advance(TimeSpan.FromDays(1000));
        Assert.IsFalse(open.IsCompleted);
    }

    [TestMethod]
    public async Task RealTimerEndsACall()
    {
        var pair = new Pair(new HandWrittenService { GetState = _ => new TaskCompletionSource<State>().Task }, clientOptions: new JsonRpcOptions { Deadline = TimeSpan.FromMilliseconds(30) });
        await Expect.ErrorAsync(JsonRpcErrorCodes.DeadlineExceeded, pair.Client.GetStateAsync(default));
    }

    [TestMethod]
    public async Task DeadlineOfACallThatWasNeverSentTellsSo()
    {
        var time = new ManualTime();
        var (connection, peer) = Peer.Connect(new JsonRpcOptions { TimeProvider = time }, isStarted: false);
        var client = connection.GetClient<IHandWritten>();
        var call = client.GetStateAsync(default);
        var log = client.LogAsync("a", null, default).AsTask();
        time.Advance(TimeSpan.FromSeconds(10));
        Assert.IsFalse((await Expect.ErrorAsync(JsonRpcErrorCodes.DeadlineExceeded, call)).MayHaveRun);
        await Expect.ErrorAsync(JsonRpcErrorCodes.DeadlineExceeded, log);

        var next = client.LogAsync("b", null, default);
        connection.Start();
        await next;
        Assert.AreEqual("""{"jsonrpc":"2.0","method":"test.hand/log","params":{"message":"b","category":null}}""", peer.Received.Single());
    }

    [TestMethod]
    public async Task CallsBeforeTheStartWait()
    {
        var (connection, peer) = Peer.Connect(isStarted: false);
        var client = connection.GetClient<IHandWritten>();
        using var source = new CancellationTokenSource();
        var first = client.GetStateAsync(default);
        var cancelled = client.GetStateAsync(source.Token);
        var third = client.AddAsync(1).AsTask();
        await source.CancelAsync();
        await Expect.CancelledAsync(cancelled);
        Assert.IsEmpty(peer.Received);

        connection.Start();
        StringAssert.Contains(peer.Take(), "\"id\":1,");
        StringAssert.Contains(peer.Take(), "\"id\":3,");
        Assert.IsEmpty(peer.Received);
        await peer.SendAsync("""{"jsonrpc":"2.0","id":3,"result":4}""");
        Assert.AreEqual(4, await third);
        Assert.IsFalse(first.IsCompleted);
        Assert.ThrowsExactly<InvalidOperationException>(connection.Start);
        Assert.ThrowsExactly<InvalidOperationException>(() => connection.Serve<IHandWritten>(new HandWrittenService()));
    }

    [TestMethod]
    public void ServeTakesAContractOnce()
    {
        var connection = new JsonRpcConnection(JsonRpcMemoryTransport.CreatePair().One);
        connection.Serve<IHandWritten>(new HandWrittenService());
        Assert.ThrowsExactly<InvalidOperationException>(() => connection.Serve<IHandWritten>(new HandWrittenService()));
        Assert.ThrowsExactly<InvalidOperationException>(() => connection.Serve(new object()));
        Assert.ThrowsExactly<ArgumentNullException>(() => connection.Serve<IHandWritten>(null!));
    }

    [TestMethod]
    public async Task ContractsOfAListAreServed()
    {
        var (one, two) = JsonRpcMemoryTransport.CreatePair();
        var service = new JsonRpcConnection(one);
        foreach (var (contract, fake) in new (JsonRpcContractInfo, object)[] { (JsonRpcContract<IHandWritten>.Info, new HandWrittenService()), (JsonRpcContract<IStreams>.Info, new StreamService()) })
        {
            Assert.ThrowsExactly<ArgumentException>(() => service.Serve(contract, "no service"));
            service.Serve(contract, fake);
            Assert.ThrowsExactly<InvalidOperationException>(() => service.Serve(contract, fake));
        }
        Assert.ThrowsExactly<ArgumentNullException>(() => service.Serve(null!, new HandWrittenService()));
        Assert.ThrowsExactly<ArgumentNullException>(() => service.Serve(JsonRpcContract<IHandWritten>.Info, null!));
        service.Start();
        var client = new JsonRpcConnection(two);
        client.Start();
        Assert.AreEqual(3, await client.GetClient<IHandWritten>().AddAsync(1, 2));
        await client.GetClient<IStreams>().PingAsync(default);
    }

    [TestMethod]
    public async Task IdInUseIsAnError()
    {
        var gate = new TaskCompletionSource<State>();
        var (_, peer) = Peer.Connect(service: new HandWrittenService { GetState = _ => gate.Task });
        await peer.SendAsync("""{"jsonrpc":"2.0","id":1,"method":"test.hand/getState"}""");
        await peer.SendAsync("""{"jsonrpc":"2.0","id":1,"method":"test.hand/add","params":[1]}""");
        Assert.AreEqual("""{"jsonrpc":"2.0","id":null,"error":{"code":-32600,"message":"The id is in use"}}""", peer.Take());
        await peer.SendAsync("""{"jsonrpc":"2.0","id":"1","method":"test.hand/add","params":[1]}""");
        StringAssert.Contains(peer.Take(), "\"id\":\"1\",\"result\":2");
        gate.SetResult(HandWrittenService.DefaultState);
        StringAssert.Contains(peer.Take(), "\"id\":1,\"result\":{");
        await peer.SendAsync("""{"jsonrpc":"2.0","id":1,"method":"test.hand/add","params":[1]}""");
        StringAssert.Contains(peer.Take(), "\"id\":1,\"result\":2");
    }

    [TestMethod]
    public async Task MaxCallsLimitsBothSides()
    {
        var gate = new TaskCompletionSource<State>();
        var pair = new Pair(new HandWrittenService { GetState = _ => gate.Task }, clientOptions: new JsonRpcOptions { MaxCalls = 2 });
        var first = pair.Client.GetStateAsync(default);
        var second = pair.Client.GetStateAsync(default);
        await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, pair.Client.GetStateAsync(default));
        await pair.Client.LogAsync("one-way calls do not count", null, default);
        gate.SetResult(HandWrittenService.DefaultState);
        await Task.WhenAll(first, second);
        await pair.Client.GetStateAsync(default);

        gate = new TaskCompletionSource<State>();
        pair = new Pair(new HandWrittenService { GetState = _ => gate.Task }, new JsonRpcOptions { MaxCalls = 2 });
        _ = pair.Client.GetStateAsync(default);
        _ = pair.Client.GetStateAsync(default);
        await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, pair.Client.GetStateAsync(default));
    }

    [TestMethod]
    public async Task MaxMessageBytesLimitsCallAndResult()
    {
        const int Limit = 1024;
        var options = new JsonRpcOptions { MaxMessageBytes = Limit };
        var (connection, peer) = Peer.Connect(options);
        var client = connection.GetClient<IHandWritten>();
        var rest = """{"jsonrpc":"2.0","method":"test.hand/log","params":{"message":"","category":null}}""".Length;
        await client.LogAsync(new string('a', Limit - rest), null, default);
        Assert.AreEqual(Limit, peer.Take().Length);
        Assert.IsFalse((await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, client.LogAsync(new string('a', Limit - rest + 1), null, default).AsTask())).MayHaveRun);
        Assert.IsEmpty(peer.Received);

        var pair = new Pair(serviceOptions: options);
        Assert.AreEqual(2, await pair.Client.AddAsync(1));
        var (other, second) = Peer.Connect(options, new LargeService());
        await second.SendAsync("""{"jsonrpc":"2.0","id":1,"method":"test.large/get","params":{"size":5000}}""");
        StringAssert.Contains(second.Take(), "\"id\":1,\"error\":{\"code\":-32013");
        await second.SendAsync("""{"jsonrpc":"2.0","id":2,"method":"test.large/get","params":{"size":5}}""");
        Assert.AreEqual("""{"jsonrpc":"2.0","id":2,"result":"xxxxx"}""", second.Take());
        Assert.IsFalse(other.Completion.IsCompleted);
    }

    [TestMethod]
    public async Task MaxQueuedBytesLimitsCalls()
    {
        var (connection, _) = Peer.Connect(new JsonRpcOptions { MaxQueuedBytes = 1024 }, isStarted: false);
        var client = connection.GetClient<IHandWritten>();
        var text = new string('a', 400);
        var first = client.LogAsync(text, null, default);
        var second = client.LogAsync(text, null, default);
        await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, client.LogAsync(text, null, default).AsTask());
        connection.Start();
        await first;
        await second;
        await client.LogAsync(text, null, default);
    }

    [TestMethod]
    public async Task ReadingPausesWhileAnswersWait()
    {
        var time = new ManualTime();
        var (connection, peer) = Peer.Connect(new JsonRpcOptions { MaxQueuedBytes = 1024, TimeProvider = time }, new HandWrittenService(), isReading: false);
        var sent = Enumerable.Range(1, 100).Select(id => peer.SendAsync($$"""{"jsonrpc":"2.0","id":{{id}},"method":"test.hand/getState"}""")).TakeWhile(send => send.IsCompleted).Count();
        Assert.IsLessThan(30, sent);
        time.Advance(TimeSpan.FromSeconds(9));
        Assert.IsFalse(connection.Closed.IsCancellationRequested);

        // The other side reads again.
        peer.Read();
        await WaitUntilAsync(() => peer.Received.Count >= sent);
        await WaitUntilAsync(() => peer.SendAsync("""{"jsonrpc":"2.0","method":"$/other"}""").IsCompleted);
        time.Advance(TimeSpan.FromSeconds(100));
        Assert.IsFalse(connection.Closed.IsCancellationRequested);
    }

    [TestMethod]
    public async Task PauseThatNeverEndsClosesTheConnection()
    {
        var time = new ManualTime();
        var (connection, peer) = Peer.Connect(new JsonRpcOptions { MaxQueuedBytes = 1024, TimeProvider = time }, new HandWrittenService(), isReading: false);
        _ = Enumerable.Range(1, 100).Select(id => peer.SendAsync($$"""{"jsonrpc":"2.0","id":{{id}},"method":"test.hand/getState"}""")).TakeWhile(send => send.IsCompleted).Count();
        time.Advance(TimeSpan.FromSeconds(10));
        Assert.IsTrue(connection.Closed.IsCancellationRequested);
        time.Advance(TimeSpan.FromSeconds(1));
        await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, connection.Completion);
    }

    [TestMethod]
    public async Task CurrentIsTheConnectionOfTheCaller()
    {
        JsonRpcConnection? first = null, second = null;
        var pair = new Pair();
        pair.Service.GetState = async _ => { first = JsonRpcConnection.Current; await Task.Yield(); second = JsonRpcConnection.Current; return HandWrittenService.DefaultState; };
        Assert.IsNull(JsonRpcConnection.Current);
        await pair.Client.GetStateAsync(default);
        Assert.AreSame(pair.ServiceConnection, first);
        Assert.AreSame(pair.ServiceConnection, second);
        Assert.IsNull(JsonRpcConnection.Current);
    }

    [TestMethod]
    public async Task ServiceCanCallItsCaller()
    {
        var (one, two) = JsonRpcMemoryTransport.CreatePair();
        var client = new JsonRpcConnection(two);
        client.Serve<IHandWritten>(new HandWrittenService { Add = (left, right, _) => new(left + right) });
        client.Start();
        var service = new JsonRpcConnection(one);
        service.Serve<IHandWritten>(new HandWrittenService { Add = async (left, right, _) => 100 * await JsonRpcConnection.Current!.GetClient<IHandWritten>().AddAsync(left, right) });
        service.Start();
        for (var i = 0; i < 10; i++) Assert.AreEqual(100 * (i + 2), await client.GetClient<IHandWritten>().AddAsync(i, 2).AsTask().WaitAsync(Expect.Limit));
    }

    [TestMethod]
    public async Task MethodsStartOnTheContext()
    {
        using var context = new QueueContext();
        var threads = new ConcurrentQueue<int>();
        JsonRpcConnection? current = null;
        var started = new ConcurrentQueue<int>();
        var pair = new Pair(serviceOptions: new JsonRpcOptions { Context = context });
        pair.Service.Add = async (left, _, _) =>
        {
            started.Enqueue(left);
            threads.Enqueue(Environment.CurrentManagedThreadId);
            current = JsonRpcConnection.Current;
            await Task.Yield();
            threads.Enqueue(Environment.CurrentManagedThreadId);
            return left;
        };
        var calls = Enumerable.Range(0, 20).Select(i => pair.Client.AddAsync(i).AsTask()).ToArray();
        CollectionAssert.AreEqual(Enumerable.Range(0, 20).ToArray(), await Task.WhenAll(calls).WaitAsync(Expect.Limit));
        CollectionAssert.AreEqual(Enumerable.Range(0, 20).ToArray(), started);
        Assert.HasCount(40, threads);
        Assert.IsTrue(threads.All(thread => thread == context.ThreadId));
        Assert.AreSame(pair.ServiceConnection, current);

        // Without a detour when the code already runs there.
        pair.Service.Add = (left, _, _) => new(Environment.CurrentManagedThreadId);
        var posts = context.PostCount;
        var isCompleted = false;
        Assert.AreEqual(context.ThreadId, await context.RunAsync(() =>
        {
            var call = pair.Client.AddAsync(1);
            isCompleted = call.IsCompleted;
            return call.AsTask();
        }).WaitAsync(Expect.Limit));
        Assert.IsTrue(isCompleted);
        Assert.AreEqual(posts, context.PostCount);
    }

    [TestMethod]
    public async Task AnswersAreWrittenOnTheContext()
    {
        using var context = new QueueContext();
        var sent = new ConcurrentQueue<(string Json, int Thread)>();
        var order = new ConcurrentQueue<string>();
        var transport = new TestTransport(message =>
        {
            sent.Enqueue((Encoding.UTF8.GetString(message.Json.Span), Environment.CurrentManagedThreadId));
            order.Enqueue("answer");
            return default;
        });
        var service = new HandWrittenService();
        var connection = new JsonRpcConnection(transport, new JsonRpcOptions { Context = context });
        connection.Serve<IHandWritten>(service);
        connection.Start();

        const string add = """{"jsonrpc":"2.0","id":1,"method":"test.hand/add","params":[1,2]}""";
        const string setTime = """{"jsonrpc":"2.0","id":1,"method":"test.hand/setTime","params":["2026-12-22T18:00:00Z"]}""";
        foreach (var isElsewhere in new[] { false, true })
        {
            // On the context, or a task that another thread ends.
            Func<Task> wait = isElsewhere ? static () => Task.Run(static () => Thread.Sleep(1)) : static async () => await Task.Yield();
            service.Add = async (left, right, _) => { await wait().ConfigureAwait(!isElsewhere); return left + right; };
            StringAssert.Contains(await CallAsync(add), "\"result\":3");
            service.Add = async (_, _, _) => { await wait().ConfigureAwait(!isElsewhere); throw new JsonRpcException(5, "No"); };
            StringAssert.Contains(await CallAsync(add), "\"code\":5");
            service.SetTime = (_, _) => wait();
            StringAssert.Contains(await CallAsync(setTime), "\"result\":null");
        }

        // So the answer leaves before anything that the method posts as its last act, for example the end of the process.
        order.Clear();
        service.SetTime = async (_, _) =>
        {
            await Task.Yield();
            context.Post(_ => order.Enqueue("posted"), null);
        };
        await CallAsync(setTime);
        await WaitUntilAsync(() => order.Count == 2);
        CollectionAssert.AreEqual(new[] { "answer", "posted" }, order);
        await connection.CloseAsync();

        async Task<string> CallAsync(string json)
        {
            transport.Deliver(json);
            await WaitUntilAsync(() => !sent.IsEmpty);
            Assert.IsTrue(sent.TryDequeue(out var answer));
            Assert.AreEqual(context.ThreadId, answer.Thread, answer.Json);
            return answer.Json;
        }
    }

    [TestMethod]
    public async Task DeadContextDoesNotKeepTheConnection()
    {
        var pair = new Pair(serviceOptions: new JsonRpcOptions { Context = new DeadContext() });
        var call = pair.Client.GetStateAsync(default);
        await pair.ServiceConnection.CloseAsync().AsTask().WaitAsync(Expect.Limit);
        await pair.ServiceConnection.Completion.WaitAsync(Expect.Limit);
        Assert.IsFalse((await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, call)).MayHaveRun);
    }

    /// <summary>The caller gets one post in its context, and that at once: a detour over the pool would wake up a thread for nothing.</summary>
    [TestMethod]
    [DataRow("result")]
    [DataRow("error")]
    [DataRow("cancellation")]
    public async Task CallerGoesOnInItsContextWithoutADetour(string end)
    {
        using var source = new CancellationTokenSource();
        var (connection, peer) = Peer.Connect();
        var client = connection.GetClient<IHandWritten>();
        var context = new ManualContext();
        Task<string>[] calls;
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            calls = [CallAsync(async () => await client.SetTimeAsync(default, source.Token)), CallAsync(async () => await client.AddAsync(1, 2, source.Token)), CallAsync(async () => await client.GetStateAsync(source.Token))];
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
        Assert.IsEmpty(context.Posts);

        for (var i = 0; i < calls.Length; i++)
        {
            if (end == "cancellation") source.Cancel();
            else await peer.SendAsync(end == "error" ? $$$"""{"jsonrpc":"2.0","id":{{{i + 1}}},"error":{"code":5,"message":"a"}}""" : $$$"""{"jsonrpc":"2.0","id":{{{i + 1}}},"result":{{{(i == 0 ? "null" : i == 1 ? "3" : """{"now":"2026-12-22T18:00:00Z","isSynchronized":true}""")}}}}""");
            Assert.HasCount(end == "cancellation" ? 3 : i + 1, context.Posts);
        }
        Assert.IsTrue(calls.All(static call => !call.IsCompleted));
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            foreach (var post in context.Posts.ToArray()) post();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
        foreach (var call in calls) Assert.AreEqual(end, await call.WaitAsync(Expect.Limit));

        static async Task<string> CallAsync(Func<Task> call)
        {
            try
            {
                await call();
                return "result";
            }
            catch (Exception exception)
            {
                return exception is JsonRpcException { Code: 5 } ? "error" : exception is OperationCanceledException ? "cancellation" : exception.ToString();
            }
        }
    }

    /// <summary>A caller that blocks its thread would stop the reading of the connection.</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task CallerNeverGoesOnInsideOfTheReadLoop(bool hasContext, bool isConfigured)
    {
        var (connection, peer) = Peer.Connect();
        var client = connection.GetClient<IHandWritten>();
        var reader = 0;
        for (var i = 1; i <= 100; i++)
        {
            Task<int> call;
            var previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(hasContext ? new ManualContext() : null);
            try
            {
                call = CallAsync();
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }

            // The connection reads the answer on this thread.
            Volatile.Write(ref reader, Environment.CurrentManagedThreadId);
            _ = peer.SendAsync($$$"""{"jsonrpc":"2.0","id":{{{i}}},"result":null}""");
            Volatile.Write(ref reader, 0);
            Assert.AreEqual(0, await call.WaitAsync(Expect.Limit));
        }

        // Gets the thread of the read loop when the caller goes on there.
        async Task<int> CallAsync()
        {
            if (isConfigured) await client.SetTimeAsync(default, default).ConfigureAwait(false);
            else await client.SetTimeAsync(default, default);
            return Volatile.Read(ref reader) == Environment.CurrentManagedThreadId ? Environment.CurrentManagedThreadId : 0;
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var limit = new CancellationTokenSource(Expect.Limit);
        while (!condition()) await Task.Delay(1, limit.Token);
    }

    /// <summary>Keeps what is posted. The test runs it.</summary>
    private sealed class ManualContext : SynchronizationContext
    {
        public ConcurrentQueue<Action> Posts { get; } = new();

        public override void Post(SendOrPostCallback callback, object? state) => Posts.Enqueue(() => callback(state));
    }

    private sealed class DeadContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state)
        {
        }
    }
}
