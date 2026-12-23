// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Buffers;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>
/// <see cref="ReadOnlyMemory{T}"/> has the JSON of an array, and an array under it can be used again as soon as the documentation says so.
/// </summary>
[TestClass]
public sealed class ReadOnlyMemoryTests
{
    private const int Length = 1024;

    /// <summary>The sides can use different ones of the two, with the same messages.</summary>
    [TestMethod]
    public async Task JsonIsTheOneOfAnArray()
    {
        string[]? expected = null;
        foreach (var isMemoryClient in new[] { false, true })
        {
            foreach (var isMemoryService in new[] { false, true })
            {
                var messages = new ConcurrentQueue<string>();
                var (one, two) = JsonRpcMemoryTransport.CreatePair();
                await using var service = new JsonRpcConnection(one);
                service.Serve<IArrays>(new ArrayService());
                service.Serve<IMemories>(new MemoryService());
                service.Start();
                await using var connection = new JsonRpcConnection(new RenamingTransport(two, isMemoryService ? "test.memories/" : "test.arrays/", messages));
                connection.Start();
                if (isMemoryClient) await CallAsync(connection.GetClient<IMemories>());
                else await CallAsync(connection.GetClient<IArrays>());
                expected ??= [.. messages];
                CollectionAssert.AreEqual(expected, messages.ToArray(), $"{isMemoryClient}, {isMemoryService}");
            }
        }
        StringAssert.Contains(expected![0], """
            "params":{"value":"AQID"}
            """);
        StringAssert.Contains(string.Join('\n', expected), """
            "result":{"bytes":"AQID","optional":null,"numbers":[1,2],"optionalNumbers":[],"list":["AQ==",""],"values":{"a":[0.5],"b":[]},"nested":["AQID",""],"gaps":[1,null],"shapes":[{"$type":"circle","radius":3}],"days":["Friday"]}
            """);
    }

