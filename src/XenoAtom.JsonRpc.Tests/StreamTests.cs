// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Collections.Concurrent;
using System.Diagnostics;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>Streams: their messages as text in both directions, then their rules.</summary>
[TestClass]
public sealed class StreamTests
{
    private const string CountCall = """{"jsonrpc":"2.0","id":9,"method":"test.stream/count","params":{"count":3}}""";

    [TestMethod]
    public async Task ServiceWritesValuesThatAreThereAtOnce()
    {
        var (_, peer) = Peer.Connect(service: new StreamService());
        await peer.SendAsync(CountCall);
        Assert.AreEqual("""{"jsonrpc":"2.0","id":9,"result":{"values":[1,2,3]}}""", peer.Take());
        await peer.SendAsync("""{"jsonrpc":"2.0","id":"a","method":"test.stream/count","params":[0]}""");
        Assert.AreEqual("""{"jsonrpc":"2.0","id":"a","result":{"values":[]}}""", peer.Take());
    }

    [TestMethod]
    public async Task ServiceWritesLaterValues()
    {
        var stream = new TestStream<int>();
        var (_, peer) = Peer.Connect(service: new StreamService { Watch = _ => stream });
        await peer.SendAsync("""{"jsonrpc":"2.0","id":9,"method":"test.stream/watch"}""");
        Assert.AreEqual("""{"jsonrpc":"2.0","id":9,"result":{"token":1,"values":[]}}""", peer.Take());

        // The first value is already asked for, the others are not.
        stream.Send(1);
        stream.Send(2);
        Assert.AreEqual(1, stream.MoveCount);
        await peer.SendAsync("""{"jsonrpc":"2.0","id":10,"method":"$/enumerator/next","params":{"token":1}}""");
        Assert.AreEqual("""{"jsonrpc":"2.0","id":10,"result":{"values":[1,2],"finished":false}}""", peer.Take());

        // By position, and it waits.
        await peer.SendAsync("""{"jsonrpc":"2.0","id":11,"method":"$/enumerator/next","params":[1]}""");
        Assert.IsEmpty(peer.Received);
        stream.Send(3);
        Assert.AreEqual("""{"jsonrpc":"2.0","id":11,"result":{"values":[3],"finished":false}}""", peer.Take());

        stream.Send(4);
        stream.Finish();
        Assert.AreEqual(0, stream.DisposeCount);
        await peer.SendAsync("""{"jsonrpc":"2.0","id":12,"method":"$/enumerator/next","params":{"token":1}}""");
        Assert.AreEqual("""{"jsonrpc":"2.0","id":12,"result":{"values":[4],"finished":true}}""", peer.Take());
        AssertDisposed(stream);

        await peer.SendAsync("""{"jsonrpc":"2.0","id":13,"method":"$/enumerator/next","params":{"token":1}}""");
        Assert.AreEqual("""{"jsonrpc":"2.0","id":13,"error":{"code":-32001,"message":"Unknown stream"}}""", peer.Take());
    }

    [TestMethod]
    public async Task ServiceEndsAWaitingCallWithoutAValue()
    {
        var stream = new TestStream<int>();
        var (_, peer) = await OpenAsync(stream);
        await peer.SendAsync(Next(10));
        stream.Finish();
        Assert.AreEqual("""{"jsonrpc":"2.0","id":10,"result":{"values":[],"finished":true}}""", peer.Take());
        AssertDisposed(stream);
    }

    [TestMethod]
    [DataRow("""{"jsonrpc":"2.0","method":"$/enumerator/abort","params":{"token":1}}""", false)]
    [DataRow("""{"jsonrpc":"2.0","method":"$\/enumerator\/abort","params":[1]}""", false)]
    [DataRow("""{"jsonrpc":"2.0","id":11,"method":"$/enumerator/abort","params":[1]}""", true)]
    public async Task ServiceStopsAStream(string abort, bool hasAnswer)
    {
        var stream = new TestStream<int>();
        var (_, peer) = await OpenAsync(stream);
        await peer.SendAsync(abort);
        AssertDisposed(stream);
        Assert.IsTrue(stream.Token.IsCancellationRequested);
        if (hasAnswer) Assert.AreEqual("""{"jsonrpc":"2.0","id":11,"result":null}""", peer.Take());

        // Once more: it can have ended while the message was on its way.
        await peer.SendAsync(abort);
        if (hasAnswer) Assert.AreEqual("""{"jsonrpc":"2.0","id":11,"result":null}""", peer.Take());
        Assert.IsEmpty(peer.Received);
    }

