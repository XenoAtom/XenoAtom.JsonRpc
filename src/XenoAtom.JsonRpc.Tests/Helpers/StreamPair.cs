// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc.Tests;

/// <summary>A client and a service with streams that are connected.</summary>
internal sealed class StreamPair
{
    public StreamPair(StreamService service, JsonRpcOptions? serviceOptions = null, JsonRpcOptions? clientOptions = null, Func<IJsonRpcTransport, IJsonRpcTransport>? wrapClient = null)
    {
        var (one, two) = JsonRpcMemoryTransport.CreatePair();
        Service = service;
        ServiceConnection = new JsonRpcConnection(one, serviceOptions);
        ServiceConnection.Serve<IStreams>(service);
        ServiceConnection.Start();
        ClientConnection = new JsonRpcConnection(wrapClient is null ? two : wrapClient(two), clientOptions);
        ClientConnection.Start();
        Client = ClientConnection.GetClient<IStreams>();
    }

    public StreamService Service { get; }

    public JsonRpcConnection ServiceConnection { get; }

    public JsonRpcConnection ClientConnection { get; }

    public IStreams Client { get; }
}