    private static async Task CallAsync(IArrays client)
    {
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, await client.EchoBytesAsync([1, 2, 3], default));
        Assert.IsEmpty(await client.EchoBytesAsync([], default));
        CollectionAssert.AreEqual(new byte[] { 4 }, await client.EchoOptionalBytesAsync([4], default));
        Assert.IsNull(await client.EchoOptionalBytesAsync(null, default));
        CollectionAssert.AreEqual(new[] { 1, -2 }, await client.EchoNumbersAsync([1, -2], default));
        Assert.IsEmpty((await client.EchoOptionalNumbersAsync([], default))!);
        Assert.IsNull(await client.EchoOptionalNumbersAsync(null, default));
        var box = await client.EchoBoxAsync(new ArrayBox([1, 2, 3], null, [1, 2], [])
        {
            List = [[1], []],
            Values = new() { ["a"] = [0.5], ["b"] = [] },
            Nested = [[1, 2, 3], []],
            Gaps = [1, null],
            Shapes = [new Circle(3)],
            Days = [DayOfWeek.Friday],
        }, default);
        Assert.AreEqual(new Circle(3), box.Shapes.Single());
        Assert.HasCount(2, await client.StreamBytesAsync([1, 2], default).ToListAsync());
        CollectionAssert.AreEqual(new[] { "a", null }, (await client.StreamTextsAsync(["a", null], default).ToListAsync())[1]);
    }

    private static async Task CallAsync(IMemories client)
    {
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, (await client.EchoBytesAsync(new byte[] { 0, 1, 2, 3, 4 }.AsMemory(1, 3), default)).ToArray());
        Assert.IsTrue((await client.EchoBytesAsync(default, default)).IsEmpty);
        CollectionAssert.AreEqual(new byte[] { 4 }, (await client.EchoOptionalBytesAsync(new byte[] { 4 }, default))!.Value.ToArray());
        Assert.IsNull(await client.EchoOptionalBytesAsync(null, default));
        CollectionAssert.AreEqual(new[] { 1, -2 }, (await client.EchoNumbersAsync(new[] { 0, 1, -2, 3 }.AsMemory(1, 2), default)).ToArray());
        Assert.IsTrue((await client.EchoOptionalNumbersAsync(ReadOnlyMemory<int>.Empty, default))!.Value.IsEmpty);
        Assert.IsNull(await client.EchoOptionalNumbersAsync(null, default));
        var box = await client.EchoBoxAsync(new MemoryBox(new byte[] { 1, 2, 3 }, null, new[] { 1, 2 }, ReadOnlyMemory<int>.Empty)
        {
            List = [new byte[] { 1 }, default],
            Values = new() { ["a"] = new[] { 0.5 }, ["b"] = default },
            Nested = new ReadOnlyMemory<byte>[] { new byte[] { 1, 2, 3 }, default },
            Gaps = new int?[] { 1, null },
            Shapes = new Shape[] { new Circle(3) },
            Days = new[] { DayOfWeek.Friday },
        }, default);
        Assert.AreEqual(new Circle(3), box.Shapes.ToArray().Single());
        Assert.IsNull(box.Optional);
        Assert.IsTrue(box.OptionalNumbers is { IsEmpty: true });
        Assert.HasCount(2, await client.StreamBytesAsync(new byte[] { 0, 1, 2 }.AsMemory(1), default).ToListAsync());
        CollectionAssert.AreEqual(new[] { "a", null }, (await client.StreamTextsAsync(new[] { "a", null }, default).ToListAsync())[1].ToArray());
    }

    [TestMethod]
    [DataRow("echoBytes", "null 1 [] {} \"a\" \"?===\" true")]
    [DataRow("echoOptionalBytes", "1 [] {}")]
    [DataRow("echoNumbers", "null 1 \"AQ==\" {} [null] [\"1\"] [1.5] [[1]]")]
    [DataRow("echoOptionalNumbers", "1 {} [null]")]
    [DataRow("streamTexts", "null \"a\" [1]")]
    [DataRow("echoBox", BoxStart + "null}|" + BoxStart + "[],\"bytes\":null}|" + BoxStart + "[],\"list\":[null]}|" + BoxStart + "[],\"values\":{\"a\":null}}|" + BoxStart + "[],\"nested\":[null]}|" + BoxStart + "[],\"nested\":null}|" +
        BoxStart + "[],\"shapes\":[{\"radius\":1}]}|" + BoxStart + "[],\"shapes\":[{\"$type\":\"circle\",\"radius\":1,\"other\":1}]}|" + BoxStart + "[],\"days\":[1]}|" + BoxStart + "[],\"days\":[\"Someday\"]}|{\"bytes\":\"\"}")]
    public async Task WrongJsonIsRefused(string method, string values)
    {
        var (connection, peer) = Peer.Connect();
        await using var closing = connection;
        await using var service = CreateService<IMemories>(new MemoryService(), out var client);
        var answer = "";
        peer.OnMessage = message => _ = peer.SendAsync($$"""{"jsonrpc":"2.0","id":{{JsonElement.Parse(message).GetProperty("id")}},"result":{{answer}}}""");
        foreach (var value in values.Split(method == "echoBox" ? '|' : ' '))
        {
            // In a request and in an answer
            await Expect.ErrorAsync(JsonRpcErrorCodes.InvalidParams, client.CallAsync(new("test.memories/" + method), JsonElement.Parse($"[{value}]"), default));
            if (method == "streamTexts" || value.Contains("other")) continue;
            answer = value;
            var memories = connection.GetClient<IMemories>();
            Task call = method switch
            {
                "echoBytes" => memories.EchoBytesAsync(default, default),
                "echoOptionalBytes" => memories.EchoOptionalBytesAsync(default, default),
                "echoNumbers" => memories.EchoNumbersAsync(default, default),
                "echoOptionalNumbers" => memories.EchoOptionalNumbersAsync(default, default),
                _ => memories.EchoBoxAsync(new MemoryBox(default, default, default, default), default),
            };
            await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, call);
        }
    }

    private const string BoxStart = "{\"bytes\":\"\",\"optional\":null,\"optionalNumbers\":null,\"numbers\":";

    [TestMethod]
    public async Task MissingMeansEmpty()
    {
        await using var service = CreateService<IMemories>(new MemoryService(), out var client);
        var box = await client.CallAsync(new("test.memories/echoBox"), JsonElement.Parse("[" + BoxStart + "[]}]"), default);
        Assert.AreEqual("""{"bytes":"","optional":null,"numbers":[],"optionalNumbers":null,"list":[],"values":{},"nested":[],"gaps":[],"shapes":[],"days":[]}""", box.GetRawText());

        await using var slices = CreateService<ISlices>(new SliceService(), out client);
        Assert.AreEqual(0, (await client.CallAsync(new("test.slices/count"), null, default)).GetInt32());
        Assert.AreEqual(2, (await client.CallAsync(new("test.slices/count"), JsonElement.Parse("""[ "AQI=", [], null ]"""), default)).GetInt32());
        Assert.AreEqual(5, (await client.CallAsync(new("test.slices/count"), JsonElement.Parse("""{"bytes":"AQI=","optional":"AQID"}"""), default)).GetInt32());
        await Expect.ErrorAsync(JsonRpcErrorCodes.InvalidParams, client.CallAsync(new("test.slices/count"), JsonElement.Parse("""{"numbers":null}"""), default));
    }

    /// <summary>The settings of the contract also hold for the elements.</summary>
    [TestMethod]
    public async Task AttachmentsAreElements()
    {
        var handles = new Handles();
        var (serviceConnection, connection) = Connect(new SliceService());
        await using var closing = connection;
        await using var serviceClosing = serviceConnection;
        var client = connection.GetClient<ISlices>();
        using var a = handles.Create("a");
        using var b = handles.Create("b");
        CollectionAssert.AreEqual(new[] { "a", "b" }, (await client.ReadAsync(new[] { a, b }, default)).ToArray());
        Assert.IsTrue((await client.ReadAsync(default, default)).IsEmpty);
    }

    [TestMethod]
    public async Task DerivedTypesAreElements()
    {
        await using var service = CreateService<IMemories>(new MemoryService(), out var client);
        var box = await client.CallAsync(new("test.memories/echoBox"), JsonElement.Parse("[" + BoxStart + """[],"shapes":[{"radius":1,"$type":"circle"},null,{"$type":"circle","radius":2}]}]"""), default);
        Assert.AreEqual("""[{"$type":"circle","radius":1},null,{"$type":"circle","radius":2}]""", box.GetProperty("shapes").GetRawText());
    }

    [TestMethod]
    [DataRow(false, DisplayName = "While another message is sent")]
    [DataRow(true, DisplayName = "Before the connection is there")]
    public async Task CallerGivesTheArrayBackWhenTheMethodReturns(bool isWaiting)
    {
        // No message leaves before the gate is open.
        var service = new SliceService();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (one, two) = JsonRpcMemoryTransport.CreatePair();
        await using var serviceConnection = new JsonRpcConnection(one);
        serviceConnection.Serve<ISlices>(service);
        serviceConnection.Start();
        await using var connection = isWaiting
            ? new JsonRpcConnection(async _ =>
            {
                await gate.Task;
                return two;
            })
            : new JsonRpcConnection(new GatedTransport(two, gate.Task));
        connection.Start();
        var client = connection.GetClient<ISlices>();

        var tasks = new List<Task>();
        for (var i = 0; i < 3; i++)
        {
            using (var rented = new RentedSlices()) tasks.Add(client.SendAsync(rented.Bytes, rented.Numbers, rented.Box, default));
            using (var rented = new RentedSlices()) tasks.Add(client.SendAgainAsync(rented.Bytes, rented.Numbers, rented.Box, default));
            using (var rented = new RentedSlices()) tasks.Add(client.LogAsync(rented.Bytes, rented.Numbers, rented.Box, default));
            using (JsonRpcGroup.Begin())
            {
                using (var rented = new RentedSlices()) tasks.Add(client.SendAsync(rented.Bytes, rented.Numbers, rented.Box, default));
                using (var rented = new RentedSlices()) tasks.Add(client.LogAsync(rented.Bytes, rented.Numbers, rented.Box, default));
            }
        }
        Assert.IsTrue(tasks.All(static task => !task.IsCompleted));
        gate.SetResult();
        await Task.WhenAll(tasks).WaitAsync(Expect.Limit);
        AssertReceived(service, 15);
    }

    [TestMethod]
    public async Task CallThatIsSentAgainDoesNotNeedTheArray()
    {
        var service = new SliceService();
        var first = new TestTransport(static _ => ValueTask.CompletedTask);
        await using var lost = new JsonRpcConnection(first);
        lost.Start();
        var (serviceConnection, connection) = Connect(service);
        await using var closing = connection;
        await using var serviceClosing = serviceConnection;
        var client = JsonRpcContract<ISlices>.Info.CreateClient(new Provider(() => lost.Closed.IsCancellationRequested ? connection : lost));

        // The first connection takes the calls and never answers.
        Task call;
        IAsyncEnumerator<ReadOnlyMemory<byte>> stream;
        ValueTask<bool> move;
        using (var rented = new RentedSlices()) call = client.SendAgainAsync(rented.Bytes, rented.Numbers, rented.Box, default);
        using (var rented = new RentedSlices()) stream = client.StreamAsync(rented.Bytes, rented.Numbers, rented.Box, default).GetAsyncEnumerator();
        move = stream.MoveNextAsync();
        Assert.IsFalse(call.IsCompleted || move.IsCompleted);
        first.End();
        await call.WaitAsync(Expect.Limit);
        Assert.IsTrue(await move.AsTask().WaitAsync(Expect.Limit));
        AssertBytes(stream.Current);
        await stream.DisposeAsync();
        AssertReceived(service, 2);
    }

    [TestMethod]
    public async Task StreamThatStartsLaterDoesNotNeedTheArray()
    {
        var service = new SliceService();
        var (serviceConnection, connection) = Connect(service);
        await using var closing = connection;
        await using var serviceClosing = serviceConnection;

        IAsyncEnumerable<ReadOnlyMemory<byte>> stream;
        using (var rented = new RentedSlices()) stream = connection.GetClient<ISlices>().StreamAsync(rented.Bytes, rented.Numbers, rented.Box, default);
        Assert.IsEmpty(service.Received);
        // Each enumeration is a call of its own.
        for (var i = 1; i <= 2; i++)
        {
            foreach (var value in await stream.ToListAsync()) AssertBytes(value);
            AssertReceived(service, i);
        }
    }

    [TestMethod]
    public async Task CallOfAnObjectDoesNotNeedTheArray()
    {
        var service = new SliceService();
        var (serviceConnection, connection) = Connect(service);
        await using var closing = connection;
        await using var serviceClosing = serviceConnection;
        Task<ISliceObject> opening;
        using (var rented = new RentedSlices()) opening = connection.GetClient<ISlices>().OpenAsync(rented.Bytes, rented.Numbers, rented.Box, default);
        await using var item = await opening;
        Task call;
        using (JsonRpcGroup.Begin())
        {
            using (var rented = new RentedSlices()) call = item.SendAsync(rented.Bytes, rented.Numbers, rented.Box, default);
            Assert.HasCount(1, service.Received);
        }
        await call;
        using (var rented = new RentedSlices()) call = item.SendAsync(rented.Bytes, rented.Numbers, rented.Box, default);
        await call;
        AssertReceived(service, 3);
    }

    [TestMethod]
    [DataRow(TransportKind.WebSocket)]
    [DataRow(TransportKind.ContentLength)]
    [DataRow(TransportKind.Lines)]
    public async Task ServiceKeepsWhatItGets(TransportKind kind)
    {
        // The transport uses its buffers again for each message.
        var service = new SliceService();
        var (one, two) = await TransportPair.CreateAsync(kind);
        await using var serviceConnection = new JsonRpcConnection(one);
        serviceConnection.Serve<ISlices>(service);
        serviceConnection.Start();
        await using var connection = new JsonRpcConnection(two);
        connection.Start();
        var client = connection.GetClient<ISlices>();
        for (var i = 0; i < 20; i++)
        {
            Task call;
            using (var rented = new RentedSlices()) call = client.SendAsync(rented.Bytes, rented.Numbers, rented.Box, default);
            await call;
            await client.CountAsync(new byte[Length], new int[Length]);
        }
        AssertReceived(service, 20);
        var arrays = service.Received.SelectMany(static item => new[] { item.Bytes, item.Box.Bytes }).Select(static bytes => MemoryMarshal.TryGetArray(bytes, out var segment) ? segment.Array : null).ToArray();
        Assert.HasCount(40, arrays.Distinct());
    }

    [TestMethod]
    public async Task StreamOfAServiceUsesOneArrayForAllValues()
    {
        // Values that are larger than an answer, small ones that come together, and pauses
        const int count = 600;
        var isReturned = false;
        var service = new SliceService { Stream = _ => StreamAsync() };
        var (serviceConnection, connection) = Connect(service);
        await using var closing = connection;
        await using var serviceClosing = serviceConnection;

        var values = await connection.GetClient<ISlices>().StreamAsync(default, default, new SliceBox(default, default), default).ToListAsync();
        Assert.IsTrue(isReturned);
        Assert.HasCount(count, values);
        for (var i = 0; i < count; i++)
        {
            Assert.AreEqual(GetLength(i), values[i].Length);
            Assert.IsFalse(values[i].Span.ContainsAnyExcept((byte)i), $"{i}");
        }

        static int GetLength(int i) => i % 50 == 0 ? 40_000 : i % 7 == 0 ? 9_000 : i % 100;

        async IAsyncEnumerable<ReadOnlyMemory<byte>> StreamAsync()
        {
            var array = ArrayPool<byte>.Shared.Rent(40_000);
            try
            {
                for (var i = 0; i < count; i++)
                {
                    if (i % 90 == 0) await Task.Delay(1);
                    var value = array.AsMemory(0, GetLength(i));
                    value.Span.Fill((byte)i);
                    yield return value;
                    array.AsSpan().Fill(0xEE);
                }
            }
            finally
            {
                array.AsSpan().Fill(0xEE);
                ArrayPool<byte>.Shared.Return(array);
                isReturned = true;
            }
        }
    }

    private static void AssertReceived(SliceService service, int count)
    {
        Assert.IsTrue(SpinWait.SpinUntil(() => service.Received.Count >= count, Expect.Limit));
        Assert.HasCount(count, service.Received);
        foreach (var (method, bytes, numbers, box) in service.Received)
        {
            AssertBytes(bytes, method);
            AssertBytes(box.Bytes, method);
            foreach (var values in new[] { numbers, box.Numbers })
            {
                Assert.AreEqual(Length, values.Length, method);
                for (var i = 0; i < Length; i++) Assert.AreEqual(i, values.Span[i], method);
            }
        }
    }

    private static void AssertBytes(ReadOnlyMemory<byte> bytes, string? message = null)
    {
        Assert.AreEqual(Length, bytes.Length, message);
        for (var i = 0; i < Length; i++) Assert.AreEqual((byte)i, bytes.Span[i], message);
    }

    private static (JsonRpcConnection Service, JsonRpcConnection Client) Connect(ISlices service)
    {
        var (one, two) = JsonRpcMemoryTransport.CreatePair(3, static file => ((Handle)file).Copy());
        var serviceConnection = new JsonRpcConnection(one, new JsonRpcOptions { CreateObjectPair = JsonRpcMemoryTransport.CreateObjectPair });
        serviceConnection.Serve(service);
        serviceConnection.Start();
        var connection = new JsonRpcConnection(two, new JsonRpcOptions { OpenObject = JsonRpcMemoryTransport.OpenObject });
        connection.Start();
        return (serviceConnection, connection);
    }

    /// <summary>Connects a client that does not know the contract.</summary>
    private static JsonRpcConnection CreateService<T>(T service, out JsonRpcDynamicClient client) where T : class
    {
        var (one, two) = JsonRpcMemoryTransport.CreatePair();
        var connection = new JsonRpcConnection(one);
        connection.Serve(service);
        connection.Start();
        var clientConnection = new JsonRpcConnection(two);
        clientConnection.Start();
        client = new JsonRpcDynamicClient(clientConnection);
        return connection;
    }

    /// <summary>Slices of rented arrays with the values 0, 1, 2, … It overwrites the arrays when it gives them back.</summary>
    private sealed class RentedSlices : IDisposable
    {
        private readonly byte[] _bytes = ArrayPool<byte>.Shared.Rent(Length + 7);
        private readonly int[] _numbers = ArrayPool<int>.Shared.Rent(Length + 7);

        public RentedSlices()
        {
            _bytes.AsSpan().Fill(0xEE);
            for (var i = 0; i < Length; i++)
            {
                _bytes[i + 7] = (byte)i;
                _numbers[i + 7] = i;
            }
        }

        public ReadOnlyMemory<byte> Bytes => _bytes.AsMemory(7, Length);

        public ReadOnlyMemory<int> Numbers => _numbers.AsMemory(7, Length);

        public SliceBox Box => new(Bytes, Numbers);

        public void Dispose()
        {
            _bytes.AsSpan().Fill(0xEE);
            _numbers.AsSpan().Fill(-1);
            ArrayPool<byte>.Shared.Return(_bytes);
            ArrayPool<int>.Shared.Return(_numbers);
        }
    }

    /// <summary>Sends nothing before the gate is open.</summary>
    private sealed class GatedTransport(IJsonRpcTransport inner, Task gate) : IJsonRpcTransport
    {
        public async ValueTask SendAsync(JsonRpcMessage message, CancellationToken cancellationToken)
        {
            await gate.ConfigureAwait(false);
            await inner.SendAsync(message, cancellationToken).ConfigureAwait(false);
        }

        public ValueTask<JsonRpcMessage?> ReceiveAsync(int maxBytes, CancellationToken cancellationToken) => inner.ReceiveAsync(maxBytes, cancellationToken);

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    /// <summary>Sends each call to the contract with a prefix, whatever contract the client has, and keeps the messages without it.</summary>
    private sealed class RenamingTransport(IJsonRpcTransport inner, string prefix, ConcurrentQueue<string> messages) : IJsonRpcTransport
    {
        public ValueTask SendAsync(JsonRpcMessage message, CancellationToken cancellationToken)
        {
            var json = Encoding.UTF8.GetString(message.Json.Span).Replace("test.arrays/", "/").Replace("test.memories/", "/");
            messages.Enqueue(json);
            return inner.SendAsync(new JsonRpcMessage(Encoding.UTF8.GetBytes(json.Replace("\"method\":\"/", "\"method\":\"" + prefix))), cancellationToken);
        }

        public async ValueTask<JsonRpcMessage?> ReceiveAsync(int maxBytes, CancellationToken cancellationToken)
        {
            var message = await inner.ReceiveAsync(maxBytes, cancellationToken).ConfigureAwait(false);
            if (message is { } received) messages.Enqueue(Encoding.UTF8.GetString(received.Json.Span));
            return message;
        }

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
