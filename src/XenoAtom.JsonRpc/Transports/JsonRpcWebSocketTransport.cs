// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Net.WebSockets;

namespace XenoAtom.JsonRpc;

/// <summary>
/// Sends each message as one text message of a <see cref="WebSocket"/>.
/// </summary>
public sealed class JsonRpcWebSocketTransport : IJsonRpcTransport
{
    /// <summary>
    /// Creates a transport.
    /// </summary>
    /// <param name="webSocket">The open WebSocket, of a client or of a server. The transport owns it.</param>
    public JsonRpcWebSocketTransport(WebSocket webSocket)
    {
        throw new NotImplementedException();
    }

    /// <inheritdoc />
    public ValueTask SendAsync(JsonRpcMessage message, CancellationToken cancellationToken) => throw new NotImplementedException();

    /// <inheritdoc />
    public ValueTask<JsonRpcMessage?> ReceiveAsync(int maxBytes, CancellationToken cancellationToken) => throw new NotImplementedException();

    /// <inheritdoc />
    public ValueTask DisposeAsync() => throw new NotImplementedException();
}
