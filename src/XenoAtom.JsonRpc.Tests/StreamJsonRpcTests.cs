// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Runtime.CompilerServices;
using System.Text.Json;
using StreamJsonRpc;
using XenoAtom.JsonRpc.Tests.HandWritten;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>The other side is the library StreamJsonRpc: once as the client, and once as the service.</summary>
/// <remarks>
/// Lines are only tested with Newtonsoft.Json. With System.Text.Json, StreamJsonRpc 2.26 now and then loses the parameters of a call:
/// its <see cref="NewLineDelimitedMessageHandler"/> gives the buffer of a message back before the formatter has read them.
/// </remarks>
[TestClass]
public sealed class StreamJsonRpcTests
{
    /// <summary>The formatters of StreamJsonRpc: Newtonsoft.Json is its default.</summary>
    public enum Formatter
    {
        Newtonsoft,
        SystemTextJson,
    }

    [TestMethod]
    [DataRow(TransportKind.WebSocket, Formatter.Newtonsoft)]
    [DataRow(TransportKind.WebSocket, Formatter.SystemTextJson)]
    [DataRow(TransportKind.ContentLength, Formatter.Newtonsoft)]
    [DataRow(TransportKind.ContentLength, Formatter.SystemTextJson)]
    [DataRow(TransportKind.Lines, Formatter.Newtonsoft)]
    public async Task TheirClientCallsOurService(TransportKind kind, Formatter formatter)
    {
        var isCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var logged = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var texts = new TestStream<string>();
        var service = new HandWrittenService
        {
            Log = (message, category, _) =>
            {
                logged.TrySetResult($"{category}: {message}");
                return ValueTask.CompletedTask;
            },
            SetTime = static (_, _) => throw new JsonRpcException(7, "Not now") { Permission = "p" },
            Find = static (_, query, age, data, _) => Task.FromResult(age is null ? null : new State(DateTimeOffset.UnixEpoch.Add(age.Value), query.Text == "ü" && data.Length == 3)),
            GetState = async cancellationToken =>
            {
                try
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }
                finally
                {
                    isCancelled.TrySetResult();
                }
                return HandWrittenService.DefaultState;
            },
        };
        var (rpc, connection) = await ConnectAsync(kind, formatter);
        connection.Serve<IHandWritten>(service);
        connection.Serve<IStreams>(new StreamService { Texts = _ => texts });
        connection.Start();
        rpc.StartListening();

        // Parameters by name and by position.
        Assert.AreEqual(5, await rpc.InvokeWithParameterObjectAsync<int>("test.hand/add", new { left = 2, right = 3 }).WaitAsync(Expect.Limit));
        Assert.AreEqual(3, await rpc.InvokeAsync<int>("test.hand/add", 2).WaitAsync(Expect.Limit));
        await rpc.InvokeAsync("test.stream/ping").WaitAsync(Expect.Limit);
        await rpc.NotifyAsync("test.hand/log", "text", "category").WaitAsync(Expect.Limit);
        Assert.AreEqual("category: text", await logged.Task.WaitAsync(Expect.Limit));
        var state = await rpc.InvokeAsync<TheirState?>("test.hand/find", "Current", new TheirQuery("ü"), TimeSpan.FromHours(1), "AQID").WaitAsync(Expect.Limit);
        Assert.AreEqual(new TheirState(DateTimeOffset.UnixEpoch.AddHours(1), true), state);
        Assert.IsNull(await rpc.InvokeAsync<TheirState?>("test.hand/find", "Current", new TheirQuery("ü"), null, "").WaitAsync(Expect.Limit));

        // Errors.
        var error = await Assert.ThrowsExactlyAsync<RemoteInvocationException>(() => rpc.InvokeAsync("test.hand/setTime", DateTimeOffset.UnixEpoch).WaitAsync(Expect.Limit));
        Assert.AreEqual(7, error.ErrorCode);
        Assert.AreEqual("Not now", error.Message);
        // With System.Text.Json it reads the data as a type of its own, which has no permission.
        if (formatter == Formatter.Newtonsoft) Assert.Contains("\"p\"", error.ErrorData!.ToString()!);
        await Assert.ThrowsExactlyAsync<RemoteMethodNotFoundException>(() => rpc.InvokeAsync("test.hand/missing").WaitAsync(Expect.Limit));
        await Assert.ThrowsAsync<RemoteRpcException>(() => rpc.InvokeAsync("test.hand/add", "text").WaitAsync(Expect.Limit));

