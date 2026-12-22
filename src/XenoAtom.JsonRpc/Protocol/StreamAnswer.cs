// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace XenoAtom.JsonRpc;

/// <summary>
/// The members of an answer with values of a stream, as JSON. Members that are not known are ignored.
/// </summary>
internal ref struct StreamAnswer
{
    /// <summary>The token of a stream that is still open, or nothing. Another library can have tokens that are no numbers.</summary>
    internal ReadOnlySpan<byte> Token;

    /// <summary>The array with the values, or nothing.</summary>
    internal ReadOnlySpan<byte> Values;

    internal bool IsFinished;

    /// <summary>Whether the answer is an object whose members have the right types. An object that has only other members is the result of a method without a stream.</summary>
    internal bool IsValid;

    /// <summary>Finds the members.</summary>
    /// <param name="json">The result of the call.</param>
    internal static StreamAnswer Read(ReadOnlySpan<byte> json)
    {
        var answer = new StreamAnswer { IsValid = true };
        var reader = ErrorReader.CreateReader(json);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return default;
        var isKnown = false;
        var isEmpty = true;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var isToken = Utf8Text.EqualsText(ref reader, "token"u8);
            var isValues = Utf8Text.EqualsText(ref reader, "values"u8);
            var isFinished = Utf8Text.EqualsText(ref reader, "finished"u8);
            isKnown |= isToken || isValues || isFinished;
            isEmpty = false;
            reader.Read();
            var type = reader.TokenType;
            var start = (int)reader.TokenStartIndex;
            reader.Skip();
            if (type == JsonTokenType.Null) continue;

            var value = json[start..(int)reader.BytesConsumed];
            if (isToken)
            {
                answer.Token = value;
            }
            else if (isValues)
            {
                answer.Values = value;
                answer.IsValid &= type == JsonTokenType.StartArray;
            }
            else if (isFinished)
            {
                answer.IsFinished = type == JsonTokenType.True;
                answer.IsValid &= type is JsonTokenType.True or JsonTokenType.False;
            }
        }
        answer.IsValid &= isKnown || isEmpty;
        if (answer.IsFinished) answer.Token = default;
        return answer;
    }

    /// <summary>Reads the values.</summary>
    /// <param name="type">Reads a value.</param>
    /// <param name="canBeNull">Whether a value can be <see langword="null"/>.</param>
    /// <param name="attachmentEnds">How many attachments were taken after each value, or <see langword="null"/> when the message has none.</param>
    /// <exception cref="JsonException">The answer or one of its values is not valid.</exception>
    internal readonly List<T> ReadValues<T>(JsonTypeInfo<T> type, bool canBeNull, List<int>? attachmentEnds)
    {
        if (!IsValid) throw new JsonException("The answer has no values of a stream.");
        var values = new List<T>();
        if (Values.IsEmpty) return values;

        var reader = ErrorReader.CreateReader(Values);
        reader.Read();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            var value = JsonSerializer.Deserialize(ref reader, type);
            if (value is null && !canBeNull) throw new JsonException("A value is null.");
            values.Add(value!);
            attachmentEnds?.Add(JsonRpcAttachments.Received!.TakenCount);
        }
        return values;
    }
}