    [TestMethod]
    public async Task ClientWritesItsCalls()
    {
        var (connection, peer) = Peer.Connect();
        var stream = connection.GetClient<IStreams>().CountAsync(3, default);
        await using var values = stream.GetAsyncEnumerator();

        // Nothing is sent before the first value is asked for.
        Assert.IsEmpty(peer.Received);
        var move = values.MoveNextAsync();
        Assert.AreEqual("""{"jsonrpc":"2.0","id":1,"method":"test.stream/count","params":{"count":3}}""", peer.Take());
        await peer.SendAsync("""{"jsonrpc":"2.0","id":1,"result":{"token":7,"values":[1,2]}}""");
        Assert.IsTrue(await move);
        Assert.AreEqual(1, values.Current);
        Assert.IsTrue(await values.MoveNextAsync());
        Assert.AreEqual(2, values.Current);
        Assert.IsEmpty(peer.Received);

        move = values.MoveNextAsync();
        Assert.AreEqual("""{"jsonrpc":"2.0","id":2,"method":"$/enumerator/next","params":{"token":7}}""", peer.Take());
        await peer.SendAsync("""{"jsonrpc":"2.0","id":2,"result":{"values":[3],"finished":false}}""");
        Assert.IsTrue(await move);
        Assert.AreEqual(3, values.Current);

        await values.DisposeAsync();
        Assert.AreEqual("""{"jsonrpc":"2.0","method":"$/enumerator/abort","params":{"token":7}}""", peer.Take());
        await values.DisposeAsync();
        Assert.IsFalse(await values.MoveNextAsync());
        Assert.IsEmpty(peer.Received);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ClientTracesStreamCalls(bool hasParameters)
    {
        var (connection, peer) = Peer.Connect();
        await using var lifetime = connection;
        using var activity = new Activity("stream caller").SetIdFormat(ActivityIdFormat.W3C).Start();
        peer.OnMessage = message => _ = peer.SendAsync("""{"jsonrpc":"2.0","id":1,"result":{"values":[1]}}""");
        var client = connection.GetClient<IStreams>();
        await using var values = (hasParameters ? client.CountAsync(1, default) : client.WatchAsync(default)).GetAsyncEnumerator();

        Assert.IsTrue(await values.MoveNextAsync().AsTask().WaitAsync(Expect.Limit));
        Assert.AreEqual(1, values.Current);
        var call = hasParameters ? "\"method\":\"test.stream/count\",\"params\":{\"count\":1}" : "\"method\":\"test.stream/watch\"";
        Assert.AreEqual($$"""{"jsonrpc":"2.0","id":1,{{call}},"traceparent":"{{activity.Id}}"}""", peer.Take());
        Assert.IsFalse(await values.MoveNextAsync());
    }

    [TestMethod]
    [DataRow("""{}""", "")]
    [DataRow("""{"values":null,"token":null}""", "")]
    [DataRow("""{"values":[1,2],"other":[{"token":1}]}""", "1 2")]
    [DataRow("""{"token":1,"values":[1,2],"finished":true}""", "1 2")]
    [DataRow("""{"finished":true,"token":1}""", "")]
    public async Task ClientReadsACompleteStream(string result, string expected)
    {
        var (connection, peer) = Peer.Connect();
        peer.OnMessage = message => _ = peer.SendAsync($$"""{"jsonrpc":"2.0","id":1,"result":{{result}}}""");
        Assert.AreEqual(expected, await ReadAsync(connection.GetClient<IStreams>().CountAsync(1, default)).WaitAsync(Expect.Limit));
        Assert.HasCount(1, peer.Received);
    }

    [TestMethod]
    [DataRow("\"enum-handle\"")]
    [DataRow("""{"a":[1, 2]}""")]
    [DataRow("0")]
    public async Task ClientKeepsTheTokenOfAnotherLibrary(string token)
    {
        var (connection, peer) = Peer.Connect();
        var id = 0;
        peer.OnMessage = message =>
        {
            id++;
            if (id > 1) StringAssert.Contains(message, $$$"""{"token":{{{token}}}}""");
            _ = peer.SendAsync(id switch
            {
                1 => $$$"""{"jsonrpc":"2.0","id":1,"result":{"token":{{{token}}}}}""",
                2 => """{"jsonrpc":"2.0","id":2,"result":{"values":[5]}}""",
                _ => """{"jsonrpc":"2.0","id":3,"result":{"finished":true,"values":[6]}}""",
            });
        };
        Assert.AreEqual("5 6", await ReadAsync(connection.GetClient<IStreams>().CountAsync(1, default)));
        Assert.HasCount(3, peer.Received);
    }

    [TestMethod]
    [DataRow("""null""", false)]
    [DataRow("""[1]""", false)]
    [DataRow("""{"now":1}""", false)]
    [DataRow("""{"token":7,"values":5}""", true)]
    [DataRow("""{"token":7,"values":[1,"a"]}""", true)]
    [DataRow("""{"values":[1,null],"token":7}""", true)]
    public async Task UnreadableFirstAnswerStopsTheStream(string result, bool isOpen)
    {
        var (connection, peer) = Peer.Connect();
        await using var values = connection.GetClient<IStreams>().CountAsync(1, default).GetAsyncEnumerator();
        var move = values.MoveNextAsync().AsTask();
        peer.Take();
        await peer.SendAsync($$"""{"jsonrpc":"2.0","id":1,"result":{{result}}}""");
        await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, move);
        if (isOpen) Assert.AreEqual("""{"jsonrpc":"2.0","method":"$/enumerator/abort","params":{"token":7}}""", peer.Take());
        Assert.IsEmpty(peer.Received);
        Assert.IsFalse(await values.MoveNextAsync());
    }

