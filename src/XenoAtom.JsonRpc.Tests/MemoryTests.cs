// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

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
}
