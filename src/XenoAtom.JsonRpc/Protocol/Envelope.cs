// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text.Json;

namespace XenoAtom.JsonRpc;

/// <summary>
/// The members of a message, found without reading the parameters or the result. They can come in any order.
/// </summary>
internal struct Envelope
{
    private Members _members;
    private bool _isInvalid;
    private bool _hasNoValidId;

    /// <summary>The members that a call can have. The others belong to an answer.</summary>
    private const Members CallMembers = Members.Version | Members.Id | Members.Method | Members.Params | Members.TraceParent | Members.TraceState | Members.Attachments;

    [Flags]
    private enum Members
    {
        None = 0,
        Version = 1,
        Id = 2,
        Method = 4,
        Params = 8,
        Result = 16,
        Error = 32,
        TraceParent = 64,
        TraceState = 128,
        Attachments = 256,
        Unknown = 512,
    }

    /// <summary>Gets the id, when <see cref="HasId"/>.</summary>
    internal RequestId Id { get; private set; }

    /// <summary>Gets whether the message has a valid id. An id that is <c>null</c> is none.</summary>
    internal readonly bool HasId => (_members & Members.Id) != 0 && !_hasNoValidId;

    /// <summary>Gets the name of the method, as it is in the message and without the quotes.</summary>
    internal Range Method { get; private set; }

    /// <summary>Gets the name of the method when its text in the message is escaped.</summary>
    internal string? EscapedMethod { get; private set; }

    /// <summary>Gets the parameters. The range is empty when there are none.</summary>
    internal Range Params { get; private set; }

    internal Range Result { get; private set; }

    internal Range Error { get; private set; }

    /// <summary>Gets <c>traceparent</c> as a JSON value, or an empty range.</summary>
    internal Range TraceParent { get; private set; }

    /// <summary>Gets <c>tracestate</c> as a JSON value, or an empty range.</summary>
    internal Range TraceState { get; private set; }

    /// <summary>Gets how many attachments belong to this message. Only a message of a group tells it.</summary>
    internal int AttachmentCount { get; private set; }

    /// <summary>Gets whether the message is an array, which is a group of messages.</summary>
    internal bool IsGroup { get; private set; }

    /// <summary>Gets whether objects or arrays are nested more deeply than allowed.</summary>
    internal bool IsTooDeep { get; private set; }

    /// <summary>Gets whether the message answers a call. It can still have a wrong content, see <see cref="IsValidAnswer"/>.</summary>
    internal readonly bool IsAnswer => (_members & Members.Method) == 0 && (_members & (Members.Result | Members.Error)) != 0;

    /// <summary>Gets whether the message has an id, but nothing that makes it a call or an answer. A JavaScript service whose result is <c>undefined</c> answers so.</summary>
    internal readonly bool HasOnlyId => HasId && (_members & (Members.Method | Members.Params | Members.Result | Members.Error)) == 0;

    internal readonly bool IsValidAnswer => IsAnswer && !_isInvalid && !IsTooDeep;

    internal readonly bool HasResult => (_members & Members.Result) != 0;

    internal readonly bool HasError => (_members & Members.Error) != 0;

    /// <summary>Gets whether the message is a call or a notification in which nothing is wrong or unknown, except that it can be too deep.</summary>
    internal readonly bool IsValidCall
        => (_members & (Members.Method | Members.Version)) == (Members.Method | Members.Version) && (_members & ~CallMembers) == 0 && !_isInvalid
            && ((_members & Members.Id) == 0 || !_hasNoValidId);