    [TestMethod]
    public async Task FirstAnswerThatIsTooDeepStopsTheStream()
    {
        var (connection, peer) = Peer.Connect(new JsonRpcOptions { MaxDepth = 8 });
        var move = connection.GetClient<IStreams>().CountAsync(1, default).GetAsyncEnumerator().MoveNextAsync().AsTask();
        peer.Take();
        await peer.SendAsync("""{"jsonrpc":"2.0","id":1,"result":{"values":[[[[[[[[[1]]]]]]]]],"token":7}}""");
        await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, move);
        StringAssert.Contains(peer.Take(), """abort","params":{"token":7}""");
    }

    [TestMethod]
    [DataRow("""{"values":[]}""")]
    [DataRow("""{}""")]
    [DataRow("""{"values":["a"],"finished":false}""")]
    [DataRow("""{"values":[1],"finished":0}""")]
    public async Task UnreadableNextAnswerStopsTheStream(string result)
    {
        var (connection, peer) = Peer.Connect();
        await using var values = connection.GetClient<IStreams>().CountAsync(1, default).GetAsyncEnumerator();
        var move = values.MoveNextAsync().AsTask();
        await peer.SendAsync("""{"jsonrpc":"2.0","id":1,"result":{"token":7}}""");
        await WaitUntilAsync(() => peer.Received.Count == 2);
        await peer.SendAsync($$"""{"jsonrpc":"2.0","id":2,"result":{{result}}}""");
        await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, move);
        await WaitUntilAsync(() => peer.Received.Count == 3);
        StringAssert.Contains(peer.Received.Last(), "$/enumerator/abort");
    }

    [TestMethod]
    public async Task ValuesAreOnlyProducedWhenTheyAreAskedFor()
    {
        var stream = new TestStream<int>();
        for (var i = 0; i < 200; i++) stream.Send(i);
        stream.Finish();
        var pair = new StreamPair(new StreamService { Watch = _ => stream });
        await using var values = pair.Client.WatchAsync(default).GetAsyncEnumerator();
        Assert.AreEqual(0, stream.MoveCount);
        for (var i = 0; i < 200; i++)
        {
            Assert.IsTrue(await values.MoveNextAsync());
            Assert.AreEqual(i, values.Current);

            // 64 values per answer, and nothing beyond it.
            Assert.AreEqual(Math.Min(((i / 64) + 1) * 64, 201), stream.MoveCount);
        }
        Assert.IsFalse(await values.MoveNextAsync());
        AssertDisposed(stream);
    }

    [TestMethod]
    public async Task AnswerHoldsAtMost32Kilobytes()
    {
        var stream = new TestStream<string>();
        for (var i = 0; i < 7; i++) stream.Send(new string((char)('a' + i), 10_000));
        stream.Send(new string('x', 50_000));
        stream.Send("y");
        stream.Finish();
        var (_, peer) = Peer.Connect(service: new StreamService { Texts = _ => stream });
        await peer.SendAsync("""{"jsonrpc":"2.0","id":1,"method":"test.stream/texts"}""");
        var counts = new List<int> { CountTexts(peer.Take()) };
        for (var id = 2; stream.DisposeCount == 0; id++)
        {
            await peer.SendAsync(Next(id));
            counts.Add(CountTexts(peer.Take()));
        }

        // The large value is alone, and no value is lost.
        CollectionAssert.AreEqual(new[] { 3, 3, 1, 1, 1 }, counts);

        static int CountTexts(string answer) => answer.Split("\"").Count(part => part.Length > 5_000 || part == "y");
    }

    [TestMethod]
    [DataRow(64, 1)]
    [DataRow(128, 1)]
    [DataRow(1, 40_000)]
    public async Task ServiceWaitsAfterAFullAnswer(int count, int length)
    {
        var stream = new TestStream<string>();
        for (var i = 0; i < count; i++) stream.Send(new string('x', length));
        var (_, peer) = Peer.Connect(service: new StreamService { Texts = _ => stream });
        await peer.SendAsync("""{"jsonrpc":"2.0","id":1,"method":"test.stream/texts"}""");
        var id = 2;
        for (; stream.MoveCount < count; id++) await peer.SendAsync(Next(id));
        peer.Received.Clear();

        // The last answer was full, so the next value was not asked for. An answer without a value would be an error.
        await peer.SendAsync(Next(id));
        Assert.AreEqual(count + 1, stream.MoveCount);
        Assert.IsEmpty(peer.Received);
        stream.Send("y");
        Assert.AreEqual($$$"""{"jsonrpc":"2.0","id":{{{id}}},"result":{"values":["y"],"finished":false}}""", peer.Take());
    }

    [TestMethod]
    public async Task ValuesArriveInOrderWithRandomPausesAndSizes()
    {
        for (var seed = 0; seed < 200; seed++)
        {
            var random = new Random(seed);
            var pauses = random.Next(3) switch { 0 => 2, 1 => 64, _ => 200 };
            var expected = Enumerable.Range(0, random.Next(400)).Select(i => new string((char)('a' + (i % 26)), random.Next(50) == 0 ? random.Next(60_000) : random.Next(20))).ToArray();
            var pair = new StreamPair(new StreamService { Texts = _ => WriteAsync() });
            var values = new List<string>();
            await foreach (var value in pair.Client.TextsAsync(default)) values.Add(value);
            CollectionAssert.AreEqual(expected, values, $"Seed {seed}");

            async IAsyncEnumerable<string> WriteAsync()
            {
                foreach (var value in expected)
                {
                    if (random.Next(pauses) == 0) await Task.Yield();
                    yield return value;
                }
            }
        }
    }

    [TestMethod]
    public async Task ValueThatIsTooLargeEndsTheStream()
    {
        foreach (var hasValueBefore in new[] { false, true })
        {
            var stream = new TestStream<string>();
            if (hasValueBefore) stream.Send("a");
            stream.Send(new string('x', 70_000));
            stream.Send("b");
            var pair = new StreamPair(new StreamService { Texts = _ => stream });
            await using var values = pair.Client.TextsAsync(default).GetAsyncEnumerator();
            if (hasValueBefore)
            {
                Assert.IsTrue(await values.MoveNextAsync());
                Assert.AreEqual("a", values.Current);
            }
            await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, values.MoveNextAsync().AsTask());
            AssertDisposed(stream);
            Assert.IsFalse(await values.MoveNextAsync());
        }
    }

    [TestMethod]
    public async Task ErrorComesAfterTheValuesBeforeIt()
    {
        var failures = new List<JsonRpcFailure>();
        foreach (var failure in new Exception[] { new JsonRpcException(5, "Broken"), new InvalidOperationException("secret") })
        {
            var stream = new TestStream<int>();
            stream.Send(1);
            stream.Send(2);
            stream.Fail(failure);
            var pair = new StreamPair(new StreamService { Watch = _ => stream }, new JsonRpcOptions { OnFailure = failures.Add });
            await using var values = pair.Client.WatchAsync(default).GetAsyncEnumerator();
            Assert.IsTrue(await values.MoveNextAsync());
            Assert.IsTrue(await values.MoveNextAsync());
            var exception = await Expect.ErrorAsync(failure is JsonRpcException ? 5 : JsonRpcErrorCodes.InternalError, values.MoveNextAsync().AsTask());
            Assert.AreEqual(failure is JsonRpcException ? null : failures.Single().Reference, exception.Reference);
            AssertDisposed(stream);
            Assert.AreEqual(2, stream.MoveCount - 1);
        }
        Assert.AreEqual("test.stream/watch", failures.Single().Method?.Name);
    }

    [TestMethod]
    public async Task FailuresOfTheFirstCall()
    {
        var failures = new List<JsonRpcFailure>();
        var options = new JsonRpcOptions { OnFailure = failures.Add, MaxStreams = 1 };
        var service = new StreamService { Watch = _ => throw new JsonRpcException(4, "No"), Texts = _ => null!, Count = static (_, _) => FailAsync() };
        var pair = new StreamPair(service, options);
        await Expect.ErrorAsync(4, ReadAsync(pair.Client.WatchAsync(default)));
        await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, ReadAsync(pair.Client.TextsAsync(default)));
        await Expect.ErrorAsync(6, ReadAsync(pair.Client.CountAsync(1, default)));
        Assert.HasCount(1, failures);

        // A null value is not allowed here.
        var texts = new TestStream<string>();
        texts.Send(null!);
        service.Texts = _ => texts;
        await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, ReadAsync(pair.Client.TextsAsync(default)));
        AssertDisposed(texts);

        // None of them still counts for MaxStreams, also not a call with wrong parameters.
        var (_, peer) = Peer.Connect(options, new StreamService());
        await peer.SendAsync("""{"jsonrpc":"2.0","id":1,"method":"test.stream/count"}""");
        StringAssert.Contains(peer.Take(), "-32602");
        await peer.SendAsync(CountCall);
        StringAssert.Contains(peer.Take(), "[1,2,3]");

        static async IAsyncEnumerable<int> FailAsync()
        {
            await Task.CompletedTask;
            if (DateTime.UtcNow.Year > 2000) throw new JsonRpcException(6, "At once");
            yield return 1;
        }
    }

    [TestMethod]
    public async Task CallWithoutAnIdOpensNoStream()
    {
        var failures = new List<JsonRpcFailure>();
        var stream = new TestStream<int>();
        var (_, peer) = Peer.Connect(new JsonRpcOptions { OnFailure = failures.Add, MaxStreams = 1 }, new StreamService { Watch = _ => stream });
        await peer.SendAsync("""{"jsonrpc":"2.0","method":"test.stream/watch"}""");
        Assert.IsEmpty(peer.Received);
        Assert.HasCount(1, failures);
        Assert.AreEqual(0, stream.MoveCount);
        await peer.SendAsync("""{"jsonrpc":"2.0","id":1,"method":"test.stream/watch"}""");
        StringAssert.Contains(peer.Take(), "token");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task AbortWhileNextRuns(bool isCancellable)
    {
        var stream = new TestStream<int> { IsCancellable = isCancellable };
        var (_, peer) = await OpenAsync(stream);
        await peer.SendAsync(Next(10));
        await peer.SendAsync("""{"jsonrpc":"2.0","method":"$/enumerator/abort","params":{"token":1}}""");
        Assert.AreEqual("""{"jsonrpc":"2.0","id":10,"error":{"code":-32800,"message":"Cancelled"}}""", peer.Take());
        Assert.IsTrue(stream.Token.IsCancellationRequested);

        // The enumerator is never disposed while its MoveNextAsync runs.
        Assert.AreEqual(isCancellable ? 1 : 0, stream.DisposeCount);
        await peer.SendAsync(Next(11));
        StringAssert.Contains(peer.Take(), "-32001");
        stream.Send(1);
        AssertDisposed(stream);
        Assert.IsEmpty(peer.Received);
    }

    [TestMethod]
    public async Task CancelOfNextEndsTheStream()
    {
        var stream = new TestStream<int>();
        var (_, peer) = await OpenAsync(stream);
        await peer.SendAsync(Next(10));
        await peer.SendAsync("""{"jsonrpc":"2.0","method":"$/cancelRequest","params":{"id":10}}""");
        Assert.AreEqual("""{"jsonrpc":"2.0","id":10,"error":{"code":-32800,"message":"Cancelled"}}""", peer.Take());
        AssertDisposed(stream);
        Assert.IsEmpty(peer.Received);
    }

    [TestMethod]
    public async Task OneCallAtATimeAsksForValues()
    {
        var stream = new TestStream<int>();
        var (_, peer) = await OpenAsync(stream);
        await peer.SendAsync(Next(10));
        await peer.SendAsync(Next(11));
        StringAssert.StartsWith(peer.Take(), """{"jsonrpc":"2.0","id":11,"error":{"code":-32600""");

        // The first one goes on.
        stream.Send(1);
        Assert.AreEqual("""{"jsonrpc":"2.0","id":10,"result":{"values":[1],"finished":false}}""", peer.Take());
        await peer.SendAsync("""{"jsonrpc":"2.0","method":"$/enumerator/abort","params":{"token":1}}""");
        AssertDisposed(stream);
    }

    [TestMethod]
    [DataRow("""{"token":2}""", -32001)]
    [DataRow("""{"token":"1"}""", -32001)]
    [DataRow("""{"token":null}""", -32001)]
    [DataRow("""{"token":{"a":[1]}}""", -32001)]
    [DataRow("""[1.5]""", -32001)]
    [DataRow("""{}""", -32602)]
    [DataRow("""[1,2]""", -32602)]
    [DataRow("""{"tokn":1}""", -32602)]
    public async Task WrongTokenIsAnError(string parameters, int code)
    {
        var stream = new TestStream<int>();
        var (_, peer) = await OpenAsync(stream);
        await peer.SendAsync($$"""{"jsonrpc":"2.0","id":10,"method":"$/enumerator/next","params":{{parameters}}}""");
        StringAssert.StartsWith(peer.Take(), $$"""{"jsonrpc":"2.0","id":10,"error":{"code":{{code}},""");
        await peer.SendAsync(Next(11));
        stream.Send(1);
        StringAssert.Contains(peer.Take(), "[1]");
    }

    [TestMethod]
    public async Task DisposalBeforeTheFirstValueSendsNothing()
    {
        var (connection, peer) = Peer.Connect();
        var stream = connection.GetClient<IStreams>().CountAsync(3, default);
        await stream.GetAsyncEnumerator().DisposeAsync();
        Assert.IsEmpty(peer.Received);
    }

    [TestMethod]
    public async Task DisposalAfterTheLastValueSendsNothing()
    {
        var (connection, peer) = Peer.Connect();
        peer.OnMessage = message => _ = peer.SendAsync("""{"jsonrpc":"2.0","id":1,"result":{"values":[1]}}""");
        await using (var values = connection.GetClient<IStreams>().CountAsync(3, default).GetAsyncEnumerator())
        {
            Assert.IsTrue(await values.MoveNextAsync());
            Assert.IsFalse(await values.MoveNextAsync());
        }
        Assert.HasCount(1, peer.Received);
    }

    [TestMethod]
    public async Task EachEnumerationIsACallOfItsOwn()
    {
        var pair = new StreamPair(new StreamService());
        var stream = pair.Client.CountAsync(100, default);
        var expected = string.Join(' ', Enumerable.Range(1, 100));
        Assert.AreEqual(expected, await ReadAsync(stream));
        Assert.AreEqual(expected, await ReadAsync(stream));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task CancellationDuringNext(bool isTokenOfTheMethod)
    {
        var stream = new TestStream<int>();
        stream.Send(1);
        var pair = new StreamPair(new StreamService { Watch = _ => stream });
        using var source = new CancellationTokenSource();
        using var other = new CancellationTokenSource();
        await using var values = pair.Client.WatchAsync(isTokenOfTheMethod ? source.Token : other.Token).GetAsyncEnumerator(isTokenOfTheMethod ? other.Token : source.Token);
        Assert.IsTrue(await values.MoveNextAsync());
        var move = values.MoveNextAsync().AsTask();
        await source.CancelAsync();
        await Expect.CancelledAsync(move);
        await stream.Disposed.Task.WaitAsync(Expect.Limit);
        AssertDisposed(stream);
        await Expect.CancelledAsync(values.MoveNextAsync().AsTask());
    }

    [TestMethod]
    public async Task CancellationBetweenTheValuesStopsTheStream()
    {
        var (connection, peer) = Peer.Connect();
        using var source = new CancellationTokenSource();
        var values = connection.GetClient<IStreams>().CountAsync(3, source.Token).GetAsyncEnumerator();
        var move = values.MoveNextAsync();
        await peer.SendAsync("""{"jsonrpc":"2.0","id":1,"result":{"token":7,"values":[1,2]}}""");
        Assert.IsTrue(await move);
        peer.Received.Clear();
        await source.CancelAsync();
        await Expect.CancelledAsync(values.MoveNextAsync().AsTask());
        StringAssert.Contains(peer.Take(), "$/enumerator/abort");

        // Cancelled before it was asked for: nothing is sent.
        await Expect.CancelledAsync(connection.GetClient<IStreams>().CountAsync(3, source.Token).GetAsyncEnumerator().MoveNextAsync().AsTask());
        Assert.IsEmpty(peer.Received);
    }

    [TestMethod]
    public async Task CancelledCallsWithoutAnAnswerAreLimited()
    {
        // Their answers can still open a stream, so the connection remembers them.
        var (connection, peer) = Peer.Connect(new JsonRpcOptions { MaxCalls = 3 });
        var client = connection.GetClient<IStreams>();
        for (var i = 0; i < 3; i++)
        {
            using var source = new CancellationTokenSource();
            var move = client.WatchAsync(source.Token).GetAsyncEnumerator().MoveNextAsync().AsTask();
            source.Cancel();
            await Expect.CancelledAsync(move);
        }
        await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, client.WatchAsync(default).GetAsyncEnumerator().MoveNextAsync().AsTask());

        // Other calls go on, and an answer frees the place.
        var ping = client.PingAsync(default);
        await peer.SendAsync("""{"jsonrpc":"2.0","id":4,"result":null}""");
        await ping.WaitAsync(Expect.Limit);
        await peer.SendAsync("""{"jsonrpc":"2.0","id":2,"error":{"code":-32800,"message":"Cancelled"}}""");
        var next = client.WatchAsync(default).GetAsyncEnumerator().MoveNextAsync().AsTask();
        await peer.SendAsync("""{"jsonrpc":"2.0","id":5,"result":{"values":[1]}}""");
        Assert.IsTrue(await next.WaitAsync(Expect.Limit));
    }

    [TestMethod]
    [DataRow(true, """{"token":7,"values":[1]}""", true)]
    [DataRow(false, """{"token":7,"values":[1]}""", true)]
    [DataRow(true, """{"values":["wrong"],"token":7}""", true)]
    [DataRow(true, """{"values":[1]}""", false)]
    [DataRow(true, "5", false)]
    public async Task LateFirstAnswerIsStopped(bool isCancelled, string result, bool isOpen)
    {
        var time = new ManualTime();
        var (connection, peer) = Peer.Connect(new JsonRpcOptions { TimeProvider = time });
        using var source = new CancellationTokenSource();
        await using var values = connection.GetClient<IStreams>().CountAsync(3, source.Token).GetAsyncEnumerator();
        var move = values.MoveNextAsync().AsTask();
        if (isCancelled)
        {
            await source.CancelAsync();
            await Expect.CancelledAsync(move);
        }
        else
        {
            time.Advance(TimeSpan.FromSeconds(10));
            await Expect.ErrorAsync(JsonRpcErrorCodes.DeadlineExceeded, move);
        }
        StringAssert.Contains(peer.Received.Last(), "$/cancelRequest");
        peer.Received.Clear();

        await peer.SendAsync($$"""{"jsonrpc":"2.0","id":1,"result":{{result}}}""");
        if (isOpen) Assert.AreEqual("""{"jsonrpc":"2.0","method":"$/enumerator/abort","params":{"token":7}}""", peer.Take());

        // Only once, and not for an id that nobody used.
        await peer.SendAsync($$"""{"jsonrpc":"2.0","id":1,"result":{{result}}}""");
        await peer.SendAsync($$"""{"jsonrpc":"2.0","id":2,"result":{{result}}}""");
        Assert.IsEmpty(peer.Received);
    }

    [TestMethod]
    public async Task WaitingForAValueHasNoDeadline()
    {
        var time = new ManualTime();
        var options = new JsonRpcOptions { TimeProvider = time };
        var stream = new TestStream<int>();
        stream.Send(1);
        var pair = new StreamPair(new StreamService { Watch = _ => stream }, options, options);
        await using var values = pair.Client.WatchAsync(default).GetAsyncEnumerator();
        Assert.IsTrue(await values.MoveNextAsync());
        time.Advance(TimeSpan.FromDays(100));
        var move = values.MoveNextAsync();
        time.Advance(TimeSpan.FromDays(100));
        Assert.IsFalse(move.IsCompleted);
        stream.Send(2);
        Assert.IsTrue(await move);
        Assert.AreEqual(2, values.Current);
    }

    [TestMethod]
    public async Task MaxStreamsLimitsTheService()
    {
        var streams = new List<TestStream<int>>();
        var service = new StreamService { Watch = _ => { streams.Add(new TestStream<int>()); streams[^1].Send(1); return streams[^1]; } };
        var pair = new StreamPair(service, new JsonRpcOptions { MaxStreams = 2, MaxCalls = 1 }, new JsonRpcOptions { MaxCalls = 1 });
        var one = pair.Client.WatchAsync(default).GetAsyncEnumerator();
        var two = pair.Client.WatchAsync(default).GetAsyncEnumerator();
        Assert.IsTrue(await one.MoveNextAsync());
        Assert.IsTrue(await two.MoveNextAsync());
        StringAssert.Contains((await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, ReadAsync(pair.Client.WatchAsync(default)))).Message, "streams");
        Assert.HasCount(2, streams);

        // Streams that wait do not count for MaxCalls.
        var moves = new[] { one.MoveNextAsync().AsTask(), two.MoveNextAsync().AsTask() };
        await pair.Client.PingAsync(default);
        streams[0].Finish();
        Assert.IsFalse(await moves[0].WaitAsync(Expect.Limit));

        // The place is free as soon as the client knows that the stream has ended.
        await using var three = pair.Client.WatchAsync(default).GetAsyncEnumerator();
        Assert.IsTrue(await three.MoveNextAsync());
        await two.DisposeAsync();
        await using var four = pair.Client.WatchAsync(default).GetAsyncEnumerator();
        Assert.IsTrue(await four.MoveNextAsync());
    }

    [TestMethod]
    public async Task StoppedStreamsLeaveTheirPlaceAtOnce()
    {
        // The service takes its time to end them, as many as can be open.
        var streams = new List<TestStream<int>>();
        var gate = new TaskCompletionSource();
        var (_, peer) = Peer.Connect(new JsonRpcOptions { MaxStreams = 2 }, new StreamService { Watch = _ => { streams.Add(new TestStream<int> { IsCancellable = false, DisposeGate = gate.Task }); return streams[^1]; } });
        await OpenAsync(1, "token");
        await OpenAsync(2, "token");
        await OpenAsync(3, "Too many streams");

        // One is waiting for a value and is stopped by its token, the other one by the cancellation of the call that waits.
        await peer.SendAsync("""{"jsonrpc":"2.0","method":"$/enumerator/abort","params":{"token":1}}""");
        await OpenAsync(4, "token");
        await OpenAsync(5, "Too many streams");
        await peer.SendAsync("""{"jsonrpc":"2.0","id":10,"method":"$/enumerator/next","params":{"token":2}}""");
        await peer.SendAsync("""{"jsonrpc":"2.0","method":"$/cancelRequest","params":{"id":10}}""");
        StringAssert.Contains(peer.Take(), "-32800");
        await OpenAsync(6, "token");

        // Now four run and only two of them are open. A fifth one has to wait until one has really ended. Stopping one twice changes nothing.
        foreach (var token in new[] { 3, 3, 1 }) await peer.SendAsync($$$"""{"jsonrpc":"2.0","method":"$/enumerator/abort","params":{"token":{{{token}}}}}""");
        await OpenAsync(7, "Too many streams");
        gate.SetResult();
        Assert.AreEqual(0, streams.Sum(static stream => stream.DisposeCount));
        streams[0].Send(1);
        await OpenAsync(8, "token");
        await OpenAsync(9, "Too many streams");
        foreach (var stream in streams) stream.Send(1);
        await OpenAsync(11, "Too many streams");
        Assert.IsTrue(streams.Take(3).All(static stream => stream.DisposeCount == 1 && stream.Error is null));

        async Task OpenAsync(int id, string answer)
        {
            await peer.SendAsync($$$"""{"jsonrpc":"2.0","id":{{{id}}},"method":"test.stream/watch"}""");
            StringAssert.Contains(peer.Take(), answer, $"{id}");
        }
    }

    [TestMethod]
    [Timeout(120_000)]
    public async Task ClientReplacesStreamsAtTheLimit()
    {
        // The service opens and ends its streams on another thread, so an end comes long after the message that asks for it.
        using var context = new QueueContext();
        const int count = 8;

        // Readers can stop streams faster than one thread ends them, and those that still end have a limit too. So each reader waits until the code of
        // one stream has ended. The connection forgets this stream only some turns of the context later, and until then its place is needed again.
        using var running = new SemaphoreSlim(count);
        var pair = new StreamPair(new StreamService { Watch = WatchAsync }, new JsonRpcOptions { MaxStreams = count, Context = context });
        await Task.WhenAll(Enumerable.Range(0, count).Select(reader => Task.Run(async () =>
        {
            var random = new Random(reader);
            for (var round = 0; round < 1_500; round++)
            {
                await running.WaitAsync();
                using var source = new CancellationTokenSource();
                var values = pair.Client.WatchAsync(source.Token).GetAsyncEnumerator();
                Assert.IsTrue(await values.MoveNextAsync());
                switch (random.Next(4))
                {
                    case 0:
                        break;
                    case 1:
                        Assert.IsTrue(await values.MoveNextAsync());
                        break;
                    case 2:
                        // The next value never comes.
                        Assert.IsTrue(await values.MoveNextAsync());
                        var move = values.MoveNextAsync().AsTask();
                        if (random.Next(2) == 0) await Task.Yield();
                        source.Cancel();
                        await Expect.CancelledAsync(move);
                        break;
                    case 3:
                        Assert.IsTrue(await values.MoveNextAsync());
                        var last = values.MoveNextAsync().AsTask();
                        await values.DisposeAsync();
                        Assert.IsFalse(await last);
                        break;
                }
                await values.DisposeAsync();
            }
        }))).WaitAsync(TimeSpan.FromSeconds(100));

        // The last ones still end on the context. After Completion nothing uses it, so an application can end its loop.
        await pair.ClientConnection.CloseAsync();
        await pair.ServiceConnection.Completion.WaitAsync(Expect.Limit);
        var posts = context.PostCount;
        await context.RunAsync(static () => Task.FromResult(true));
        Assert.AreEqual(posts, context.PostCount);

        async IAsyncEnumerable<int> WatchAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            try
            {
                yield return 1;
                await Task.Yield();
                yield return 2;
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            finally
            {
                await Task.Yield();
                running.Release();
            }
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task CancellationIsSentBeforeTheCallerGoesOn(bool isDeadline)
    {
        // Otherwise the next stream of the caller could come first, when all places are taken.
        var time = new ManualTime();
        Task? move = null;
        var isEndedBefore = false;
        var transport = new TestTransport(message =>
        {
            if (System.Text.Encoding.UTF8.GetString(message.Json.Span).Contains("$/cancelRequest", StringComparison.Ordinal)) isEndedBefore = SpinWait.SpinUntil(() => move!.IsCompleted, 100);
            return default;
        });
        var connection = new JsonRpcConnection(transport, new JsonRpcOptions { TimeProvider = time });
        connection.Start();
        using var source = new CancellationTokenSource();
        move = connection.GetClient<IStreams>().WatchAsync(source.Token).GetAsyncEnumerator().MoveNextAsync().AsTask();
        if (isDeadline)
        {
            time.Advance(TimeSpan.FromMinutes(1));
            await Expect.ErrorAsync(JsonRpcErrorCodes.DeadlineExceeded, move);
        }
        else
        {
            source.Cancel();
            await Expect.CancelledAsync(move);
        }
        Assert.IsFalse(isEndedBefore);
        transport.End();
    }

    [TestMethod]
    public async Task EndOfTheConnectionEndsTheStreamsOfBothSides()
    {
        foreach (var isClosedByService in new[] { true, false })
        {
            var gate = new TaskCompletionSource();
            var waiting = new TestStream<int>();
            var idle = new TestStream<int> { DisposeGate = gate.Task };
            idle.Send(1);
            for (var i = 0; i < 64; i++) idle.Send(i);
            var streams = new Queue<TestStream<int>>([waiting, idle]);
            var pair = new StreamPair(new StreamService { Watch = _ => streams.Dequeue(), Count = (_, _) => throw new UnreachableException() });
            var one = pair.Client.WatchAsync(default).GetAsyncEnumerator();
            var move = one.MoveNextAsync().AsTask();
            var two = pair.Client.WatchAsync(default).GetAsyncEnumerator();
            Assert.IsTrue(await two.MoveNextAsync());
            await WaitUntilAsync(() => waiting.MoveCount == 1);

            await (isClosedByService ? pair.ServiceConnection : pair.ClientConnection).CloseAsync().AsTask().WaitAsync(Expect.Limit);
            Assert.IsTrue((await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, move)).MayHaveRun);
            await waiting.Disposed.Task.WaitAsync(Expect.Limit);
            AssertDisposed(waiting);

            // Completion waits for the disposal.
            await WaitUntilAsync(() => idle.DisposeCount == 1);
            Assert.IsFalse(pair.ServiceConnection.Completion.IsCompleted);
            gate.SetResult();
            await pair.ServiceConnection.Completion.WaitAsync(Expect.Limit);
            AssertDisposed(idle);

            // The values that have arrived are still there.
            for (var i = 0; i < 63; i++) Assert.IsTrue(await two.MoveNextAsync());
            await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, two.MoveNextAsync().AsTask());
            await one.DisposeAsync();
            await two.DisposeAsync();
        }
    }

    [TestMethod]
    public async Task FailedSendOfNext()
    {
        var sent = new List<string>();
        var fails = false;
        var transport = new TestTransport(message =>
        {
            sent.Add(System.Text.Encoding.UTF8.GetString(message.Json.Span));
            return fails ? throw new JsonRpcException(JsonRpcErrorCodes.Unavailable, "EPIPE") : default;
        });
        var connection = new JsonRpcConnection(transport);
        connection.Closed.Register(() => transport.End());
        connection.Start();
        var values = connection.GetClient<IStreams>().CountAsync(1, default).GetAsyncEnumerator();
        var move = values.MoveNextAsync();
        transport.Deliver("""{"jsonrpc":"2.0","id":1,"result":{"token":1,"values":[1]}}""");
        Assert.IsTrue(await move);
        fails = true;
        var exception = await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, values.MoveNextAsync().AsTask());

        // The stream has run, also when this message did not leave.
        Assert.IsTrue(exception.MayHaveRun);
        StringAssert.Contains(exception.Message, "test.stream/count");
        await values.DisposeAsync();
        Assert.HasCount(2, sent);
    }

    [TestMethod]
    public async Task NextWhileTheRestIsReadAfterAFailedSend()
    {
        var fails = false;
        var transport = new TestTransport(_ => fails ? throw new JsonRpcException(JsonRpcErrorCodes.Unavailable, "EPIPE") : default);
        var connection = new JsonRpcConnection(transport);
        connection.Start();
        var stream = new TestStream<int>();
        stream.Send(5);
        var next = new StreamPair(new StreamService { Watch = _ => stream });
        var client = JsonRpcContract<IStreams>.Info.CreateClient(new Provider(() => connection.Closed.IsCancellationRequested ? next.ClientConnection : connection));
        await using var count = client.CountAsync(1, default).GetAsyncEnumerator();
        await using var watch = client.WatchAsync(default).GetAsyncEnumerator();
        var moves = new[] { count.MoveNextAsync().AsTask(), watch.MoveNextAsync().AsTask() };
        for (var id = 1; id <= 2; id++) transport.Deliver($$$"""{"jsonrpc":"2.0","id":{{{id}}},"result":{"token":{{{id}}},"values":[1]}}""");
        await Task.WhenAll(moves).WaitAsync(Expect.Limit);
        fails = true;
        _ = connection.GetClient<HandWritten.IHandWritten>().SetTimeAsync(default, default);

        // The idempotent one goes on at once, the other one waits for the reason.
        Assert.IsTrue(await watch.MoveNextAsync().AsTask().WaitAsync(Expect.Limit));
        Assert.AreEqual(5, watch.Current);
        var move = count.MoveNextAsync().AsTask();
        Assert.IsFalse(move.IsCompleted);
        transport.Deliver("""{"jsonrpc":"2.0","method":"$/closed","params":{"code":-32010,"message":"Not you"}}""");
        Assert.IsTrue((await Expect.ErrorAsync(JsonRpcErrorCodes.Denied, move)).MayHaveRun);
    }

    [TestMethod]
    public async Task IdempotentStreamGoesOnWithTheNextConnection()
    {
        var pairs = new List<StreamPair>();
        var client = JsonRpcContract<IStreams>.Info.CreateClient(new Provider(() =>
        {
            if (pairs.Count == 0 || pairs[^1].ClientConnection.Closed.IsCancellationRequested)
            {
                var stream = new TestStream<int>();
                stream.Send(pairs.Count * 10);
                pairs.Add(new StreamPair(new StreamService { Watch = _ => stream, Count = (_, _) => stream }));
            }
            return pairs[^1].ClientConnection;
        }));

        // Each value allows another change.
        await using var values = client.WatchAsync(default).GetAsyncEnumerator();
        for (var i = 0; i < 5; i++)
        {
            Assert.IsTrue(await values.MoveNextAsync().AsTask().WaitAsync(Expect.Limit));
            Assert.AreEqual(i * 10, values.Current);
            if (i % 2 == 0) await pairs[^1].ServiceConnection.CloseAsync();
            else _ = Task.Delay(5).ContinueWith(_ => pairs[^1].ClientConnection.CloseAsync().AsTask(), TaskScheduler.Default);
        }
        Assert.HasCount(5, pairs);

        // Without the attribute it ends.
        await using var count = client.CountAsync(1, default).GetAsyncEnumerator();
        Assert.IsTrue(await count.MoveNextAsync());
        await pairs[^1].ServiceConnection.CloseAsync();
        Assert.IsTrue((await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, count.MoveNextAsync().AsTask())).MayHaveRun);
    }

    [TestMethod]
    public async Task IdempotentStreamChangesItsConnectionOncePerValue()
    {
        // The connections open the stream and give no value.
        var pairs = new List<StreamPair>();
        var provider = new Provider(() =>
        {
            if (pairs.Count == 0 || pairs[^1].ClientConnection.Closed.IsCancellationRequested) pairs.Add(new StreamPair(new StreamService { Watch = _ => new TestStream<int>() }));
            return pairs[^1].ClientConnection;
        });
        var move = JsonRpcContract<IStreams>.Info.CreateClient(provider).WatchAsync(default).GetAsyncEnumerator().MoveNextAsync().AsTask();
        await pairs[0].ServiceConnection.CloseAsync();
        await WaitUntilAsync(() => pairs.Count == 2 && pairs[1].Service.OpenCount == 1);
        Assert.IsFalse(move.IsCompleted);
        await pairs[1].ServiceConnection.CloseAsync();
        await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, move);
        Assert.HasCount(2, pairs);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ErrorOfTheOtherSideEndsAnIdempotentStream(bool isRefusal)
    {
        var stream = new TestStream<int>();
        stream.Send(1);
        var pair = new StreamPair(new StreamService { Watch = _ => stream });
        var provider = new Provider(() => pair.ClientConnection);
        await using var values = JsonRpcContract<IStreams>.Info.CreateClient(provider).WatchAsync(default).GetAsyncEnumerator();
        Assert.IsTrue(await values.MoveNextAsync());
        var move = values.MoveNextAsync().AsTask();

        // The code of the service alone does not tell that the connection has ended.
        if (isRefusal) await pair.ServiceConnection.CloseAsync(new JsonRpcException(JsonRpcErrorCodes.Denied, "Not you"));
        else stream.Fail(new JsonRpcException(JsonRpcErrorCodes.Unavailable, "Database"));
        Assert.AreEqual(isRefusal ? "Not you" : "Database", (await Expect.ErrorAsync(isRefusal ? JsonRpcErrorCodes.Denied : JsonRpcErrorCodes.Unavailable, move)).Message);
        Assert.AreEqual(1, provider.Count);
    }

    [TestMethod]
    public async Task DisposalWhileMoveNextRuns()
    {
        var stream = new TestStream<int>();
        stream.Send(1);
        var pair = new StreamPair(new StreamService { Watch = _ => stream });
        var values = pair.Client.WatchAsync(default).GetAsyncEnumerator();
        Assert.IsTrue(await values.MoveNextAsync());
        var move = values.MoveNextAsync().AsTask();
        Assert.ThrowsExactly<InvalidOperationException>(() => { _ = values.MoveNextAsync(); });
        await values.DisposeAsync();
        Assert.IsFalse(await move.WaitAsync(Expect.Limit));
        AssertDisposed(stream);

        // Before the first answer: it is stopped when the answer comes.
        var (connection, peer) = Peer.Connect();
        values = connection.GetClient<IStreams>().CountAsync(1, default).GetAsyncEnumerator();
        move = values.MoveNextAsync().AsTask();
        await values.DisposeAsync();
        await peer.SendAsync("""{"jsonrpc":"2.0","id":1,"result":{"token":7,"values":[1]}}""");
        Assert.IsFalse(await move.WaitAsync(Expect.Limit));
        StringAssert.Contains(peer.Received.Last(), "$/enumerator/abort");
    }

    /// <summary>Another thread can dispose the enumerator at the moment when the reader asks for the next value.</summary>
    [TestMethod]
    public async Task DisposeWhileMoveNextBeginsEndsTheStream()
    {
        var openCount = 0;
        var pair = new StreamPair(new StreamService { Count = (_, _) => NumbersAsync() });
        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();
        for (var i = 0; i < 200; i++)
        {
            // Two tokens, so the enumerator has a source of its own to dispose.
            var values = pair.Client.CountAsync(0, first.Token).GetAsyncEnumerator(second.Token);
            Assert.IsTrue(await values.MoveNextAsync());
            using var barrier = new Barrier(2);
            var reader = Task.Run(async () =>
            {
                barrier.SignalAndWait();
                while (await values.MoveNextAsync())
                {
                }
            });
            var disposer = Task.Run(async () =>
            {
                barrier.SignalAndWait();
                Thread.SpinWait(i % 64);
                await values.DisposeAsync();
            });
            await Task.WhenAll(reader, disposer).WaitAsync(Expect.Limit);
        }
        await WaitUntilAsync(() => Volatile.Read(ref openCount) == 0);

        async IAsyncEnumerable<int> NumbersAsync()
        {
            Interlocked.Increment(ref openCount);
            try
            {
                for (var i = 0; ; i++) yield return i;
            }
            finally
            {
                Interlocked.Decrement(ref openCount);
                await Task.CompletedTask;
            }
        }
    }

    [TestMethod]
    public async Task DisposeWhileAnIdempotentStreamChangesItsConnection()
    {
        for (var i = 0; i < 200; i++)
        {
            var pairs = new List<StreamPair>();
            var streams = new List<TestStream<int>>();
            var client = JsonRpcContract<IStreams>.Info.CreateClient(new Provider(() =>
            {
                if (pairs.Count == 0 || pairs[^1].ClientConnection.Closed.IsCancellationRequested) pairs.Add(new StreamPair(new StreamService { Watch = _ => Open() }));
                return pairs[^1].ClientConnection;
            }));
            var values = client.WatchAsync(default).GetAsyncEnumerator();
            Assert.IsTrue(await values.MoveNextAsync());
            var move = values.MoveNextAsync().AsTask();

            var first = pairs[0].ServiceConnection;
            using var barrier = new Barrier(2);
            var close = Task.Run(async () =>
            {
                barrier.SignalAndWait();
                await first.CloseAsync();
            });
            var dispose = Task.Run(async () =>
            {
                barrier.SignalAndWait();
                Thread.SpinWait(i * 10);
                await values.DisposeAsync();
            });
            await Task.WhenAll(close, dispose, move).WaitAsync(Expect.Limit);

            // The next connection can have opened the stream before the disposal, but it does not stay open there.
            foreach (var stream in streams.ToArray())
            {
                await stream.Disposed.Task.WaitAsync(Expect.Limit);
                Assert.IsNull(stream.Error);
            }

            TestStream<int> Open()
            {
                var stream = new TestStream<int>();
                stream.Send(1);
                streams.Add(stream);
                return stream;
            }
        }
    }

    [TestMethod]
    public async Task StreamRunsOnTheContextOfTheConnection()
    {
        using var context = new QueueContext();
        var threads = new ConcurrentQueue<int>();
        var connections = new ConcurrentQueue<JsonRpcConnection?>();
        var gates = new ConcurrentQueue<TaskCompletionSource>();
        var pair = new StreamPair(new StreamService { Watch = WatchAsync }, new JsonRpcOptions { Context = context });

        var values = pair.Client.WatchAsync(default).GetAsyncEnumerator();
        Assert.IsTrue(await values.MoveNextAsync().AsTask().WaitAsync(Expect.Limit));
        var move = values.MoveNextAsync().AsTask();
        await WaitUntilAsync(() => gates.Count == 1);
        gates.First().SetResult();
        Assert.IsTrue(await move.WaitAsync(Expect.Limit));
        await pair.ClientConnection.CloseAsync();
        await pair.ServiceConnection.Completion.WaitAsync(Expect.Limit);
        Assert.HasCount(3, threads);
        Assert.IsTrue(threads.All(thread => thread == context.ThreadId));
        Assert.IsTrue(connections.All(connection => connection == pair.ServiceConnection));

        async IAsyncEnumerable<int> WatchAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Note();
            try
            {
                yield return 1;
                var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                gates.Enqueue(gate);
                await gate.Task.ConfigureAwait(false);
                yield return 2;
                Note();
                yield return 3;
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            finally
            {
                Note();
            }
        }

        void Note()
        {
            threads.Enqueue(Environment.CurrentManagedThreadId);
            connections.Enqueue(JsonRpcConnection.Current);
        }
    }

    [TestMethod]
    [Timeout(120_000)]
    public async Task RaceOfValuesAbortCancellationAndEnd()
    {
        for (var round = 0; round < 1_000; round++)
        {
            var stream = new TestStream<int> { IsCancellable = round % 5 != 0 };
            FailingTransport transport = null!;
            var pair = new StreamPair(new StreamService { Watch = _ => stream, Count = (_, _) => stream }, wrapClient: inner => transport = new FailingTransport(inner));
            using var source = new CancellationTokenSource();
            var values = pair.Client.CountAsync(1, source.Token).GetAsyncEnumerator();
            using var barrier = new Barrier(3);
            var sum = 0;

            var racers = new Action[]
            {
                () => { for (var i = 0; i < 100; i++) stream.Send(1); },
                () =>
                {
                    switch (round % 6)
                    {
                        case 0: source.Cancel(); break;
                        case 1: _ = pair.ServiceConnection.CloseAsync(); break;
                        case 2: _ = pair.ClientConnection.CloseAsync(); break;
                        case 3: transport.Fail(isRefusing: true); _ = pair.ServiceConnection.CloseAsync(); break;
                        case 4: transport.Fail(isRefusing: false); _ = pair.ServiceConnection.CloseAsync(); break;
                        case 5: stream.Finish(); break;
                    }
                },
            }.Select(action => Task.Factory.StartNew(() => { barrier.SignalAndWait(); action(); }, default, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
            var reader = Task.Run(async () =>
            {
                barrier.SignalAndWait();
                try
                {
                    while (sum < 50 && await values.MoveNextAsync()) sum += values.Current;
                }
                catch (JsonRpcException exception)
                {
                    Assert.AreEqual(JsonRpcErrorCodes.Unavailable, exception.Code, exception.ToString());
                }
                catch (OperationCanceledException) when (source.IsCancellationRequested)
                {
                }
                await values.DisposeAsync();
            });
            await Task.WhenAll([.. racers, reader]).WaitAsync(Expect.Limit);

            await pair.ClientConnection.CloseAsync().AsTask().WaitAsync(Expect.Limit);
            await pair.ServiceConnection.CloseAsync().AsTask().WaitAsync(Expect.Limit);
            stream.Finish();
            await ((Task)pair.ServiceConnection.Completion).WaitAsync(Expect.Limit).ContinueWith(_ => { }, TaskScheduler.Default);
            Assert.IsNull(stream.Error, $"{round}: {stream.Error}");
            Assert.IsTrue(pair.ServiceConnection.Completion.IsCompleted, $"{round}");
            Assert.AreEqual(stream.MoveCount == 0 ? 0 : 1, stream.DisposeCount, $"{round}");
        }
    }

    private static string Next(int id) => $$$"""{"jsonrpc":"2.0","id":{{{id}}},"method":"$/enumerator/next","params":{"token":1}}""";

    /// <summary>Opens a stream without a value.</summary>
    private static async Task<(JsonRpcConnection Connection, Peer Peer)> OpenAsync(TestStream<int> stream)
    {
        var (connection, peer) = Peer.Connect(service: new StreamService { Watch = _ => stream });
        await peer.SendAsync("""{"jsonrpc":"2.0","id":9,"method":"test.stream/watch"}""");
        Assert.AreEqual("""{"jsonrpc":"2.0","id":9,"result":{"token":1,"values":[]}}""", peer.Take());
        return (connection, peer);
    }

    private static void AssertDisposed<T>(TestStream<T> stream)
    {
        Assert.IsNull(stream.Error);
        Assert.AreEqual(1, stream.DisposeCount);
    }

    private static async Task<string> ReadAsync<T>(IAsyncEnumerable<T> stream)
    {
        var values = new List<T>();
        await foreach (var value in stream) values.Add(value);
        return string.Join(' ', values);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var end = DateTime.UtcNow + Expect.Limit;
        while (!condition())
        {
            Assert.IsLessThan(end, DateTime.UtcNow);
            await Task.Delay(1);
        }
    }
}
