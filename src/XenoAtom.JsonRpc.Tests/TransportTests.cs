// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Collections.Concurrent;
using System.Diagnostics;
using XenoAtom.JsonRpc.Tests.HandWritten;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>What all transports between processes have in common, over real pipes and sockets.</summary>
[TestClass]
public sealed class TransportTests
{
    [TestMethod]
    [DataRow(TransportKind.WebSocket)]
    [DataRow(TransportKind.ContentLength)]
    [DataRow(TransportKind.Lines)]
    public async Task CallsStreamsAndErrors(TransportKind kind)
    {
        var (serviceConnection, clientConnection) = await ConnectAsync(kind, new HandWrittenService { GetState = static _ => throw new JsonRpcException(7, "Not now") }, new StreamService());
        var client = clientConnection.GetClient<IHandWritten>();
        var streams = clientConnection.GetClient<IStreams>();

        async Task RunAsync(int seed)
        {
            for (var i = 0; i < 50; i++)
            {
                Assert.AreEqual(seed + i, await client.AddAsync(seed, i));
                Assert.AreEqual("Not now", (await Expect.ErrorAsync(7, client.GetStateAsync(default))).Message);
                var count = 0;
                await foreach (var value in streams.CountAsync(100, default)) Assert.AreEqual(++count, value);
                Assert.AreEqual(100, count);
            }
        }

        await Task.WhenAll(Enumerable.Range(0, 8).Select(seed => Task.Run(() => RunAsync(seed * 1000)))).WaitAsync(Expect.Limit);
        await clientConnection.CloseAsync();
        await clientConnection.Completion.WaitAsync(Expect.Limit);
        await serviceConnection.Completion.WaitAsync(Expect.Limit);
    }

    [TestMethod]
    [DataRow(TransportKind.WebSocket)]
    [DataRow(TransportKind.ContentLength)]
    [DataRow(TransportKind.Lines)]
    public async Task MessagesOfEachLengthArrive(TransportKind kind)
    {
        const int MaxBytes = 100_000;
        var (one, two) = await TransportPair.CreateAsync(kind);
        // Around the sizes of the buffers, and each length directly after a long and after a short message.
        int[] lengths = [2, MaxBytes, 3, .. Enumerable.Range(4050, 60), MaxBytes, .. Enumerable.Range(8180, 20), 2, .. Enumerable.Range(16370, 20), 125, 126, 65535, 65536, MaxBytes, 2];

        var sending = Task.Run(async () =>
        {
            foreach (var length in lengths) await one.SendAsync(new JsonRpcMessage(CreateJson(length)), default);
        });
        foreach (var length in lengths)
        {
            var message = await two.ReceiveAsync(MaxBytes, default).AsTask().WaitAsync(Expect.Limit);
            Assert.IsTrue(CreateJson(length).AsSpan().SequenceEqual(message!.Value.Json.Span), $"Length {length}");
            Assert.IsEmpty(message.Value.Attachments);
        }
        await sending;

        // One byte more is refused.
        sending = Task.Run(() => one.SendAsync(new JsonRpcMessage(CreateJson(MaxBytes + 1)), default).AsTask());
        await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, two.ReceiveAsync(MaxBytes, default).AsTask());
        await Task.WhenAll(one.DisposeAsync().AsTask(), two.DisposeAsync().AsTask()).WaitAsync(Expect.Limit);
        await sending.WaitAsync(Expect.Limit).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    [TestMethod]
    [DataRow(TransportKind.WebSocket)]
    [DataRow(TransportKind.ContentLength)]
    [DataRow(TransportKind.Lines)]
    public async Task MessageIsValidUntilTheNextReceive(TransportKind kind)
    {
        var (one, two) = await TransportPair.CreateAsync(kind);
        // A named pipe has no buffer, so nobody waits for the second message.
        var sending = Task.Run(async () =>
        {
            await one.SendAsync(new JsonRpcMessage(CreateJson(5000)), default);
            await one.SendAsync(new JsonRpcMessage(CreateJson(200)), default);
        });
        var message = await two.ReceiveAsync(10_000, default).AsTask().WaitAsync(Expect.Limit);
        await Task.WhenAll(one.DisposeAsync().AsTask(), two.DisposeAsync().AsTask()).WaitAsync(Expect.Limit);
        await sending.WaitAsync(Expect.Limit).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        // Neither the end nor somebody else who uses the pool has changed it.
        var others = Enumerable.Range(0, 10).Select(_ => System.Buffers.ArrayPool<byte>.Shared.Rent(8192)).ToArray();
        foreach (var other in others) other.AsSpan().Clear();
        Assert.IsTrue(CreateJson(5000).AsSpan().SequenceEqual(message!.Value.Json.Span));
    }