        // Cancelling.
        using (var cancellation = new CancellationTokenSource())
        {
            var call = rpc.InvokeWithCancellationAsync<TheirState>("test.hand/getState", null, cancellation.Token);
            Assert.AreEqual(1, await rpc.InvokeAsync<int>("test.hand/add", 0).WaitAsync(Expect.Limit));
            await cancellation.CancelAsync();
            await isCancelled.Task.WaitAsync(Expect.Limit);
            await Assert.ThrowsAsync<OperationCanceledException>(() => call.WaitAsync(Expect.Limit));
        }

        // Streams: a whole one, an empty one, and one that is left early.
        foreach (var count in (int[])[1000, 1, 0])
        {
            var stream = await rpc.InvokeAsync<IAsyncEnumerable<int>>("test.stream/count", count).WaitAsync(Expect.Limit);
            CollectionAssert.AreEqual(Enumerable.Range(1, count).ToArray(), await stream.ToListAsync());
        }
        texts.Send("first");
        await foreach (var text in await rpc.InvokeAsync<IAsyncEnumerable<string>>("test.stream/texts").WaitAsync(Expect.Limit))
        {
            Assert.AreEqual("first", text);
            break;
        }
        await texts.Disposed.Task.WaitAsync(Expect.Limit);

        rpc.Dispose();
        await connection.Completion.WaitAsync(Expect.Limit).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    [TestMethod]
    [DataRow(TransportKind.WebSocket, Formatter.Newtonsoft)]
    [DataRow(TransportKind.WebSocket, Formatter.SystemTextJson)]
    [DataRow(TransportKind.ContentLength, Formatter.Newtonsoft)]
    [DataRow(TransportKind.ContentLength, Formatter.SystemTextJson)]
    [DataRow(TransportKind.Lines, Formatter.Newtonsoft)]
    public async Task OurClientCallsTheirService(TransportKind kind, Formatter formatter)
    {
        var service = new TheirService();
        var (rpc, connection) = await ConnectAsync(kind, formatter);
        rpc.AddLocalRpcMethod("test.hand/add", service.Add);
        rpc.AddLocalRpcMethod("test.hand/setTime", service.SetTime);
        rpc.AddLocalRpcMethod("test.hand/log", service.Log);
        rpc.AddLocalRpcMethod("test.hand/find", service.Find);
        rpc.AddLocalRpcMethod("test.hand/getState", service.GetStateAsync);
        rpc.AddLocalRpcMethod("test.stream/count", service.CountAsync);
        rpc.AddLocalRpcMethod("test.stream/texts", service.TextsAsync);
        rpc.StartListening();
        connection.Start();
        var client = connection.GetClient<IHandWritten>();
        var streams = connection.GetClient<IStreams>();

        Assert.AreEqual(5, await client.AddAsync(2, 3));
        await client.LogAsync("text", "category", default);
        Assert.AreEqual("category: text", await service.Logged.Task.WaitAsync(Expect.Limit));
        Assert.AreEqual(new State(DateTimeOffset.UnixEpoch.AddHours(1), true), await client.FindAsync(StateKind.Current, new Query("ü"), TimeSpan.FromHours(1), [1, 2, 3], default).WaitAsync(Expect.Limit));
        Assert.IsNull(await client.FindAsync(StateKind.Current, new Query("ü"), null, [], default).WaitAsync(Expect.Limit));

        // Errors: one that they throw on purpose, any other exception, and a method that they do not have.
        Assert.AreEqual("Not now", (await Expect.ErrorAsync(7, client.SetTimeAsync(DateTimeOffset.UnixEpoch, default))).Message);
        Assert.AreEqual("Broken", (await Expect.ErrorAsync(-32000, client.AddAsync(-1).AsTask())).Message);
        await Expect.ErrorAsync(JsonRpcErrorCodes.MethodNotFound, streams.PingAsync(default));

        // Cancelling.
        using (var cancellation = new CancellationTokenSource())
        {
            var call = client.GetStateAsync(cancellation.Token);
            await service.IsWaiting.Task.WaitAsync(Expect.Limit);
            await cancellation.CancelAsync();
            await Expect.CancelledAsync(call);
            await service.IsCancelled.Task.WaitAsync(Expect.Limit);
        }

        // Streams: a whole one, an empty one, one that is left early, and one that fails.
        foreach (var count in (int[])[1000, 1, 0]) CollectionAssert.AreEqual(Enumerable.Range(1, count).ToArray(), await streams.CountAsync(count, default).ToListAsync());
        await foreach (var text in streams.TextsAsync(default))
        {
            Assert.AreEqual("first", text);
            break;
        }
        await service.IsStreamDisposed.Task.WaitAsync(Expect.Limit);
        Assert.AreEqual("Broken", (await Expect.ErrorAsync(-32000, streams.CountAsync(-1, default).ToListAsync().AsTask())).Message);

        await connection.CloseAsync().AsTask().WaitAsync(Expect.Limit);
        await rpc.Completion.WaitAsync(Expect.Limit);
    }

