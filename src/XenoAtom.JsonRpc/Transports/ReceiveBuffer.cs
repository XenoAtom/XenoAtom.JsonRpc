// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Buffers;

namespace XenoAtom.JsonRpc;

/// <summary>
/// The bytes that a transport has received and not yet given away. The buffer is only large while a large message is in it, so an idle connection costs little.
/// </summary>
/// <remarks>
/// A message in it is valid until the transport asks for more space, which it only does to receive the next message. The end of the transport does not give the buffer back to the pool, because a message can still be read then.
/// </remarks>
internal sealed class ReceiveBuffer
{
    private readonly byte[] _idleArray = new byte[4096];
    private byte[] _array;
    private int _start;
    private int _end;

    internal ReceiveBuffer() => _array = _idleArray;

    /// <summary>Gets how many bytes are unread.</summary>
    internal int Length => _end - _start;

    /// <summary>Gets the unread bytes.</summary>
    internal ReadOnlyMemory<byte> Unread => _array.AsMemory(_start, _end - _start);

    /// <summary>Marks the first unread bytes as read. They stay valid until <see cref="GetSpace"/>.</summary>
    internal void Read(int count) => _start += count;

    /// <summary>Adds bytes that were written into the memory of <see cref="GetSpace"/>.</summary>
    internal void Add(int count) => _end += count;

    /// <summary>
    /// Gets the space behind the unread bytes. It can move them.
    /// </summary>
    /// <param name="length">How long the unread bytes and the space must be together, at least. It is more than <see cref="Length"/>.</param>
    internal Memory<byte> GetSpace(int length)
    {
        // The sizes of the pool are powers of two, so a message of unknown length does not move often.
        var array = length <= _idleArray.Length ? _idleArray : _array.Length >= length ? _array : ArrayPool<byte>.Shared.Rent(length);
        if (_start > 0 || array != _array)
        {
            Unread.Span.CopyTo(array);
            if (array != _array && _array != _idleArray) ArrayPool<byte>.Shared.Return(_array);
            _array = array;
            _end -= _start;
            _start = 0;
        }
        return _array.AsMemory(_end);
    }
}
