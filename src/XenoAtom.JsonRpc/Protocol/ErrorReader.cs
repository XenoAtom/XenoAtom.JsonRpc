// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text.Json;

namespace XenoAtom.JsonRpc;

/// <summary>
/// Reads the errors and the control messages of the other side. They can come from another library, so whatever is unknown is ignored.
/// </summary>
internal static class ErrorReader
{
    /// <summary>
    /// Reads the <c>error</c> of an answer, or the parameters of <c>$/closed</c>.
    /// </summary>
    /// <param name="json">The value.</param>
    /// <param name="mayHaveRun">For <see cref="JsonRpcException.MayHaveRun"/>.</param>
    /// <param name="last">The member <c>last</c> of <c>$/closed</c>, or <see langword="null"/>.</param>
    /// <returns>The error, or <see langword="null"/> when there is no code.</returns>
    internal static JsonRpcException? Read(ReadOnlySpan<byte> json, bool mayHaveRun, out long? last)
    {
        int? code = null;
        string? message = null, permission = null, reference = null;
        last = null;

        var reader = CreateReader(json);
        if (reader.Read() && reader.TokenType == JsonTokenType.StartObject)
        {
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (Utf8Text.EqualsText(ref reader, "code"u8))
                {
                    reader.Read();
                    if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var value)) code = value;
                }
                else if (Utf8Text.EqualsText(ref reader, "message"u8))
                {
                    reader.Read();
                    message = GetTextOrNull(ref reader);
                }
                else if (Utf8Text.EqualsText(ref reader, "last"u8))
                {
                    reader.Read();
                    if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out var value)) last = value;
                }
                else if (Utf8Text.EqualsText(ref reader, "data"u8))
                {
                    reader.Read();
                    if (reader.TokenType == JsonTokenType.StartObject)
                    {
                        ReadData(ref reader, out permission, out reference);
                        continue;
                    }
                }
                else
                {
                    reader.Read();
                }
                reader.Skip();
            }
        }

        return code is null ? null : new JsonRpcException(code.GetValueOrDefault(), message ?? "") { Permission = permission, Reference = reference, MayHaveRun = mayHaveRun, IsFromClient = true };
    }

    /// <summary>Reads the parameters of <c>$/cancelRequest</c>.</summary>
    internal static bool TryReadCancel(ReadOnlySpan<byte> json, out RequestId id)
    {
        id = default;
        var isFound = false;
        var reader = CreateReader(json);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return false;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var isId = Utf8Text.EqualsText(ref reader, "id"u8);
            reader.Read();
            if (isId)
            {
                if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out var number))
                {
                    id = new RequestId(number);
                    isFound = true;
                }
                else if (GetTextOrNull(ref reader) is { } text)
                {
                    id = new RequestId(0, text);
                    isFound = true;
                }
            }
            reader.Skip();
        }
        return isFound;
    }

    /// <summary>Creates a reader for a part of a message that was read once, so that it cannot fail and its depth is allowed.</summary>
    internal static Utf8JsonReader CreateReader(ReadOnlySpan<byte> json) => new(json, new JsonReaderOptions { MaxDepth = int.MaxValue });

    private static void ReadData(ref Utf8JsonReader reader, out string? permission, out string? reference)
    {
        permission = null;
        reference = null;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var isPermission = Utf8Text.EqualsText(ref reader, "permission"u8);
            var isReference = Utf8Text.EqualsText(ref reader, "reference"u8);
            reader.Read();
            if (isPermission) permission = GetTextOrNull(ref reader);
            else if (isReference) reference = GetTextOrNull(ref reader);
            reader.Skip();
        }
    }

    private static string? GetTextOrNull(ref Utf8JsonReader reader) => reader.TokenType == JsonTokenType.String ? Utf8Text.GetText(ref reader) : null;
}