    private static async Task<(StreamJsonRpc.JsonRpc Theirs, JsonRpcConnection Ours)> ConnectAsync(TransportKind kind, Formatter formatter)
    {
        IJsonRpcMessageTextFormatter textFormatter = formatter == Formatter.Newtonsoft
            ? new JsonMessageFormatter { JsonSerializer = { ContractResolver = new Newtonsoft.Json.Serialization.CamelCasePropertyNamesContractResolver() } }
            : new SystemTextJsonFormatter { JsonSerializerOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web) };
        switch (kind)
        {
            case TransportKind.WebSocket:
            {
                var (theirs, ours) = await TransportPair.CreateWebSocketsAsync();
                return (new StreamJsonRpc.JsonRpc(new WebSocketMessageHandler(theirs, textFormatter)), new JsonRpcConnection(new JsonRpcWebSocketTransport(ours)));
            }
            case TransportKind.ContentLength:
            {
                var (theirs, ours) = await TransportPair.CreateSocketsAsync();
                return (new StreamJsonRpc.JsonRpc(new HeaderDelimitedMessageHandler(theirs, textFormatter)), new JsonRpcConnection(new JsonRpcStreamTransport(ours, ours, JsonRpcFraming.ContentLength)));
            }
            default:
            {
                var (theirs, ours) = await TransportPair.CreateNamedPipeAsync();
                return (new StreamJsonRpc.JsonRpc(new NewLineDelimitedMessageHandler(theirs, theirs, textFormatter)), new JsonRpcConnection(new JsonRpcStreamTransport(ours, ours, JsonRpcFraming.Lines)));
            }
        }
    }

    public sealed record TheirState(DateTimeOffset Now, bool IsSynchronized);

    public sealed record TheirQuery(string Text, int Maximum = 10);

    /// <summary>The names of the parameters are those of the contract, because our client sends them by name.</summary>
    private sealed class TheirService
    {
        public TaskCompletionSource<string> Logged { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource IsWaiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource IsCancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource IsStreamDisposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Add(int left, int right) => left < 0 ? throw new InvalidOperationException("Broken") : left + right;

        public void SetTime(DateTimeOffset time) => throw new LocalRpcException("Not now") { ErrorCode = 7 };

        public void Log(string message, string? category) => Logged.TrySetResult($"{category}: {message}");

        public TheirState? Find(string kind, TheirQuery query, TimeSpan? age, string data) => age is null ? null : new TheirState(DateTimeOffset.UnixEpoch.Add(age.Value), kind == "Current" && query.Text == "ü" && data == "AQID");

        public async Task<TheirState> GetStateAsync(CancellationToken cancellationToken)
        {
            IsWaiting.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            finally
            {
                IsCancelled.TrySetResult();
            }
            return new TheirState(default, false);
        }

        public async IAsyncEnumerable<int> CountAsync(int count, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            if (count < 0) throw new InvalidOperationException("Broken");
            for (var i = 1; i <= count; i++) yield return i;
        }

        public async IAsyncEnumerable<string> TextsAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            try
            {
                yield return "first";
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            finally
            {
                IsStreamDisposed.TrySetResult();
            }
        }
    }
}
