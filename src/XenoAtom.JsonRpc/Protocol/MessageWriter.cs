// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Buffers;
using System.Buffers.Text;
using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace XenoAtom.JsonRpc;

/// <summary>
/// Writes a message into a buffer of the shared pool. Each thread keeps one writer without a buffer. When writing throws, the writer is dropped and the next one is new.
/// </summary>
internal sealed class MessageWriter : IBufferWriter<byte>
{
    private const int InitialCapacity = 1024;

    /// <summary>The most bytes that <see cref="EndValues"/> adds.</summary>
    internal const int MaxValuesTail = 20;

    /// <summary>The most bytes that <see cref="WriteGroup"/> adds to a message with attachments.</summary>
    internal const int MaxAttachmentsMember = 25;

    /// <summary>Gets the bytes of the attachment count added to a part of a group.</summary>
    internal static int GetAttachmentsMemberLength(int count)
    {
        var length = 16; // ,"attachments": and at least one digit
        while (count >= 10)
        {
            count /= 10;
            length++;
        }
        return length;
    }

    [ThreadStatic]
    private static MessageWriter? t_cached;

    private byte[] _buffer = [];
    private int _length;

    /// <summary>The token in an answer that opens a stream.</summary>
    private Range _token;

    /// <summary>The attachments, or <see langword="null"/> when the message cannot have any.</summary>
    private MessageAttachments? _attachments;
    private MessageAttachments? _previousAttachments;

