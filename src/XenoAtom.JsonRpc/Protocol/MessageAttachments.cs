// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// The attachments of a message that is written.
/// </summary>
/// <param name="owner">The connection for an answer, whose attachments are disposed with it. Those of a call belong to the caller, and it is <see langword="null"/>.</param>
internal sealed class MessageAttachments(JsonRpcConnection? owner)
{
    private readonly List<IDisposable> _items = [];

    // Under the lock.
    private readonly Lock _gate = new();
    private int _holdCount;
    private Action? _end;

    /// <summary>Creates the attachments of a call that is sent again.</summary>
    internal MessageAttachments(IEnumerable<IDisposable> items) : this(owner: null) => _items.AddRange(items);

    internal int Count => _items.Count;

    /// <summary>Gets the memory of this object with its list, without the attachments themselves.</summary>
    internal int HeldBytes => 160 + _items.Capacity * IntPtr.Size;

    internal IReadOnlyList<IDisposable> Items => _items;

    internal int Add(IDisposable value)
    {
        _items.Add(value);
        return _items.Count - 1;
    }

    /// <summary>Removes those of a value that is written again later. They are not disposed.</summary>
    internal void Truncate(int count) => _items.RemoveRange(count, _items.Count - count);

    /// <summary>Disposes those of an answer, once.</summary>
    internal void Release()
    {
        if (owner is null) return;
        owner.DisposeAttachments(_items);
        _items.Clear();
    }

    /// <summary>
    /// Protects those of a call while the transport takes them. When the call ends at this moment, its caller can dispose them, and a failure of the transport would end the whole connection.
    /// </summary>
    /// <returns><see langword="false"/> when the call has already ended and is not sent.</returns>
    internal bool TryHold(PendingCall? call)
    {
        // The call sets HasEnded before it calls TryDefer.
        lock (_gate) _holdCount++;
        if (call is not { HasEnded: true }) return true;
        EndHold();
        return false;
    }

    internal void EndHold()
    {
        Action? end = null;
        lock (_gate)
        {
            // It can already be sent again on another connection.
            if (--_holdCount == 0) (end, _end) = (_end, null);
        }
        end?.Invoke();
    }

    /// <summary>Lets the task of a call end only when the transport has taken the attachments.</summary>
    /// <param name="end">Ends the task.</param>
    /// <returns><see langword="false"/> when the task can end now.</returns>
    internal bool TryDefer(Action end)
    {
        lock (_gate)
        {
            if (_holdCount == 0) return false;
            _end = end;
            return true;
        }
    }
}
