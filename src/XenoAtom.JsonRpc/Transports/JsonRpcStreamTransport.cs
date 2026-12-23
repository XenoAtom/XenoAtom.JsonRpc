// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Buffers;
using System.Buffers.Text;
using System.Diagnostics;

namespace XenoAtom.JsonRpc;

/// <summary>
/// Sends messages through streams, for example the pipes of a process.
/// </summary>
/// <remarks>
/// Nothing else may write to the streams. A service that uses its standard output for messages writes its log to the standard error.
/// </remarks>
public sealed class JsonRpcStreamTransport : IJsonRpcTransport
{
    /// <summary>The limit for all lines before a message, with <see cref="JsonRpcFraming.ContentLength"/>.</summary>
    private const int MaxHeaderLength = 1024;

    /// <summary>The space for what <see cref="WriteFrame"/> adds to a message.</summary>
    private const int MaxFrameLength = 40;

    private static readonly SearchValues<byte> s_headerNameBytes = SearchValues.Create("-0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz"u8);

    private readonly Stream _input;
    private readonly Stream _output;
    private readonly JsonRpcFraming _framing;
    private readonly ReceiveBuffer _received = new();

    // A stream may not be disposed on one thread while another one starts to use it. An anonymous pipe hangs forever then on Unix (https://github.com/dotnet/runtime/issues/139352).
    // So each read, write and disposal starts under the lock of its direction. A read or write that has started ends when the stream is disposed.
    private readonly Lock _inputGate = new();
    private readonly Lock _outputGate = new();

    /// <summary>How many of the unread bytes are known to contain no line break, with <see cref="JsonRpcFraming.Lines"/>.</summary>
    private int _searchedLength;

    /// <summary>The length of the message whose header has been read, with <see cref="JsonRpcFraming.ContentLength"/>.</summary>
    private int? _contentLength;