    private MessageWriter()
    {
        // The messages never go into HTML, so only what JSON itself needs is escaped.
        Json = new Utf8JsonWriter(this, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    /// <summary>Gets the writer for the next value. Bytes that are written directly need a <see cref="Utf8JsonWriter.Flush"/> before them, and a <see cref="Utf8JsonWriter.Reset()"/> after them.</summary>
    internal Utf8JsonWriter Json { get; }

    /// <summary>Gets how many bytes are written.</summary>
    internal int Length => _length;

    internal int AttachmentCount => _attachments?.Count ?? 0;

    /// <summary>Gets a writer with an empty buffer. A converter can make a call while a message is written, so this thread can use several at once.</summary>
    internal static MessageWriter Rent()
    {
        var writer = t_cached ?? new MessageWriter();
        t_cached = null;
        writer._buffer = ArrayPool<byte>.Shared.Rent(InitialCapacity);
        writer._length = 0;
        writer._attachments = null;
        writer.Json.Reset();
        return writer;
    }

    /// <summary>Begins a call, without its id. See <see cref="MessageBuffer.WithId"/>.</summary>
    internal static MessageWriter BeginCall(JsonRpcMethodInfo method)
    {
        var writer = Rent();
        writer._length = MessageBuffer.MaxPrefixLength;
        writer.Append(method.CallHead);
        if (method.Parameters.Count > 0) writer.Json.WriteStartObject();
        if (method.MaxAttachments > 0)
        {
            // The generated code writes the parameters now. When it throws, this stays set until the next call, which does no harm.
            writer._attachments = new MessageAttachments(owner: null);
            writer._previousAttachments = JsonRpcAttachments.SetWritten(writer._attachments);
        }
        return writer;
    }

    /// <summary>Ends a call that was begun with <see cref="BeginCall"/>.</summary>
    internal MessageBuffer EndCall(JsonRpcMethodInfo method)
    {
        if (method.Parameters.Count > 0)
        {
            Json.WriteEndObject();
            Json.Flush();
        }

        if (_attachments is not null)
        {
            JsonRpcAttachments.SetWritten(_previousAttachments);
            _previousAttachments = null;
        }
        Append("}"u8);
        return Detach();
    }

    /// <summary>Adds the members for tracing to a call that is not sent yet.</summary>
    internal static MessageBuffer AddTrace(MessageBuffer call, string traceParent, string? traceState)
    {
        var writer = Rent();
        writer._length = MessageBuffer.MaxPrefixLength;
        writer._attachments = call.Attachments;

        // Without the brace at the end.
        writer.Append(call.Memory.Span[MessageBuffer.MaxPrefixLength..^1]);
        call.Release();
        writer.AppendTextMember(",\"traceparent\":\""u8, traceParent);
        if (!string.IsNullOrEmpty(traceState)) writer.AppendTextMember(",\"tracestate\":\""u8, traceState);
        writer.Append("}"u8);
        return writer.Detach();
    }

    /// <summary>Writes an answer.</summary>
    /// <param name="id">The id of the call.</param>
    /// <param name="value">The result.</param>
    /// <param name="type">Writes the result.</param>
    /// <param name="attachments">Gets the attachments of the result, or <see langword="null"/> when it cannot have any. When this method throws, the caller releases them.</param>
    internal static MessageBuffer WriteResult<T>(in RequestId id, T value, JsonTypeInfo<T> type, MessageAttachments? attachments)
    {
        var writer = Rent();
        writer._attachments = attachments;
        writer.AppendAnswerHead(id);
        writer.Append(",\"result\":"u8);
        writer.Serialize(value, type);
        writer.Append("}"u8);
        return writer.Detach();
    }

    /// <summary>Writes the answer of a call that returns an object. What the attachment is does not matter to the JSON.</summary>
    /// <param name="id">The id of the call.</param>
    /// <param name="attachments">The only one is the other end of the connection of the object.</param>
    internal static MessageBuffer WriteObject(in RequestId id, MessageAttachments attachments)
    {
        var writer = Rent();
        writer._attachments = attachments;
        writer.AppendAnswerHead(id);
        writer.Append(",\"result\":{\"$object\":0}}"u8);
        return writer.Detach();
    }

    /// <summary>Writes the answer of a call without a result.</summary>
    internal static MessageBuffer WriteResult(in RequestId id)
    {
        var writer = Rent();
        writer.AppendAnswerHead(id);
        writer.Append(",\"result\":null}"u8);
        return writer.Detach();
    }

    /// <summary>Writes an error.</summary>
    /// <param name="id">The id of the call, or <see langword="null"/> when it is not known.</param>
    /// <param name="error">The error. Its inner exception and <see cref="JsonRpcException.MayHaveRun"/> stay here.</param>
    internal static MessageBuffer WriteError(in RequestId? id, JsonRpcException error)
    {
        var writer = Rent();
        if (id is { } known) writer.AppendAnswerHead(known);
        else writer.Append("{\"jsonrpc\":\"2.0\",\"id\":null"u8);
        writer.Append(",\"error\":"u8);
        var json = writer.Json;
        json.WriteStartObject();
        writer.WriteErrorMembers(error);
        json.WriteEndObject();
        json.Flush();
        writer.Append("}"u8);
        return writer.Detach();
    }

    /// <summary>Writes several messages as one array. A member <c>attachments</c> tells how many belong to each of them, because their positions begin at 0 in each one.</summary>
    /// <param name="messages">The messages. Their buffers are only read.</param>
    /// <param name="owner">The connection for answers, or <see langword="null"/> for calls. See <see cref="MessageAttachments"/>.</param>
    internal static MessageBuffer WriteGroup(List<MessageBuffer> messages, JsonRpcConnection? owner)
    {
        var writer = Rent();
        writer.Append("["u8);
        for (var i = 0; i < messages.Count; i++)
        {
            if (i > 0) writer.Append(","u8);
            var json = messages[i].Memory.Span;
            if (messages[i].Attachments is not { } attachments)
            {
                writer.Append(json);
                continue;
            }

            writer.Append(json[..^1]);
            writer.Append(",\"attachments\":"u8);
            writer.AppendNumber(attachments.Count);
            writer.Append("}"u8);
            writer._attachments ??= new MessageAttachments(owner);
            foreach (var attachment in attachments.Items) writer._attachments.Add(attachment);
        }
        writer.Append("]"u8);
        return writer.Detach();
    }

    /// <summary>Begins an answer with values of a stream.</summary>
    /// <param name="id">The id of the call.</param>
    /// <param name="token">The token of the stream, for the answer that opens it.</param>
    /// <param name="attachments">Gets the attachments of the values, or <see langword="null"/> when they cannot have any.</param>
    internal static MessageWriter BeginValues(in RequestId id, long? token, MessageAttachments? attachments)
    {
        var writer = Rent();
        writer._attachments = attachments;
        writer.AppendAnswerHead(id);
        writer.Append(",\"result\":{"u8);
        if (token is { } value)
        {
            var start = writer._length;
            writer.Append("\"token\":"u8);
            writer.AppendNumber(value);
            writer.Append(","u8);
            writer._token = start..writer._length;
        }
        writer.Append("\"values\":["u8);
        return writer;
    }

    /// <summary>Adds a value. When this throws, <see cref="Truncate"/> removes what was written of it.</summary>
    internal void AppendValue<T>(T value, JsonTypeInfo<T> type, bool isFirst)
    {
        if (!isFirst) Append(","u8);
        Json.Reset();
        Serialize(value, type);
    }

    /// <summary>Removes what was written after a length. The attachments of this part are not disposed.</summary>
    internal void Truncate(int length, int attachmentCount)
    {
        _length = length;
        _attachments?.Truncate(attachmentCount);
        Json.Reset();
    }

    /// <summary>Ends an answer that was begun with <see cref="BeginValues"/>.</summary>
    /// <param name="isFirst">Whether it is the answer of the call that opened the stream.</param>
    /// <param name="isLast">Whether the stream has ended.</param>
    internal MessageBuffer EndValues(bool isFirst, bool isLast)
    {
        if (!isFirst)
        {
            Append(isLast ? "],\"finished\":true}}"u8 : "],\"finished\":false}}"u8);
            return Detach();
        }

        if (isLast)
        {
            // Without a token there is nothing more to ask for.
            var (start, length) = _token.GetOffsetAndLength(_length);
            _buffer.AsSpan((start + length).._length).CopyTo(_buffer.AsSpan(start));
            _length -= length;
        }
        Append("]}}"u8);
        return Detach();
    }

    /// <summary>Writes the last answer of a stream that has no more values.</summary>
    internal static MessageBuffer WriteNoValues(in RequestId id) => BeginValues(id, null, null).EndValues(isFirst: false, isLast: true);

    /// <summary>Gives the writer back without a message.</summary>
    internal void Drop() => Detach().Release();

    /// <summary>Writes a call that has only the token of a stream, without its id. See <see cref="MessageBuffer.WithId"/>.</summary>
    /// <param name="method">One of <see cref="EnumeratorMethods"/>.</param>
    /// <param name="token">The token, as JSON.</param>
    internal static MessageBuffer WriteTokenCall(JsonRpcMethodInfo method, ReadOnlySpan<byte> token)
    {
        var writer = Rent();
        writer._length = MessageBuffer.MaxPrefixLength;
        writer.Append(method.CallHead);
        writer.Append("{\"token\":"u8);
        writer.Append(token);
        writer.Append("}}"u8);
        return writer.Detach();
    }

    /// <summary>Writes <c>$/cancelRequest</c>.</summary>
    internal static MessageBuffer WriteCancel(long id)
    {
        var writer = Rent();
        writer.Append("{\"jsonrpc\":\"2.0\",\"method\":\"$/cancelRequest\",\"params\":{\"id\":"u8);
        writer.AppendNumber(id);
        writer.Append("}}"u8);
        return writer.Detach();
    }

    /// <summary>Writes <c>$/closed</c>.</summary>
    /// <param name="reason">The reason, or <see langword="null"/>.</param>
    /// <param name="last">The highest id of a call of the other side that was started, or 0.</param>
    internal static MessageBuffer WriteClosed(JsonRpcException? reason, long last)
    {
        var writer = Rent();
        writer.Append("{\"jsonrpc\":\"2.0\",\"method\":\"$/closed\",\"params\":"u8);
        var json = writer.Json;
        json.WriteStartObject();
        if (reason is not null) writer.WriteErrorMembers(reason);
        json.WriteNumber("last"u8, last);
        json.WriteEndObject();
        json.Flush();
        writer.Append("}"u8);
        return writer.Detach();
    }

    void IBufferWriter<byte>.Advance(int count) => _length += count;

    Memory<byte> IBufferWriter<byte>.GetMemory(int sizeHint)
    {
        EnsureFree(Math.Max(sizeHint, 1));
        return _buffer.AsMemory(_length);
    }

    Span<byte> IBufferWriter<byte>.GetSpan(int sizeHint)
    {
        EnsureFree(Math.Max(sizeHint, 1));
        return _buffer.AsSpan(_length);
    }

    private void WriteErrorMembers(JsonRpcException error)
    {
        Json.WriteNumber("code"u8, error.Code);
        Json.WriteString("message"u8, error.Message);
        if (error.Permission is null && error.Reference is null) return;
        Json.WriteStartObject("data"u8);
        if (error.Permission is not null) Json.WriteString("permission"u8, error.Permission);
        if (error.Reference is not null) Json.WriteString("reference"u8, error.Reference);
        Json.WriteEndObject();
    }

    private void AppendAnswerHead(in RequestId id)
    {
        Append("{\"jsonrpc\":\"2.0\",\"id\":"u8);
        if (id.Text is null)
        {
            AppendNumber(id.Number);
        }
        else
        {
            AppendTextMember("\""u8, id.Text);
        }
    }

    private void AppendNumber(long value)
    {
        EnsureFree(20);
        var isWritten = Utf8Formatter.TryFormat(value, _buffer.AsSpan(_length), out var count);
        Debug.Assert(isWritten);
        _length += count;
    }

    /// <summary>Writes a text after its opening quote.</summary>
    private void AppendTextMember(ReadOnlySpan<byte> head, string value)
    {
        Append(head);
        Append(JsonEncodedText.Encode(value, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).EncodedUtf8Bytes);
        Append("\""u8);
    }

    private void Append(ReadOnlySpan<byte> bytes)
    {
        EnsureFree(bytes.Length);
        bytes.CopyTo(_buffer.AsSpan(_length));
        _length += bytes.Length;
    }

    private void EnsureFree(int count)
    {
        if (_buffer.Length - _length < count) Grow(count);
    }

    private void Grow(int count)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(Math.Max(checked(_length + count), (int)Math.Min(_buffer.Length * 2L, Array.MaxLength)));
        _buffer.AsSpan(0, _length).CopyTo(buffer);
        ArrayPool<byte>.Shared.Return(_buffer);
        _buffer = buffer;
    }

    private void Serialize<T>(T value, JsonTypeInfo<T> type)
    {
        if (_attachments is null)
        {
            JsonSerializer.Serialize(Json, value, type);
        }
        else
        {
            var previous = JsonRpcAttachments.SetWritten(_attachments);
            try
            {
                JsonSerializer.Serialize(Json, value, type);
            }
            finally
            {
                JsonRpcAttachments.SetWritten(previous);
            }
        }
        Json.Flush();
    }

    private MessageBuffer Detach()
    {
        var message = new MessageBuffer(_buffer, 0, _length, _attachments is { Count: > 0 } ? _attachments : null);
        _buffer = [];
        _attachments = null;
        t_cached = this;
        return message;
    }
}
