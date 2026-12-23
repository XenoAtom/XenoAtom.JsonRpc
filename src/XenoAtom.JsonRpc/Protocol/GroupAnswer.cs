// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// The answers to a group of calls. They are sent together when the last method has ended, in the order in which the methods ended.
/// Those that do not fit into one message are sent in several, so a call that works alone also works in a group. The same happens when the answers that wait reach <see cref="JsonRpcOptions.MaxQueuedBytes"/>:
/// a call counts for no other limit once it has ended, and the slowest one of its group can take for ever.
/// </summary>
/// <remarks>The connection uses it under its lock. So an answer that is ready when the connection closes is always sent, as that of a single call.</remarks>
internal sealed class GroupAnswer(JsonRpcConnection connection)
{
    private readonly int _maxAttachments = connection.TransportMaxAttachments;
    private readonly List<MessageBuffer> _answers = [];
    private int _length = 1;
    private int _attachmentCount;

    /// <summary>The calls that have no answer yet, and one for reading the group.</summary>
    internal int OpenCount = 1;

    /// <summary>Adds an answer. It fits into a message of its own.</summary>
    internal void Add(in MessageBuffer answer)
    {
        _answers.Add(answer);
        _length += GetLength(answer);
        _attachmentCount += answer.Attachments?.Count ?? 0;
        connection.BytesInGroups += answer.HeldBytes;
    }

    /// <summary>Takes the answers that wait when the next one does not fit into their message.</summary>
    /// <returns><see langword="false"/> when it fits, or when none waits.</returns>
    internal bool TryTakeFull(in MessageBuffer next, out MessageBuffer message)
    {
        var fits = _length + GetLength(next) <= connection.Options.MaxMessageBytes && (next.Attachments is not { } attachments || _attachmentCount + attachments.Count <= _maxAttachments) && connection.HasRoomFor(next);
        message = default;
        return !fits && TryTake(out message);
    }

    /// <summary>Takes the answers that wait, as one message.</summary>
    /// <returns><see langword="false"/> when there are none.</returns>
    internal bool TryTake(out MessageBuffer message)
    {
        message = default;
        if (_answers.Count == 0) return false;
        foreach (var answer in _answers) connection.BytesInGroups -= answer.HeldBytes;
        if (_answers.Count == 1 && _length > connection.Options.MaxMessageBytes)
        {
            // It has only space without the array around it.
            message = _answers[0];
        }
        else
        {
            // This only copies bytes, no code of the user runs under the lock.
            message = MessageWriter.WriteGroup(_answers, connection);
            foreach (var answer in _answers) answer.ReleaseBuffer();
        }

        _answers.Clear();
        _length = 1;
        _attachmentCount = 0;
        return true;
    }

    /// <summary>Gets the space of an answer in the array, with the comma or the bracket after it.</summary>
    private static int GetLength(in MessageBuffer answer) => answer.Length + 1 + (answer.Attachments is null ? 0 : MessageWriter.MaxAttachmentsMember);
}
