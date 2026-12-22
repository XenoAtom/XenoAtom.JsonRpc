// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// The attachments of the message that this thread writes or reads. A <see cref="System.Text.Json.Serialization.JsonConverter{T}"/> of a <see cref="JsonRpcAttachmentAttribute"/> uses it, and nothing else.
/// </summary>
/// <remarks>
/// Attachments in parameters stay the property of the caller. Those in a result or in the values of a stream are disposed after they were sent. Received ones belong to the code that gets them, and those that nobody took are disposed after the call.
/// </remarks>
public static class JsonRpcAttachments
{
    /// <summary>
    /// Adds an attachment to the message that is written.
    /// </summary>
    /// <param name="value">The attachment.</param>
    /// <returns>Its position in the message, which the converter writes into the JSON.</returns>
    /// <exception cref="InvalidOperationException">This thread writes no message.</exception>
    /// <exception cref="JsonRpcException">The message cannot have more attachments, with <see cref="JsonRpcErrorCodes.Exhausted"/>.</exception>
    public static int Add(IDisposable value) => throw new NotImplementedException();

    /// <summary>
    /// Takes an attachment from the message that is read. From then on it belongs to the caller.
    /// </summary>
    /// <typeparam name="T">The type of the attachment.</typeparam>
    /// <param name="index">Its position in the message, which the converter found in the JSON.</param>
    /// <returns>The attachment.</returns>
    /// <exception cref="InvalidOperationException">This thread reads no message.</exception>
    /// <exception cref="System.Text.Json.JsonException">There is no such attachment, it was already taken, or it has another type.</exception>
    public static T Take<T>(int index) where T : class, IDisposable => throw new NotImplementedException();
}
