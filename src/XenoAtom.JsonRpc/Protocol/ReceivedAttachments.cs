// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text.Json;

namespace XenoAtom.JsonRpc;

/// <summary>
/// The attachments of a message that is read. Each one belongs to the connection until a converter takes it.
/// </summary>
internal sealed class ReceivedAttachments(JsonRpcConnection connection, IEnumerable<IDisposable> items)
{
    private readonly IDisposable?[] _items = [.. items];
    private readonly List<IDisposable> _taken = [];

    internal int Count => _items.Length;

    /// <summary>Gets how many were taken. The values of a stream use it to know which ones are theirs.</summary>
    internal int TakenCount => _taken.Count;

    internal T Take<T>(int index) where T : class, IDisposable
    {
        if ((uint)index >= (uint)_items.Length) throw new JsonException($"The message has no attachment {index}.");
        if (_items[index] is not { } item) throw new JsonException($"The attachment {index} was already taken.");
        if (item is not T value) throw new JsonException($"The attachment {index} has another type.");
        _items[index] = null;
        _taken.Add(item);
        return value;
    }

    /// <summary>Takes those of the next message of a group out of this one.</summary>
    /// <param name="start">The first one.</param>
    /// <param name="count">Their number, which is not larger than what is there.</param>
    internal ReceivedAttachments Split(int start, int count)
    {
        var part = new ReceivedAttachments(connection, _items[start..(start + count)]!);
        Array.Clear(_items, start, count);
        return part;
    }

    /// <summary>Leaves an attachment that was taken to its new owner, also when reading the message fails later.</summary>
    internal void ForgetTaken(IDisposable item) => _taken.RemoveAll(taken => ReferenceEquals(taken, item));

    /// <summary>Disposes also those that were taken, because the code that would get them never does.</summary>
    /// <param name="start">The first one, in the order in which they were taken.</param>
    internal void DisposeTaken(int start = 0)
    {
        var taken = _taken[start..];
        _taken.RemoveRange(start, taken.Count);
        connection.DisposeAttachments(taken);
    }

    /// <summary>Disposes those that nobody took.</summary>
    internal void DisposeRest()
    {
        var rest = Array.FindAll(_items, static item => item is not null);
        Array.Clear(_items);
        connection.DisposeAttachments(rest!);
    }
}
