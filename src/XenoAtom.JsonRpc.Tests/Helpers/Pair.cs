// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using XenoAtom.JsonRpc.Tests.HandWritten;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>A client and a service that are connected.</summary>
internal sealed class Pair
{
    public Pair(HandWrittenService? service = null, JsonRpcOptions? serviceOptions = null, JsonRpcOptions? clientOptions = null)
    {
        var (one, two) = JsonRpcMemoryTransport.CreatePair();
        Service = service ?? new HandWrittenService();
        ServiceConnection = new JsonRpcConnection(one, serviceOptions);
        ServiceConnection.Serve<IHandWritten>(Service);
        ServiceConnection.Start();
        ClientConnection = new JsonRpcConnection(two, clientOptions);
        ClientConnection.Start();
        Client = ClientConnection.GetClient<IHandWritten>();
    }

    public HandWrittenService Service { get; }

    public JsonRpcConnection ServiceConnection { get; }

    public JsonRpcConnection ClientConnection { get; }

    public IHandWritten Client { get; }
}
