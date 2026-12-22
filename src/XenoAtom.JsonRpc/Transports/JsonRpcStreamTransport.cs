// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// Sends messages through streams, for example the pipes of a process.
/// </summary>
public sealed class JsonRpcStreamTransport : IJsonRpcTransport
{
    /// <summary>
    /// Creates a transport.
    /// </summary>
    /// <param name="input">The stream to read from. The transport owns it.</param>
    /// <param name="output">The stream to write to. The transport owns it. It can be the same as <paramref name="input"/>.</param>
    /// <param name="framing">How to find the end of a message. Both sides must use the same.</param>
    public JsonRpcStreamTransport(Stream input, Stream output, JsonRpcFraming framing)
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
