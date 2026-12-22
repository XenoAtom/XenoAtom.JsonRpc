// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// The answers to a group of calls. They are sent together when the last method has ended, in the order in which the methods ended.
/// </summary>
internal sealed class GroupAnswer(JsonRpcConnection connection)
{
    private readonly Lock _gate = new();
    private List<MessageBuffer> _answers = [];
    private int _length = 2;
    private readonly int _maxAttachments = connection.TransportMaxAttachments;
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

    /// <summary>Adds an answer that was expected.</summary>
    /// <param name="answer">The answer to one call.</param>
    /// <param name="id">The id of the call, or <see langword="null"/> when the answer is an error, which always has space.</param>
    /// <returns><see langword="false"/> when the answer did not fit. The caller gets the error <see cref="JsonRpcErrorCodes.Exhausted"/> then.</returns>
    internal bool Add(MessageBuffer answer, RequestId? id)
    {
        MessageBuffer? refused = null;
        List<MessageBuffer>? full = null;
        List<MessageBuffer>? ready;
        lock (_gate)
        {
            if (!Fits(answer))
            {
                if (id is not null)
                {
                    refused = answer;
                    answer = connection.WriteError(id, new JsonRpcException(JsonRpcErrorCodes.Exhausted, "The answer of the group has no more space for this result"));
                }

                // The errors always arrive, if necessary in a second message.
                if (!Fits(answer)) full = Take();
            }

            _answers.Add(answer);
            _length += GetLength(answer);
            _attachmentCount += answer.Attachments?.Count ?? 0;
            ready = --_openCount == 0 ? Take() : null;
        }
        refused?.Release();
        Send(full);
        Send(ready);
        return refused is null;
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

    private static int GetLength(in MessageBuffer answer) => answer.Length + 1 + (answer.Attachments is null ? 0 : MessageWriter.MaxAttachmentsMember);

    private List<MessageBuffer>? Take()
    {
        if (_answers.Count == 0) return null;
        var answers = _answers;
        _answers = [];
        _length = 2;
        _attachmentCount = 0;
        return answers;
    }

    private void Send(List<MessageBuffer>? answers)
    {
        if (answers is null) return;
        var group = MessageWriter.WriteGroup(answers, connection);
        foreach (var answer in answers) answer.ReleaseBuffer();
        connection.Post(group);
    }
}