    /// <summary>
    /// Reads a message completely, which also proves that it is JSON.
    /// </summary>
    /// <param name="json">The message.</param>
    /// <param name="maxDepth">See <see cref="IsTooDeep"/>.</param>
    /// <param name="isInGroup">Whether it is a part of a group.</param>
    /// <param name="envelope">The members.</param>
    /// <returns><see langword="false"/> when it is not JSON.</returns>
    internal static bool TryRead(ReadOnlySpan<byte> json, int maxDepth, bool isInGroup, out Envelope envelope)
    {
        envelope = default;

        // The reader itself has no limit: a message that is too deep is still JSON, and its caller gets an answer.
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = int.MaxValue });
        try
        {
            reader.Read();
            if (reader.TokenType == JsonTokenType.StartObject)
            {
                while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName) envelope.ReadMember(ref reader, maxDepth);
                if (!isInGroup && (envelope._members & Members.Attachments) != 0) envelope._isInvalid = true;
            }
            else
            {
                envelope._isInvalid = true;
                envelope.IsGroup = !isInGroup && reader.TokenType == JsonTokenType.StartArray;
                envelope.Skip(ref reader, maxDepth);
            }

            // This throws when anything but white space follows.
            reader.Read();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private void ReadMember(ref Utf8JsonReader reader, int maxDepth)
    {
        var member = GetMember(ref reader);
        if ((_members & member) != 0 && member != Members.Unknown)
        {
            _isInvalid = true;
            reader.Read();
            Skip(ref reader, maxDepth);
            return;
        }

        reader.Read();
        var start = (int)reader.TokenStartIndex;
        var isNull = reader.TokenType == JsonTokenType.Null;
        switch (member)
        {
            case Members.Version:
                if (reader.TokenType != JsonTokenType.String || !Utf8Text.EqualsText(ref reader, "2.0"u8)) _isInvalid = true;
                break;
            case Members.Id:
                ReadId(ref reader);
                break;
            case Members.Method:
                if (reader.TokenType != JsonTokenType.String)
                {
                    _isInvalid = true;
                }
                else if (reader.ValueIsEscaped)
                {
                    EscapedMethod = Utf8Text.GetText(ref reader);
                    if (EscapedMethod is null) _isInvalid = true;
                }
                else
                {
                    Method = new Range(start + 1, start + 1 + reader.ValueSpan.Length);
                }
                break;
            case Members.Attachments:
                if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var count) && count >= 0) AttachmentCount = count;
                else _isInvalid = true;
                break;
            case Members.TraceParent or Members.TraceState when reader.TokenType != JsonTokenType.String:
                _isInvalid = true;
                break;
            case Members.Error when isNull:
                // Older libraries write "error":null beside a result.
                return;
        }

        Skip(ref reader, maxDepth);
        _members |= member;
        var range = new Range(start, (int)reader.BytesConsumed);
        switch (member)
        {
            case Members.Params: Params = range; break;
            case Members.Result: Result = range; break;
            case Members.Error: Error = range; break;
            case Members.TraceParent: TraceParent = range; break;
            case Members.TraceState: TraceState = range; break;
        }
    }

    private void ReadId(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out var number))
        {
            Id = new RequestId(number);
        }
        else if (reader.TokenType == JsonTokenType.String && reader.ValueSpan.Length <= RequestId.MaxTextLength * 6 && Utf8Text.GetText(ref reader) is { Length: <= RequestId.MaxTextLength } text)
        {
            Id = new RequestId(0, text);
        }
        else
        {
            _hasNoValidId = true;
        }
    }

    /// <summary>Goes to the last token of the value.</summary>
    private void Skip(ref Utf8JsonReader reader, int maxDepth)
    {
        if (reader.TokenType is not (JsonTokenType.StartObject or JsonTokenType.StartArray)) return;
        var depth = reader.CurrentDepth;
        if (depth >= maxDepth) IsTooDeep = true;
        while (reader.Read() && reader.CurrentDepth > depth)
        {
            if (reader.CurrentDepth >= maxDepth && reader.TokenType is (JsonTokenType.StartObject or JsonTokenType.StartArray)) IsTooDeep = true;
        }
    }

    private static Members GetMember(ref Utf8JsonReader reader)
    {
        if (reader.ValueIsEscaped)
        {
            return Utf8Text.GetText(ref reader) switch
            {
                "jsonrpc" => Members.Version,
                "id" => Members.Id,
                "method" => Members.Method,
                "params" => Members.Params,
                "result" => Members.Result,
                "error" => Members.Error,
                "traceparent" => Members.TraceParent,
                "tracestate" => Members.TraceState,
                "attachments" => Members.Attachments,
                _ => Members.Unknown,
            };
        }

        var name = reader.ValueSpan;
        if (name.SequenceEqual("jsonrpc"u8)) return Members.Version;
        if (name.SequenceEqual("id"u8)) return Members.Id;
        if (name.SequenceEqual("method"u8)) return Members.Method;
        if (name.SequenceEqual("params"u8)) return Members.Params;
        if (name.SequenceEqual("result"u8)) return Members.Result;
        if (name.SequenceEqual("error"u8)) return Members.Error;
        if (name.SequenceEqual("traceparent"u8)) return Members.TraceParent;
        if (name.SequenceEqual("tracestate"u8)) return Members.TraceState;
        if (name.SequenceEqual("attachments"u8)) return Members.Attachments;
        return Members.Unknown;
    }
}