    /// <summary>
    /// Creates a transport.
    /// </summary>
    /// <param name="input">The stream to read from. The transport owns it.</param>
    /// <param name="output">The stream to write to. The transport owns it. It can be the same as <paramref name="input"/>.</param>
    /// <param name="framing">How to find the end of a message. Both sides must use the same.</param>
    /// <exception cref="ArgumentException"><paramref name="input"/> cannot be read, or <paramref name="output"/> cannot be written.</exception>
    public JsonRpcStreamTransport(Stream input, Stream output, JsonRpcFraming framing)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        if (!input.CanRead) throw new ArgumentException("The stream cannot be read.", nameof(input));
        if (!output.CanWrite) throw new ArgumentException("The stream cannot be written.", nameof(output));
        if (framing is not (JsonRpcFraming.ContentLength or JsonRpcFraming.Lines)) throw new ArgumentOutOfRangeException(nameof(framing), framing, null);
        _input = input;
        _output = output;
        _framing = framing;
    }

    /// <summary>How long a disposal waits for a stream that blocks the thread instead of returning a task. Its disposal may be what ends this.</summary>
    internal TimeSpan StartLimit { get; init; } = TimeSpan.FromSeconds(1);

    /// <inheritdoc />
    public async ValueTask SendAsync(JsonRpcMessage message, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // One write, so that the other side does not wake up for a part of a message.
        var buffer = ArrayPool<byte>.Shared.Rent(message.Json.Length + MaxFrameLength);
        var length = WriteFrame(message.Json.Span, buffer);
        await StartWrite(buffer.AsMemory(0, length), cancellationToken).ConfigureAwait(false);
        await StartFlush(cancellationToken).ConfigureAwait(false);
        // Not after an exception: the stream may still read it.
        ArrayPool<byte>.Shared.Return(buffer);
    }

    /// <inheritdoc />
    /// <remarks>A receive from the standard input of the own process ends only when something arrives or the other side closes it, because .NET cannot cancel it.</remarks>
    public async ValueTask<JsonRpcMessage?> ReceiveAsync(int maxBytes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        while (true)
        {
            if (_framing == JsonRpcFraming.Lines ? TryReadLine(maxBytes, out var json) : TryReadContent(maxBytes, out json)) return new JsonRpcMessage(json);

            var count = await StartRead(_received.GetSpace(_contentLength ?? _received.Length + 1), cancellationToken).ConfigureAwait(false);
            if (count == 0)
            {
                if (_received.Length == 0 && _contentLength is null) return null;
                throw new EndOfStreamException("The stream has ended in the middle of a message.");
            }
            _received.Add(count);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        try
        {
            // The other side reads its end after the last message.
            await StartDispose(_output).ConfigureAwait(false);
        }
        finally
        {
            if (!ReferenceEquals(_input, _output)) await StartDispose(_input).ConfigureAwait(false);
        }
    }

    private ValueTask<int> StartRead(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        lock (_inputGate) return _input.ReadAsync(buffer, cancellationToken);
    }

    private ValueTask StartWrite(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
    {
        lock (_outputGate) return _output.WriteAsync(bytes, cancellationToken);
    }

    private Task StartFlush(CancellationToken cancellationToken)
    {
        lock (_outputGate) return _output.FlushAsync(cancellationToken);
    }

    private ValueTask StartDispose(Stream stream)
    {
        // Both locks when one stream has both directions.
        var hasInput = ReferenceEquals(stream, _input) && _inputGate.TryEnter(StartLimit);
        var hasOutput = ReferenceEquals(stream, _output) && _outputGate.TryEnter(StartLimit);
        try
        {
            return stream.DisposeAsync();
        }
        finally
        {
            if (hasOutput) _outputGate.Exit();
            if (hasInput) _inputGate.Exit();
        }
    }

    private int WriteFrame(ReadOnlySpan<byte> json, Span<byte> destination)
    {
        if (_framing == JsonRpcFraming.Lines)
        {
            json.CopyTo(destination);
            // A converter of the user can write formatted JSON. Outside of a string a line break is white space, and inside it is always escaped.
            destination[..json.Length].Replace((byte)'\n', (byte)' ');
            destination[..json.Length].Replace((byte)'\r', (byte)' ');
            destination[json.Length] = (byte)'\n';
            return json.Length + 1;
        }

        var name = "Content-Length: "u8;
        name.CopyTo(destination);
        var isWritten = Utf8Formatter.TryFormat(json.Length, destination[name.Length..], out var digitCount);
        Debug.Assert(isWritten);
        var headerLength = name.Length + digitCount;
        "\r\n\r\n"u8.CopyTo(destination[headerLength..]);
        headerLength += 4;
        json.CopyTo(destination[headerLength..]);
        return headerLength + json.Length;
    }

    /// <summary>Reads the next line that is not empty, if all of it has arrived.</summary>
    private bool TryReadLine(int maxBytes, out ReadOnlyMemory<byte> json)
    {
        while (true)
        {
            var unread = _received.Unread;
            var length = unread.Span[_searchedLength..].IndexOf((byte)'\n');
            if (length < 0)
            {
                // The last byte can be the first half of a line break.
                if (unread.Length - 1 > maxBytes) throw JsonRpcException.CreateTooLarge();
                _searchedLength = unread.Length;
                json = default;
                return false;
            }

            length += _searchedLength;
            _searchedLength = 0;
            _received.Read(length + 1);
            json = unread[..length];
            if (json.Span is [.., (byte)'\r']) json = json[..^1];
            if (json.Length > maxBytes) throw JsonRpcException.CreateTooLarge();
            if (!json.IsEmpty) return true;
        }
    }

    /// <summary>Reads the next message behind its header, if all of it has arrived.</summary>
    private bool TryReadContent(int maxBytes, out ReadOnlyMemory<byte> json)
    {
        json = default;
        _contentLength ??= ReadHeader(maxBytes);
        if (_contentLength is not { } length || _received.Length < length) return false;

        json = _received.Unread[..length];
        _received.Read(length);
        _contentLength = null;
        return true;
    }

    /// <summary>Reads the lines before a message.</summary>
    /// <returns>The length of the message, or <see langword="null"/> when not all lines have arrived.</returns>
    private int? ReadHeader(int maxBytes)
    {
        var rest = _received.Unread.Span;
        ulong? contentLength = null;
        while (rest.IndexOf((byte)'\n') is >= 0 and var length)
        {
            var line = rest[..length];
            rest = rest[(length + 1)..];
            CheckHeaderLength(_received.Length - rest.Length);
            if (line is [.., (byte)'\r']) line = line[..^1];
            if (line.IsEmpty)
            {
                if (contentLength is not { } value) throw new InvalidDataException("A message has no Content-Length.");
                if (value > (ulong)maxBytes) throw JsonRpcException.CreateTooLarge();
                _received.Read(_received.Length - rest.Length);
                return (int)value;
            }

            var nameLength = line.IndexOf((byte)':');
            if (nameLength <= 0 || line[..nameLength].ContainsAnyExcept(s_headerNameBytes)) throw new InvalidDataException("There is something else before a message than its header. Both sides must use the same framing, and nothing else may write to the stream.");
            // There can be others, such as Content-Type.
            if (!System.Text.Ascii.EqualsIgnoreCase(line[..nameLength], "Content-Length"u8)) continue;
            var text = line[(nameLength + 1)..].Trim(" \t"u8);
            if (contentLength is not null || !Utf8Parser.TryParse(text, out ulong number, out var digitCount) || digitCount != text.Length) throw new InvalidDataException("The Content-Length of a message is wrong.");
            contentLength = number;
        }

        CheckHeaderLength(_received.Length);
        return null;
    }

    private static void CheckHeaderLength(int length)
    {
        if (length > MaxHeaderLength) throw new InvalidDataException($"The header of a message is longer than {MaxHeaderLength} bytes.");
    }
}
