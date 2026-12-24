// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace XenoAtom.JsonRpc.Build;

/// <summary>
/// Checks the current schema of a record against the published one, which the project has committed.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description><see cref="ContractError.Breaking"/>: a change after which stored JSON is not valid any more, or means something else. One error for each change. Also when the project has no such schema any more, see <see cref="CheckRemoved"/>.</description></item>
/// <item><description><see cref="ContractError.NotPublished"/>: only other changes. One error for all of them. A schema has no version, so this one asks somebody to look at the changes and to publish the schema again.</description></item>
/// <item><description><see cref="ContractError.Unreadable"/>: the published file is not this schema.</description></item>
/// </list>
/// </remarks>
internal static class PublishedSchema
{
    private const string Extension = ".schema.json";
    private const string Draft = "http://json-schema.org/draft-07/schema#";

    /// <summary>
    /// Gets whether a file is a schema that the source generator of this library has written. Another generator can write files with the same extension, which are not compared.
    /// </summary>
    /// <param name="fileName">The name of the file, which is also in the schema.</param>
    /// <param name="content">Its text.</param>
    public static bool IsSchema(string fileName, string content)
    {
        if (!fileName.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            using var document = JsonDocument.Parse(content);
            return string.Equals(GetName(document.RootElement) + Extension, fileName, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (PublishedContract.IsUnreadable(exception))
        {
            return false;
        }
    }

    /// <summary>
    /// Finds the errors.
    /// </summary>
    /// <param name="published">The text of the published file.</param>
    /// <param name="current">The current schema.</param>
    public static List<ContractError> Check(string published, string current)
    {
        using var newDocument = JsonDocument.Parse(current);
        var name = GetName(newDocument.RootElement);
        JsonDocument? oldDocument = null;
        try
        {
            oldDocument = JsonDocument.Parse(published);
            var oldName = GetName(oldDocument.RootElement);
            if (oldName != name) return [new ContractError(ContractError.Unreadable, $"This file is the schema '{oldName}', but its name is that of '{name}'.", 1)];
            return Check(published, name, SchemaComparer.Compare(oldDocument.RootElement, newDocument.RootElement));
        }
        catch (Exception exception) when (PublishedContract.IsUnreadable(exception))
        {
            return [PublishedContract.CreateUnreadableError($"the schema '{name}'", exception)];
        }
        finally
        {
            oldDocument?.Dispose();
        }
    }

    /// <summary>
    /// Finds the error of a published file that belongs to no schema of the project: the record was removed, or its schema has another name now.
    /// </summary>
    /// <param name="fileName">The name of the file.</param>
    /// <param name="published">Its text.</param>
    /// <returns>The error, or null when this library has not written the file.</returns>
    public static ContractError? CheckRemoved(string fileName, string published) => !IsSchema(fileName, published) ? null : new ContractError(
        ContractError.Breaking,
        $"The project has no schema '{Path.GetFileName(fileName).Substring(0, Path.GetFileName(fileName).Length - Extension.Length)}' any more. Restore the schema or delete this file if nobody uses it.",
        FindLine(published, ["title"]));

    private static List<ContractError> Check(string published, string name, List<ContractChange> changes)
    {
        var breaking = changes.Where(static change => change.IsBreaking).ToList();
        if (breaking.Count > 0)
        {
            return breaking.ConvertAll(change => new ContractError(
                ContractError.Breaking,
                $"In the schema '{name}', {change.Text}. Existing files may become invalid or change meaning. Undo the change or use a new name. " +
                "If nobody uses this schema yet, delete this file and build with -p:UpdateContracts=true.",
                FindLine(published, change.Place)));
        }

        if (changes.Count == 0) return [];
        return [new ContractError(
            ContractError.NotPublished,
            $"The schema '{name}' has changed since it was published: {string.Join(", ", changes.Select(static change => change.Text))}. Review this, then build with -p:UpdateContracts=true to publish it again.",
            FindLine(published, changes[0].Place))];
    }

    // A name can be escaped in several ways, or occur in a different record earlier in the file.
    private static int FindLine(string published, string[] path)
    {
        if (path.Length == 0) return 1;
        var bytes = Encoding.UTF8.GetBytes(published);
        var reader = new Utf8JsonReader(bytes);
        var index = 0;
        while (reader.Read())
        {
            if (reader.TokenType != JsonTokenType.PropertyName) continue;
            if (reader.ValueTextEquals(path[index]))
            {
                if (++index == path.Length) return bytes.Take((int)reader.TokenStartIndex).Count(static b => b == '\n') + 1;
            }
            else
            {
                reader.Skip();
            }
        }

        return 1;
    }

    private static string GetName(JsonElement schema)
    {
        if (schema.GetProperty("$schema").GetString() != Draft || !schema.GetProperty("x-jsonrpc-schema").GetBoolean() ||
            schema.GetProperty("type").GetString() != "object" || schema.GetProperty("properties").ValueKind != JsonValueKind.Object ||
            schema.GetProperty("additionalProperties").ValueKind != JsonValueKind.False)
            throw new FormatException("Expected a draft 7 record schema from XenoAtom.JsonRpc.");
        return schema.GetProperty("title").GetString() ?? throw new FormatException("The member 'title' is null.");
    }
}
