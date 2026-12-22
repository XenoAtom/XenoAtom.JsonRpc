// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc.Tests;

/// <summary>The memory transport without a connection.</summary>
[TestClass]
public sealed class MemoryTransportTests
{
    private static readonly JsonRpcMessage s_message = new("{}"u8.ToArray());

    [TestMethod]
    public async Task SendBeforeTheEndOfThePreviousOneIsRefused()
    {
        var (one, two) = JsonRpcMemoryTransport.CreatePair();
        var first = one.SendAsync(s_message, default);
        Assert.IsFalse(first.IsCompleted);
        Assert.ThrowsExactly<InvalidOperationException>(() => { _ = one.SendAsync(s_message, default); });

        // The receiver is done with the message, but nobody has read the result of the first send.
        Assert.IsNotNull(await two.ReceiveAsync(100, default));
        var second = two.ReceiveAsync(100, default);
        Assert.IsTrue(first.IsCompleted);
        Assert.ThrowsExactly<InvalidOperationException>(() => { _ = one.SendAsync(s_message, default); });

        // The refused ones have broken nothing.
        await first;
        var third = one.SendAsync(s_message, default);
        Assert.IsNotNull(await second);
        second = two.ReceiveAsync(100, default);
        await third;

        await one.DisposeAsync();
        Assert.IsNull(await second);
    }

    [TestMethod]
    public async Task FailedSendIsReadBeforeTheEnd()
    {
        var (one, two) = JsonRpcMemoryTransport.CreatePair();
        var first = one.SendAsync(s_message, default);
        Assert.IsNotNull(await two.ReceiveAsync(100, default));
        await two.DisposeAsync();
        await Assert.ThrowsExactlyAsync<IOException>(() => first.AsTask());

        // As with a socket: a message to a side that has closed is lost.
        await one.SendAsync(s_message, default);
        Assert.IsNull(await one.ReceiveAsync(100, default));
    }
}
