// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Runtime.CompilerServices;
using XenoAtom.JsonRpc.Tests.HandWritten;

namespace XenoAtom.JsonRpc.Tests;

[TestClass]
[DoNotParallelize] // It measures the memory of the process.
public sealed class MemoryTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task IdlePairHoldsNoBuffer()
    {
        const int Count = 1_000;
        var pairs = new Pair[Count];
        pairs[0] = await CreateAsync();
        var before = GC.GetTotalMemory(forceFullCollection: true);
        for (var i = 0; i < Count; i++) pairs[i] = await CreateAsync();
        var bytes = (GC.GetTotalMemory(forceFullCollection: true) - before) / Count;
        TestContext.WriteLine($"An idle pair, both connections with their transport: {bytes} bytes");
        Assert.IsLessThan(16 * 1024, bytes);
        GC.KeepAlive(pairs);

        static async Task<Pair> CreateAsync()
        {
            var pair = new Pair();
            await Task.WhenAll(Enumerable.Range(0, 200).Select(i => pair.Client.AddAsync(i).AsTask()));
            await pair.Client.FindAsync(StateKind.Current, new Query(new string('x', 30_000)), null, new byte[20_000], default);
            return pair;
        }
    }

    [TestMethod]
    public async Task ObjectsLeaveNothingBehind()
    {
        const int Count = 1_000;
        var pair = new RoomPair(options: new JsonRpcOptions { MaxObjects = Count });
        var before = 0L;
        var references = new List<WeakReference>();
        for (var round = 0; round < 3; round++)
        {
            // The first round fills the pools and the tables.
            references = await UseAsync();
            pair.Service.Rooms.Clear();
            pair.Created.Clear();
            pair.Opened.Clear();
            var bytes = GC.GetTotalMemory(forceFullCollection: true);
            if (round > 0) Assert.IsLessThan(200_000, bytes - before, "What 1,000 objects have left.");
            before = bytes;
        }
        SpinWait.SpinUntil(() =>
        {
            GC.Collect();
            return references.TrueForAll(static reference => !reference.IsAlive);
        }, Expect.Limit);
        Assert.AreEqual(0, references.Count(static reference => reference.IsAlive));
        await pair.Client.PingAsync(default).WaitAsync(Expect.Limit);
        await pair.ClientConnection.CloseAsync().AsTask().WaitAsync(Expect.Limit);
        await pair.ServiceConnection.Completion.WaitAsync(Expect.Limit);

        [MethodImpl(MethodImplOptions.NoInlining)]
        async Task<List<WeakReference>> UseAsync()
        {
            var rooms = await Task.WhenAll(Enumerable.Range(0, Count).Select(i => pair.Client.OpenAsync("a", default))).WaitAsync(Expect.Limit);
            var sums = await Task.WhenAll(rooms.Select(static (room, i) => room.AddAsync(i, default))).WaitAsync(Expect.Limit);
            for (var i = 0; i < Count; i++) Assert.AreEqual(i, sums[i]);
            if (before > 0) TestContext.WriteLine($"An open object, both connections with their transport: {(GC.GetTotalMemory(forceFullCollection: true) - before) / Count} bytes");
            await Task.WhenAll(rooms.Select(static room => room.DisposeAsync().AsTask())).WaitAsync(Expect.Limit);
            pair.Service.AssertDisposedOnce(Count);
            return [.. pair.Service.Rooms.Select(static room => new WeakReference(room)), .. rooms.Select(static room => new WeakReference(room)), .. pair.Created.Select(static transport => new WeakReference(transport))];
        }
    }
}
