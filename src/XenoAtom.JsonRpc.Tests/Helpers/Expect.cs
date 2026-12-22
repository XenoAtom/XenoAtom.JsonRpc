// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc.Tests;

internal static class Expect
{
    /// <summary>No test waits longer for something that has to happen.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    public static async Task<JsonRpcException> ErrorAsync(int code, Task task)
    {
        var exception = await Assert.ThrowsExactlyAsync<JsonRpcException>(() => task.WaitAsync(Limit));
        Assert.AreEqual(code, exception.Code, exception.ToString());
        return exception;
    }

    public static async Task CancelledAsync(Task task)
    {
        await Assert.ThrowsAsync<OperationCanceledException>(() => task.WaitAsync(Limit));
        Assert.IsTrue(task.IsCanceled);
    }
}
