// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// The attachments of the message that this thread writes or reads. A <see cref="System.Text.Json.Serialization.JsonConverter{T}"/> of a <see cref="JsonRpcAttachmentAttribute"/> uses it, and nothing else.
/// </summary>
/// <remarks>
/// <para>Attachments in parameters stay the property of the caller. They must stay valid until the task of the call has ended, and for a stream until its enumeration has ended, because the call can be sent again.</para>
/// <para>Those in a result or in the values of a stream are disposed after they were sent, and also when they cannot be sent.</para>
/// <para>Received ones belong to the code that gets them. The connection disposes those that nobody took, all of a message that cannot be read, and those in values of a stream that the client never asked for.</para>
/// </remarks>
public static class JsonRpcAttachments
{
    [ThreadStatic]
    private static MessageAttachments? t_written;

    [ThreadStatic]
    private static ReceivedAttachments? t_read;

    /// <summary>
    /// Adds an attachment to the message that is written.
    /// </summary>
    /// <param name="value">The attachment.</param>
    /// <returns>Its position in the message, which the converter writes into the JSON.</returns>
    /// <remarks>
    /// <para>When a message gets more attachments than <see cref="JsonRpcContractAttribute.MaxAttachments"/> or <see cref="IJsonRpcTransport.MaxAttachments"/> allows, its call fails with <see cref="JsonRpcErrorCodes.Exhausted"/>.</para>
    /// <para>The converter has to throw when the attachment cannot be sent, for example because it is already disposed. Then only this call fails. A transport that finds it later ends the connection.</para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">This thread writes no message that can have attachments.</exception>
    public static int Add(IDisposable value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return (t_written ?? throw new InvalidOperationException("This thread writes no message that can have attachments.")).Add(value);
    }

    /// <summary>
    /// Takes an attachment from the message that is read. From then on it belongs to the caller.
    /// </summary>
    /// <typeparam name="T">The type of the attachment.</typeparam>
    /// <param name="index">Its position in the message, which the converter found in the JSON.</param>
    /// <returns>The attachment.</returns>
    /// <exception cref="InvalidOperationException">This thread reads no message with attachments.</exception>
    /// <exception cref="System.Text.Json.JsonException">There is no such attachment, it was already taken, or it has another type.</exception>
    public static T Take<T>(int index) where T : class, IDisposable
        => (t_read ?? throw new InvalidOperationException("This thread reads no message with attachments.")).Take<T>(index);

    /// <summary>Gets those of the message that this thread reads.</summary>
    internal static ReceivedAttachments? Received => t_read;

    /// <summary>Lets the converters add to a message.</summary>
    /// <returns>What to set when it is written: a converter can make a call of its own.</returns>
    internal static MessageAttachments? SetWritten(MessageAttachments? attachments)
    {
        var previous = t_written;
        t_written = attachments;
        return previous;
    }

    /// <summary>Lets the converters take from a message.</summary>
    /// <returns>What to set when it is read: with the memory transport, a service can be called while another message is read.</returns>
    internal static ReceivedAttachments? SetReceived(ReceivedAttachments? attachments)
    {
        var previous = t_read;
        t_read = attachments;
        return previous;
    }
}
