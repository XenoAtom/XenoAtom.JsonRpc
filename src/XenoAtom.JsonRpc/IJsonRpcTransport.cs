// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// Carries messages between the two sides of a connection. It keeps their order and their limits, and does not look into them.
/// </summary>
/// <remarks>
/// A <see cref="JsonRpcConnection"/> owns its transport. It never calls <see cref="SendAsync"/> twice at the same time, and neither <see cref="ReceiveAsync"/>, but it can do both at once.
/// <see cref="IAsyncDisposable.DisposeAsync"/> can come at any time and ends both.
/// </remarks>
public interface IJsonRpcTransport : IAsyncDisposable
{
    /// <summary>Gets how many attachments one message can carry. The default is 0: a call or an answer with an attachment fails before it is sent. The connection reads this once, when it gets the transport.</summary>
    int MaxAttachments => 0;

    /// <summary>
    /// Sends a message.
    /// </summary>
    /// <param name="message">
    /// The message. Its JSON is valid until the returned task ends. The transport does not dispose its attachments: when they go to another process or to the other side of a pair, they are copied.
    /// It takes these copies, or a hold of the handles, before this method returns, because the caller of a cancelled call can dispose its attachments while the task still runs.
    /// </param>
    /// <param name="cancellationToken">Cancelled when the connection ends.</param>
    /// <returns>A task that ends when the message is on its way. After an exception the connection sends nothing more and ends.</returns>
    /// <exception cref="JsonRpcException">
    /// With <see cref="JsonRpcException.MayHaveRun"/> <see langword="false"/>: the message has certainly not left, not even a part of it, for example because the other side has closed. A call in this message goes to the next connection.
    /// After any other exception, the other side may have received the message.
    /// </exception>
    /// <remarks>
    /// After an exception the connection still calls <see cref="ReceiveAsync"/>, until it ends or one second is over, and disposes the transport then. The other side has often closed before, and its last answers and its reason are still to be read.
    /// So a transport must still return what it has already received after sending has failed.
    /// </remarks>
    ValueTask SendAsync(JsonRpcMessage message, CancellationToken cancellationToken);

    /// <summary>
    /// Receives the next message. The connection continues where the returned task ends, so the transport decides which thread reads the messages.
    /// </summary>
    /// <param name="maxBytes">The largest JSON to accept, <see cref="JsonRpcOptions.MaxMessageBytes"/>. For a larger one the transport throws a <see cref="JsonRpcException"/> with <see cref="JsonRpcErrorCodes.Exhausted"/>, without reading it into memory.</param>
    /// <param name="cancellationToken">Cancelled when the connection ends.</param>
    /// <returns>
    /// The message, or <see langword="null"/> when the other side has closed. The JSON is valid until the next call of this method, also when the transport is disposed before. So a transport needs only one buffer, and does not give it back to a pool when it is disposed.
    /// The attachments belong to the connection, which disposes those that nobody took. An exception ends the connection.
    /// </returns>
    ValueTask<JsonRpcMessage?> ReceiveAsync(int maxBytes, CancellationToken cancellationToken);
}
