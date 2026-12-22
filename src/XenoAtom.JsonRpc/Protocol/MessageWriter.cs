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

    [ThreadStatic]
    private static MessageWriter? t_cached;

    private byte[] _buffer = [];
    private int _length;

    private MessageWriter()
    {
        // The messages never go into HTML, so only what JSON itself needs is escaped.
        Json = new Utf8JsonWriter(this, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    /// <summary>Gets the writer for the next value. Bytes that are written directly need a <see cref="Utf8JsonWriter.Flush"/> before them, and a <see cref="Utf8JsonWriter.Reset()"/> after them.</summary>
    internal Utf8JsonWriter Json { get; }

    /// <summary>Gets a writer with an empty buffer. A converter can make a call while a message is written, so this thread can use several at once.</summary>
    internal static MessageWriter Rent()
    {
        var writer = t_cached ?? new MessageWriter();
        t_cached = null;
        writer._buffer = ArrayPool<byte>.Shared.Rent(InitialCapacity);
        writer._length = 0;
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

        Append("}"u8);
        return Detach();
    }

    /// <summary>Adds the members for tracing to a call that is not sent yet.</summary>
    internal static MessageBuffer AddTrace(MessageBuffer call, string traceParent, string? traceState)
    {
        var writer = Rent();
        writer._length = MessageBuffer.MaxPrefixLength;

        // Without the brace at the end.
        writer.Append(call.Memory.Span[MessageBuffer.MaxPrefixLength..^1]);
        call.Release();
        writer.AppendTextMember(",\"traceparent\":\""u8, traceParent);
        if (!string.IsNullOrEmpty(traceState)) writer.AppendTextMember(",\"tracestate\":\""u8, traceState);
        writer.Append("}"u8);
        return writer.Detach();
    }

    internal static MessageBuffer WriteResult<T>(in RequestId id, T value, JsonTypeInfo<T> type)
    {
        var writer = Rent();
        writer.AppendAnswerHead(id);
        writer.Append(",\"result\":"u8);
        JsonSerializer.Serialize(writer.Json, value, type);
        writer.Json.Flush();
        writer.Append("}"u8);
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

    private MessageBuffer Detach()
    {
        var message = new MessageBuffer(_buffer, 0, _length);
        _buffer = [];
        t_cached = this;
        return message;
    }
}
