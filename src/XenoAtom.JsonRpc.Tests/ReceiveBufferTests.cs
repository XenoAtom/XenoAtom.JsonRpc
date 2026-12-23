// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc.Tests;

/// <summary>The buffer that the transports for WebSockets and streams share.</summary>
[TestClass]
public sealed class ReceiveBufferTests
{
    [TestMethod]
    public void IsOnlyLargeWhileItHasToBe()
    {
        var buffer = new ReceiveBuffer();
        var idle = buffer.GetSpace(1).Length;
        Assert.IsLessThanOrEqualTo(4096, idle);

        // A large message and the first bytes of the next one.
        Add(buffer, 100_000, 100_003);
        buffer.Read(100_000);
        Assert.AreEqual(3, buffer.Length);
        var next = buffer.Unread.ToArray();

        // The next receive waits with the small buffer, and the first bytes are still there.
        Assert.AreEqual(idle - 3, buffer.GetSpace(buffer.Length + 1).Length);
        CollectionAssert.AreEqual(next, buffer.Unread.ToArray());
    }

    [TestMethod]
    public void KeepsTheUnreadBytesWhenItMovesOrGrows()
    {
        var random = new Random(1);
        var buffer = new ReceiveBuffer();
        var expected = new List<byte>();
        for (var i = 0; i < 20_000; i++)
        {
            var needed = buffer.Length + random.Next(1, random.Next(3) == 0 ? 20_000 : 100);
            var space = buffer.GetSpace(needed);
            Assert.IsGreaterThanOrEqualTo(needed, buffer.Length + space.Length);
            space = space[..random.Next(0, Math.Min(space.Length, 6000) + 1)];
            random.NextBytes(space.Span);
            expected.AddRange(space.Span);
            buffer.Add(space.Length);

            var count = random.Next(4) == 0 ? buffer.Length : random.Next(0, buffer.Length + 1);
            buffer.Read(count);
            expected.RemoveRange(0, count);
            Assert.IsTrue(buffer.Unread.Span.SequenceEqual(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(expected)));
        }
    }

    private static void Add(ReceiveBuffer buffer, int needed, int length)
    {
        while (buffer.Length < length)
        {
            var space = buffer.GetSpace(Math.Max(needed, buffer.Length + 1));
            space = space[..Math.Min(space.Length, length - buffer.Length)];
            Random.Shared.NextBytes(space.Span);
            buffer.Add(space.Length);
        }
    }
}
