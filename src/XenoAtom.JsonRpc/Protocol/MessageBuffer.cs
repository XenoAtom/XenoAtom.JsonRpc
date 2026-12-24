// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Buffers;
using System.Buffers.Text;
using System.Diagnostics;
using System.Numerics;

namespace XenoAtom.JsonRpc;

/// <summary>
/// A message that is written, in a buffer of the shared pool. A call is written without its beginning, so that it can get another id for another connection: there is space for it.
/// </summary>
/// <param name="array">The buffer.</param>
/// <param name="start">Where the message begins.</param>
/// <param name="end">Where the message ends.</param>
/// <param name="attachments">What the JSON refers to, or <see langword="null"/>.</param>
internal readonly struct MessageBuffer(byte[] array, int start, int end, MessageAttachments? attachments = null)
{
    /// <summary>The place of a message in a queue, which has up to twice as many places as it needs, and the header of the array.</summary>
    private const int Overhead = 104;

    /// <summary>The space for the beginning of a call.</summary>
    internal const int MaxPrefixLength = 48;

    private static ReadOnlySpan<byte> NotificationPrefix => "{\"jsonrpc\":\"2.0\""u8;

    private static ReadOnlySpan<byte> CallPrefix => "{\"jsonrpc\":\"2.0\",\"id\":"u8;

    internal byte[] Array { get; } = array;

    internal MessageAttachments? Attachments { get; } = attachments;

    internal int Length => end - start;

    internal ReadOnlyMemory<byte> Memory => Array.AsMemory(start, end - start);

    /// <summary>Gets the memory that the message holds while it waits.</summary>
    internal int HeldBytes => Array.Length + Overhead + (Attachments?.HeldBytes ?? 0);

    /// <summary>Writes the beginning of a call.</summary>
    /// <param name="id">The id, or <see langword="null"/> for a notification.</param>
    internal MessageBuffer WithId(long? id)
    {
        Span<byte> digits = stackalloc byte[20];
        var digitCount = 0;
        if (id is { } value)
        {
            var isWritten = Utf8Formatter.TryFormat(value, digits, out digitCount);
            Debug.Assert(isWritten);
        }

        var prefix = id.HasValue ? CallPrefix : NotificationPrefix;
        var newStart = MaxPrefixLength - prefix.Length - digitCount;
        prefix.CopyTo(Array.AsSpan(newStart));
        digits[..digitCount].CopyTo(Array.AsSpan(MaxPrefixLength - digitCount));
        return new MessageBuffer(Array, newStart, end, Attachments);
    }

    /// <summary>Copies a call, because a transport may still read the original.</summary>
    internal MessageBuffer Copy()
    {
        var copy = ArrayPool<byte>.Shared.Rent(end);
        Array.AsSpan(MaxPrefixLength, end - MaxPrefixLength).CopyTo(copy.AsSpan(MaxPrefixLength));
        return new MessageBuffer(copy, 0, end, Attachments);
    }

    /// <summary>Moves an answer that has to wait into an array that fits. <see cref="MessageWriter"/> begins with 1 KiB, and most answers are much smaller.</summary>
    internal MessageBuffer Fit()
    {
        if (!IsTooLargeFor(Length)) return this;
        var array = ArrayPool<byte>.Shared.Rent(Length);
        Memory.Span.CopyTo(array);
        ReleaseBuffer();
        return new MessageBuffer(array, 0, Length, Attachments);
    }

    /// <summary>Does the same as <see cref="Fit"/> for a call, which keeps the space for its beginning.</summary>
    internal MessageBuffer FitCall()
    {
        if (!IsTooLargeFor(end)) return this;
        var copy = Copy();
        ReleaseBuffer();
        return copy;
    }

    /// <summary>Gets whether the pool has a smaller array for a length. Their sizes are powers of two.</summary>
    private bool IsTooLargeFor(int length) => BitOperations.RoundUpToPowerOf2((uint)length) < (uint)Array.Length;

    /// <summary>Gets the content of a call without its beginning, to keep it for longer.</summary>
    internal byte[] ToArray() => Array.AsSpan(MaxPrefixLength, end - MaxPrefixLength).ToArray();

    /// <summary>Makes a call from what <see cref="ToArray"/> returned.</summary>
    internal static MessageBuffer FromArray(byte[] content, MessageAttachments? attachments)
    {
        var array = ArrayPool<byte>.Shared.Rent(MaxPrefixLength + content.Length);
        content.CopyTo(array, MaxPrefixLength);
        // Like MessageWriter.Detach, a call without its id includes the reserved prefix.
        return new MessageBuffer(array, 0, MaxPrefixLength + content.Length, attachments);
    }

    /// <summary>Gives the buffer back, and disposes the attachments of an answer. Nobody can still read it.</summary>
    internal void Release()
    {
        ReleaseBuffer();
        Attachments?.Release();
    }

    /// <summary>Gives the buffer back. The attachments are in another message now.</summary>
    internal void ReleaseBuffer() => ArrayPool<byte>.Shared.Return(Array);
}
