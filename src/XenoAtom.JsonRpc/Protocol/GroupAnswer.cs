// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// The answers to a group of calls. They are sent together when the last method has ended, in the order in which the methods ended.
/// Those that do not fit into one message are sent in several, so a call that works alone also works in a group.
/// </summary>
internal sealed class GroupAnswer(JsonRpcConnection connection)
{
    private readonly Lock _gate = new();
    private readonly int _maxAttachments = connection.TransportMaxAttachments;
    private List<MessageBuffer> _answers = [];
    private int _length = 1;
    private int _attachmentCount;

    /// <summary>The calls that have no answer yet, and one for reading the group.</summary>
    private int _openCount = 1;

    /// <summary>Waits for one more answer.</summary>
    internal void Expect()
    {
        lock (_gate) _openCount++;
    }

    /// <summary>Ends the wait for an answer that never comes, or for the end of the group.</summary>
    internal void Skip()
    {
        List<MessageBuffer>? ready;
        lock (_gate) ready = --_openCount == 0 ? Take() : null;
        Send(ready);
    }

    /// <summary>Adds an answer that was expected. When it does not fit, the answers that wait leave before it.</summary>
    /// <param name="answer">The answer to one call. It fits into a message of its own.</param>
    internal void Add(MessageBuffer answer)
    {
        List<MessageBuffer>? full, ready;
        lock (_gate)
        {
            full = Fits(answer) ? null : Take();
            _answers.Add(answer);
            _length += GetLength(answer);
            _attachmentCount += answer.Attachments?.Count ?? 0;
            ready = --_openCount == 0 ? Take() : null;
        }
        Send(full);
        Send(ready);
    }

    /// <summary>Sends the answers that are there. The connection closes, and the other methods are cancelled.</summary>
    internal void Flush()
    {
        List<MessageBuffer>? ready;
        lock (_gate) ready = Take();
        Send(ready);
    }

    private bool Fits(in MessageBuffer answer)
        => _length + GetLength(answer) <= connection.Options.MaxMessageBytes && (answer.Attachments is not { } attachments || _attachmentCount + attachments.Count <= _maxAttachments);

    /// <summary>Gets the space of an answer in the array, with the comma or the bracket after it.</summary>
    private static int GetLength(in MessageBuffer answer) => answer.Length + 1 + (answer.Attachments is null ? 0 : MessageWriter.MaxAttachmentsMember);

    private List<MessageBuffer>? Take()
    {
        if (_answers.Count == 0) return null;
        var answers = _answers;
        _answers = [];
        _length = 1;
        _attachmentCount = 0;
        return answers;
    }

    private void Send(List<MessageBuffer>? answers)
    {
        if (answers is null) return;
        if (answers.Count == 1 && 1 + GetLength(answers[0]) > connection.Options.MaxMessageBytes)
        {
            // It has only space without the array around it.
            connection.Post(answers[0]);
            return;
        }

        var group = MessageWriter.WriteGroup(answers, connection);
        foreach (var answer in answers) answer.ReleaseBuffer();
        connection.Post(group);
    }
}
