// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc.Tests;

internal sealed class Provider(Func<JsonRpcConnection> getConnection) : IJsonRpcConnectionProvider
{
    /// <summary>How often a client asked.</summary>
    public int Count;

    public JsonRpcConnection GetConnection()
    {
        Interlocked.Increment(ref Count);
        return getConnection();
    }
}
