// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// Connects two parts of one process, for example in a test.
/// </summary>
/// <remarks>
/// It has no thread and no queue of its own: a message is read by the other side while it is sent, on the thread of the sender. Use <see cref="JsonRpcOptions.Context"/> to run the methods of a service elsewhere.
/// </remarks>
public sealed class JsonRpcMemoryTransport : IJsonRpcTransport
{
    private JsonRpcMemoryTransport()
    {
    }

    /// <summary>
    /// Creates two transports. What one sends, the other one receives. They carry no attachments.
    /// </summary>
    /// <returns>The two sides.</returns>
    public static (IJsonRpcTransport One, IJsonRpcTransport Two) CreatePair() => throw new NotImplementedException();

    /// <summary>
    /// Creates two transports that carry attachments.
    /// </summary>
    /// <param name="maxAttachments">How many attachments one message can carry.</param>
    /// <param name="copyAttachment">Makes the copy that the other side gets, as a socket does with a file descriptor. Each side disposes its own.</param>
    /// <returns>The two sides.</returns>
    public static (IJsonRpcTransport One, IJsonRpcTransport Two) CreatePair(int maxAttachments, Func<IDisposable, IDisposable> copyAttachment) => throw new NotImplementedException();

    /// <inheritdoc />
    public int MaxAttachments => throw new NotImplementedException();

    /// <inheritdoc />
    public ValueTask SendAsync(JsonRpcMessage message, CancellationToken cancellationToken) => throw new NotImplementedException();

    /// <inheritdoc />
    public ValueTask<JsonRpcMessage?> ReceiveAsync(int maxBytes, CancellationToken cancellationToken) => throw new NotImplementedException();

    /// <inheritdoc />
    public ValueTask DisposeAsync() => throw new NotImplementedException();
}
