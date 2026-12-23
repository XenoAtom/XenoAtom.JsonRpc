// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>
/// An array under a <see cref="ReadOnlyMemory{T}"/> changes while its message still waits: calls that are cancelled or fail, answers that are held back,
/// and attachments. <see cref="ReadOnlyMemoryTests"/> has the usual cases.
/// </summary>
[TestClass]
public sealed class MemoryLifetimeTests
{
    [TestMethod]
    [DataRow(0, DisplayName = "Before the call")]
    [DataRow(1, DisplayName = "While the message waits")]
    [DataRow(2, DisplayName = "After the message is sent")]
    public async Task CancellationDoesNotLeaveTheTransportReadingTheCallerArray(int when)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var copied = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new TestTransport(async message =>
        {
            if (!Encoding.UTF8.GetString(message.Json.Span).Contains("echoBytes", StringComparison.Ordinal)) return;
            entered.TrySetResult();
            await release.Task.ConfigureAwait(false);
            copied.SetResult(Encoding.UTF8.GetString(message.Json.Span));
        });
        await using var connection = new JsonRpcConnection(transport);
        connection.Start();
        using var source = new CancellationTokenSource();
        using var activity = new Activity("slices").Start();
        if (when == 0) source.Cancel();
        byte[] array = [1, 2, 3];
        var call = connection.GetClient<IMemories>().EchoBytesAsync(array, source.Token);
        Array.Fill(array, (byte)99);
        if (when != 0)
        {
            await entered.Task.WaitAsync(Expect.Limit);
            if (when == 1) source.Cancel();
            release.SetResult();
            var json = await copied.Task.WaitAsync(Expect.Limit);
            StringAssert.Contains(json, "\"value\":\"AQID\"");
            StringAssert.Contains(json, "\"traceparent\":");
            if (when == 2) source.Cancel();
        }
        await Expect.CancelledAsync(call);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FailedSendCanRetryWithoutTheCallerMemory(bool inGroup)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fail = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failed = new TestTransport(async _ =>
        {
            entered.TrySetResult();
            await fail.Task.ConfigureAwait(false);
            throw new IOException("test send failure");
        });
        await using var old = new JsonRpcConnection(failed);
        old.Start();
        var (one, two) = JsonRpcMemoryTransport.CreatePair();
        await using var service = new JsonRpcConnection(one);
        var received = new SliceService();
        service.Serve<ISlices>(received);
        service.Start();
        await using var next = new JsonRpcConnection(two);
        next.Start();
        var client = JsonRpcContract<ISlices>.Info.CreateClient(new Provider(() => old.Closed.IsCancellationRequested ? next : old));
        byte[] bytes = [1, 2, 3];
        int[] numbers = [4, 5, 6];
        Task call;
        if (inGroup)
        {
            using (JsonRpcGroup.Begin())
                call = client.SendAgainAsync(bytes, numbers, new SliceBox(bytes, numbers), default);
        }
        else
        {
            call = client.SendAgainAsync(bytes, numbers, new SliceBox(bytes, numbers), default);
        }
        Array.Fill(bytes, (byte)99);
        Array.Fill(numbers, 99);
        await entered.Task.WaitAsync(Expect.Limit);
        fail.SetResult();
        failed.End();
        await call.WaitAsync(Expect.Limit);
        var value = received.Received.Single();
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, value.Bytes.ToArray());
        CollectionAssert.AreEqual(new[] { 4, 5, 6 }, value.Numbers.ToArray());
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, value.Box.Bytes.ToArray());
    }

    [TestMethod]
    [DataRow(TransportKind.WebSocket)]
    [DataRow(TransportKind.ContentLength)]
    [DataRow(TransportKind.Lines)]
    public async Task StreamSnapshotsSurviveBlockedSendsAndAContext(TransportKind kind)
    {
        using var context = new QueueContext();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disposed = false;
        var (one, two) = await TransportPair.CreateAsync(kind);
        await using var service = new JsonRpcConnection(new GatedTransport(one, release.Task, entered), new JsonRpcOptions { Context = context });
        service.Serve<ISlices>(new SliceService { Stream = _ => Values() });
        service.Start();
        await using var client = new JsonRpcConnection(two);
        client.Start();
        var stream = client.GetClient<ISlices>().StreamAsync(default, default, new SliceBox(default, default), default);
        var reading = stream.ToListAsync().AsTask();
        await entered.Task.WaitAsync(Expect.Limit);
        release.SetResult();
        var values = await reading.WaitAsync(Expect.Limit);
        Assert.IsTrue(disposed);
        Assert.HasCount(150, values);
        for (var i = 0; i < values.Count; i++)
        {
            Assert.AreEqual(Length(i), values[i].Length);
            Assert.IsFalse(values[i].Span.ContainsAnyExcept((byte)i));
        }

        static int Length(int i) => i % 3 == 0 ? 20_000 : 100;
        async IAsyncEnumerable<ReadOnlyMemory<byte>> Values()
        {
            var buffer = new byte[20_000];
            try
            {
                for (var i = 0; i < 150; i++)
                {
                    Assert.AreEqual(context.ThreadId, Environment.CurrentManagedThreadId);
                    Array.Fill(buffer, (byte)i);
                    yield return buffer.AsMemory(0, Length(i));
                    Array.Fill(buffer, (byte)255);
                    if (i % 7 == 0) await Task.Yield();
                }
            }
            finally
            {
                Array.Fill(buffer, (byte)255);
                disposed = true;
            }
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task StreamValuesInHeldOrSplitGroupAnswersKeepTheirSnapshots(bool split)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = 0;
        var (connection, peer) = Peer.Connect(new JsonRpcOptions { MaxMessageBytes = split ? 1024 : 4096 }, isStarted: false);
        await using var closing = connection;
        connection.Serve<ISlices>(new SliceService { Stream = _ => Values() });
        connection.Serve<IMemoryHold>(new HoldService(gate.Task));
        connection.Start();
        await peer.SendAsync("""
            [{"jsonrpc":"2.0","id":1,"method":"test.slices/stream","params":["",[],{"bytes":"","numbers":[]}]},
             {"jsonrpc":"2.0","id":2,"method":"test.slices/stream","params":["",[],{"bytes":"","numbers":[]}]},
             {"jsonrpc":"2.0","id":3,"method":"test.memory-hold/wait","params":{}}]
            """);
        // Both iterators have overwritten their arrays, and the answer that waits keeps the group open.
        Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref ended) == 2 && peer.Received.Count == (split ? 1 : 0), Expect.Limit));
        gate.SetResult();
        Assert.IsTrue(SpinWait.SpinUntil(() => peer.Received.Count == (split ? 2 : 1), Expect.Limit));
        var answers = peer.Received.SelectMany(static json => JsonElement.Parse(json).EnumerateArray()).ToArray();
        foreach (var answer in answers.Where(static value => value.GetProperty("id").GetInt32() != 3))
        {
            var bytes = answer.GetProperty("result").GetProperty("values")[0].GetBytesFromBase64();
            Assert.AreEqual(500, bytes.Length);
            Assert.IsFalse(bytes.AsSpan().ContainsAnyExcept((byte)42));
        }

        async IAsyncEnumerable<ReadOnlyMemory<byte>> Values()
        {
            var array = new byte[500];
            Array.Fill(array, (byte)42);
            try
            {
                yield return array;
                await Task.CompletedTask;
            }
            finally
            {
                Array.Fill(array, (byte)99);
                Interlocked.Increment(ref ended);
            }
        }
    }

    [TestMethod]
    public async Task ReusedAttachmentArrayIsIndependentOfAQueuedSend()
    {
        var handles = new Handles();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (one, two) = JsonRpcMemoryTransport.CreatePair(3, static item => ((Handle)item).Copy());
        await using var service = new JsonRpcConnection(new GatedTransport(one, release.Task, entered, static item => ((Handle)item).Copy()));
        service.Serve<IMemoryAttachmentStream>(new AttachmentStreamService(handles));
        service.Start();
        await using var connection = new JsonRpcConnection(two);
        connection.Start();
        var reading = connection.GetClient<IMemoryAttachmentStream>().ReadAsync(default).ToListAsync().AsTask();
        await entered.Task.WaitAsync(Expect.Limit);
        release.SetResult();
        var values = await reading.WaitAsync(Expect.Limit);
        Assert.HasCount(12, values);
        for (var i = 0; i < values.Count; i++)
        {
            var item = values[i].ToArray().Single();
            Assert.AreEqual(i.ToString(), item.Name);
            Assert.AreEqual(0, item.DisposeCount);
            item.Dispose();
        }
        handles.AssertDisposedOnce();
    }

    [TestMethod]
    [DataRow("cancel")]
    [DataRow("dispose")]
    [DataRow("close")]
    public async Task ReceivedStreamMemoryOutlivesTheStreamAndConnection(string stop)
    {
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (one, two) = JsonRpcMemoryTransport.CreatePair();
        await using var service = new JsonRpcConnection(one);
        service.Serve<ISlices>(new SliceService { Stream = _ => Values() });
        service.Start();
        await using var connection = new JsonRpcConnection(two);
        connection.Start();
        using var source = new CancellationTokenSource();
        await using var enumerator = connection.GetClient<ISlices>()
            .StreamAsync(default, default, new SliceBox(default, default), source.Token).GetAsyncEnumerator();
        Assert.IsTrue(await enumerator.MoveNextAsync());
        var retained = enumerator.Current;
        if (stop == "cancel")
        {
            source.Cancel();
            await Expect.CancelledAsync(enumerator.MoveNextAsync().AsTask());
        }
        else if (stop == "dispose")
        {
            await enumerator.DisposeAsync();
        }
        else
        {
            await connection.DisposeAsync();
        }
        await ended.Task.WaitAsync(Expect.Limit);
        Assert.AreEqual(100, retained.Length);
        Assert.IsFalse(retained.Span.ContainsAnyExcept((byte)42));

        async IAsyncEnumerable<ReadOnlyMemory<byte>> Values()
        {
            var array = new byte[100];
            try
            {
                for (var i = 0; i < 200; i++)
                {
                    Array.Fill(array, (byte)(42 + i));
                    yield return array;
                }
                await Task.CompletedTask;
            }
            finally
            {
                Array.Fill(array, (byte)99);
                ended.SetResult();
            }
        }
    }

    [TestMethod]
    public async Task CancellingAnAttachmentCallKeepsTheTransportCopyAndJson()
    {
        var handles = new Handles();
        var file = handles.Create("original");
        var array = new[] { file };
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var checkedSend = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new TestTransport(message =>
        {
            if (message.Attachments.Count == 0) return ValueTask.CompletedTask;
            // A transport must copy or hold the handles before SendAsync returns, not when its task ends.
            var copy = ((Handle)message.Attachments.Single()).Copy();
            entered.SetResult();
            return SendAsync();

            async ValueTask SendAsync()
            {
                using (copy)
                {
                    await release.Task.ConfigureAwait(false);
                    Assert.AreEqual("original", copy.Name);
                    Assert.AreEqual(0, copy.DisposeCount);
                    StringAssert.Contains(Encoding.UTF8.GetString(message.Json.Span), "\"files\":[{\"$fd\":0}]");
                }
                checkedSend.SetResult();
            }
        }) { GetMaxAttachments = static () => 3 };
        await using var connection = new JsonRpcConnection(transport);
        connection.Start();
        using var source = new CancellationTokenSource();
        var call = connection.GetClient<ISlices>().ReadAsync(array, source.Token);
        Array.Clear(array);
        await entered.Task.WaitAsync(Expect.Limit);
        source.Cancel();
        await Expect.CancelledAsync(call);
        file.Dispose();
        release.SetResult();
        await checkedSend.Task.WaitAsync(Expect.Limit);
        handles.AssertDisposedOnce();
    }

    [JsonRpcContract("test.memory-hold", 1)]
    internal interface IMemoryHold
    {
        Task WaitAsync(CancellationToken cancellationToken);
    }

    private sealed class HoldService(Task gate) : IMemoryHold
    {
        public Task WaitAsync(CancellationToken cancellationToken) => gate;
    }

    [JsonRpcContract("test.memory-attachments", 1, MaxAttachments = 3, Json = typeof(SliceJson))]
    internal interface IMemoryAttachmentStream
    {
        IAsyncEnumerable<ReadOnlyMemory<Handle>> ReadAsync(CancellationToken cancellationToken);
    }

    private sealed class AttachmentStreamService(Handles handles) : IMemoryAttachmentStream
    {
        public async IAsyncEnumerable<ReadOnlyMemory<Handle>> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var array = new Handle[1];
            try
            {
                for (var i = 0; i < 12; i++)
                {
                    array[0] = handles.Create(i.ToString());
                    yield return array;
                    Array.Clear(array);
                }
                await Task.CompletedTask;
            }
            finally
            {
                Array.Clear(array);
            }
        }
    }
}