    [TestMethod]
    [DataRow(TransportKind.WebSocket)]
    [DataRow(TransportKind.ContentLength)]
    [DataRow(TransportKind.Lines)]
    public async Task ReasonOfARefusalArrivesWhileTheClientCalls(TransportKind kind)
    {
        for (var round = 0; round < 100; round++)
        {
            var (service, client) = await TransportPair.CreateAsync(kind);
            var clientConnection = new JsonRpcConnection(client);
            clientConnection.Start();
            var contract = clientConnection.GetClient<IHandWritten>();
            var calls = Task.Run(() => Task.WhenAll(Enumerable.Range(0, 5).Select(i => contract.AddAsync(i).AsTask())));
            var serviceConnection = new JsonRpcConnection(service);
            serviceConnection.Serve<IHandWritten>(new HandWrittenService { Add = static async (_, _, cancellationToken) => { await Task.Delay(Timeout.Infinite, cancellationToken); return 0; } });
            // When it is not started, the calls are lost on their way.
            if (round % 2 == 0) serviceConnection.Start();
            await serviceConnection.CloseAsync(new JsonRpcException(JsonRpcErrorCodes.Denied, "No") { Permission = "p" }).AsTask().WaitAsync(Expect.Limit);

            Assert.AreEqual("p", (await Expect.ErrorAsync(JsonRpcErrorCodes.Denied, calls)).Permission);
            Assert.AreEqual("p", (await Expect.ErrorAsync(JsonRpcErrorCodes.Denied, clientConnection.Completion)).Permission);
        }
    }

    [TestMethod]
    [DataRow(TransportKind.WebSocket)]
    [DataRow(TransportKind.ContentLength)]
    [DataRow(TransportKind.Lines)]
    public async Task WhatWasSentBeforeTheEndArrives(TransportKind kind)
    {
        var received = new ConcurrentQueue<string>();
        var (serviceConnection, clientConnection) = await ConnectAsync(kind, new HandWrittenService
        {
            Log = (message, _, _) =>
            {
                received.Enqueue(message);
                return ValueTask.CompletedTask;
            },
        });
        var client = clientConnection.GetClient<IHandWritten>();
        var text = new string('x', 10_000);
        var calls = Enumerable.Range(0, 60).Select(i => client.LogAsync(i + text, null, default).AsTask()).ToArray();
        await clientConnection.CloseAsync().AsTask().WaitAsync(Expect.Limit);
        await Task.WhenAll(calls).WaitAsync(Expect.Limit);
        await serviceConnection.Completion.WaitAsync(Expect.Limit);
        CollectionAssert.AreEqual(Enumerable.Range(0, 60).Select(i => i + text).ToArray(), received);
    }

    [TestMethod]
    [DataRow(TransportKind.WebSocket)]
    [DataRow(TransportKind.ContentLength)]
    [DataRow(TransportKind.Lines)]
    public async Task ReasonOfATooLargeMessageArrives(TransportKind kind)
    {
        var (service, client) = await TransportPair.CreateAsync(kind);
        var serviceConnection = new JsonRpcConnection(service, new JsonRpcOptions { MaxMessageBytes = 1024 });
        serviceConnection.Serve<IHandWritten>(new HandWrittenService());
        serviceConnection.Start();
        var clientConnection = new JsonRpcConnection(client);
        clientConnection.Start();

        var exception = await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, clientConnection.GetClient<IHandWritten>().FindAsync(StateKind.Current, new Query(new string('x', 50_000)), null, [], default));
        Assert.AreEqual("The message is too large", exception.Message);
        await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, serviceConnection.Completion);
        await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, clientConnection.Completion);
    }

    [TestMethod]
    [DataRow(TransportKind.WebSocket)]
    [DataRow(TransportKind.ContentLength)]
    [DataRow(TransportKind.Lines)]
    public async Task DisposeEndsAReceiveAndASendThatWait(TransportKind kind)
    {
        var (one, two) = await TransportPair.CreateAsync(kind);
        using var end = new CancellationTokenSource();
        var receiving = one.ReceiveAsync(1000, end.Token).AsTask();
        // The other side reads nothing.
        var sending = Task.Run(async () =>
        {
            while (true) await one.SendAsync(new JsonRpcMessage(CreateJson(60_000)), end.Token);
        });
        await Task.Delay(100);
        Assert.IsFalse(receiving.IsCompleted);
        Assert.IsFalse(sending.IsCompleted);

        // As a connection does it.
        var watch = Stopwatch.StartNew();
        await end.CancelAsync();
        await one.DisposeAsync().AsTask().WaitAsync(Expect.Limit);
        await Task.WhenAll(receiving, sending).WaitAsync(Expect.Limit).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        Assert.IsTrue(receiving.IsCompleted);
        Assert.IsTrue(sending.IsFaulted || sending.IsCanceled);
        Assert.IsLessThan(TimeSpan.FromSeconds(10), watch.Elapsed);
        await two.DisposeAsync().AsTask().WaitAsync(Expect.Limit);
    }

    private static async Task<(JsonRpcConnection Service, JsonRpcConnection Client)> ConnectAsync(TransportKind kind, HandWrittenService service, StreamService? streams = null)
    {
        var (serviceTransport, clientTransport) = await TransportPair.CreateAsync(kind);
        var serviceConnection = new JsonRpcConnection(serviceTransport);
        serviceConnection.Serve<IHandWritten>(service);
        if (streams is not null) serviceConnection.Serve<IStreams>(streams);
        serviceConnection.Start();
        var clientConnection = new JsonRpcConnection(clientTransport);
        clientConnection.Start();
        return (serviceConnection, clientConnection);
    }

    /// <summary>Creates a JSON string of exactly this length, whose content depends on it.</summary>
    private static byte[] CreateJson(int length)
    {
        var json = new byte[length];
        for (var i = 0; i < length; i++) json[i] = (byte)('a' + (i + length) % 26);
        json[0] = json[^1] = (byte)'"';
        return json;
    }
}
