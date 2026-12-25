// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace XenoAtom.JsonRpc.Build;

/// <summary>
/// Compares two schemas of a record with the same name. Stored JSON must stay valid and keep its meaning.
/// The only exception is the removal of a root member published as replaced.
/// </summary>
/// <remarks>
/// <code>
/// Change                                                     | Result
/// -----------------------------------------------------------+-----------
/// Member, or value of an enum, gone or renamed               | breaking
/// Member of the root gone, and published as replaced         | compatible
/// Another type or format of a value                          | breaking
/// Limit narrower or new, or cannot be null and could         | breaking
/// Application keyword of a member added, changed or removed  | breaking, because it is a part of the type
/// Member new and required, or required and was optional      | breaking
/// Member, or value of an enum, new                           | compatible
/// Limit wider or gone, or can be null and could not          | compatible
/// Member optional, and was required                          | compatible
/// Replacement added, changed or withdrawn                    | compatible
/// Another default value                                      | compatible
/// Keyword of the record that begins with x-, other, new, gone| compatible
/// Descriptions, order of members and values                  | no change
/// </code>
/// <para>
/// The comparison ignores <c>deprecated</c>. Only <c>x-replaced-by</c> identifies a replacement.
/// It also ignores unknown keywords that do not start with <c>x-</c>, which later versions of this library may add.
/// </para>
/// <para>
/// The comparison sees only the last published schema. It cannot detect reuse of a name removed in an earlier publication.
/// </para>
/// </remarks>
internal sealed class SchemaComparer
{
    /// <summary>The comments of the values of an enum are not part of its type.</summary>
    private const string EnumDescriptions = "x-enum-descriptions";

    /// <summary>The JSON name of the member that replaces another one. It is not part of the type: the member stays as it is until it goes away.</summary>
    private const string ReplacedBy = "x-replaced-by";

    /// <summary>What a value is. Another one is another type.</summary>
    private static readonly string[] s_typeKeywords = ["format", "pattern", "contentEncoding"];

    /// <summary>The limits, each with its name for a person and whether a higher number allows more.</summary>
    private static readonly (string Keyword, string Text, bool IsUpper)[] s_limits =
    [
        ("minimum", "minimum", false),
        ("maximum", "maximum", true),
        ("minLength", "minimum length", false),
        ("maxLength", "maximum length", true),
        ("maxItems", "maximum number of values", true),
        ("maxProperties", "maximum number of values", true),
    ];

    private readonly List<ContractChange> _changes = [];

    private SchemaComparer()
    {
    }

    /// <summary>
    /// Finds all changes.
    /// </summary>
    public static List<ContractChange> Compare(JsonElement oldSchema, JsonElement newSchema)
    {
        var comparer = new SchemaComparer();
        comparer.CompareKeywords("the record", oldSchema, newSchema, isBreaking: false, []);
        comparer.CompareMembers("", oldSchema, newSchema, []);
        return comparer._changes;
    }

    private void Add(bool isBreaking, string text, string[] place) => _changes.Add(new ContractChange(isBreaking, text, place));

    /// <param name="path">The names that lead to the object, each with a slash after it. The key of a dictionary is <c>*</c>.</param>
    /// <param name="oldObject">The published schema of the object.</param>
    /// <param name="newObject">The current one.</param>
    /// <param name="place">The place of the object in the published file.</param>
    private void CompareMembers(string path, JsonElement oldObject, JsonElement newObject, string[] place)
    {
        if (oldObject.GetProperty("type").GetString() != "object" || oldObject.GetProperty("additionalProperties").ValueKind != JsonValueKind.False)
            throw new FormatException("Expected a record with additionalProperties set to false.");
        var (oldMembers, newMembers) = (oldObject.GetProperty("properties"), newObject.GetProperty("properties"));
        var (oldRequired, newRequired) = (GetNames(oldObject, "required"), GetNames(newObject, "required"));
        foreach (var member in oldMembers.EnumerateObject())
        {
            var subject = $"'{path}{member.Name}'";
            string[] memberPlace = [.. place, "properties", member.Name];
            var oldReplacement = GetReplacement(member.Value);
            // A damaged mark must not allow a removal. Check the target in the same published schema, not in the current one.
            if (path.Length == 0 && oldReplacement is not null &&
                (!oldMembers.TryGetProperty(oldReplacement, out var target) || target.TryGetProperty(ReplacedBy, out _)))
                throw new FormatException($"'{oldReplacement}' is not a valid '{ReplacedBy}' target for {subject}. The target must be another root member that is not itself replaced.");

            if (!newMembers.TryGetProperty(member.Name, out var newMember))
            {
                // The generator marks only members of the root
                var isReplaced = path.Length == 0 && oldReplacement is not null;
                Add(!isReplaced, $"{subject} is gone{(isReplaced ? $" and was replaced by '{oldReplacement}'" : "")}", memberPlace);
                continue;
            }

            var newReplacement = GetReplacement(newMember);
            if (oldReplacement != newReplacement)
            {
                var change = newReplacement is null ? $"is no longer marked as replaced by '{oldReplacement}'"
                    : oldReplacement is null ? $"is now replaced by '{newReplacement}'"
                    : $"is now replaced by '{newReplacement}' instead of '{oldReplacement}'";
                Add(false, $"{subject} {change}", memberPlace);
            }

            var (wasRequired, isRequired) = (oldRequired.Contains(member.Name), newRequired.Contains(member.Name));
            if (wasRequired != isRequired) Add(isRequired, $"{subject} is {(isRequired ? "required and was optional" : "optional and was required")}", memberPlace);
            var hasSameType = CompareValue(path + member.Name, member.Value, newMember, memberPlace);
            if (hasSameType && wasRequired == isRequired && GetText(member.Value, "default") != GetText(newMember, "default"))
            {
                // A hand-edited default can contain a password, even inside a list or dictionary.
                // The generator only writes empty collections, so there is no useful value to show in that case.
                var change = IsWriteOnly(newMember) || newMember.TryGetProperty("items", out _) || newMember.TryGetProperty("additionalProperties", out _)
                    ? $"{subject} has a different default value"
                    : $"{subject} has the default value {GetJson(newMember, "default")} and had {GetJson(member.Value, "default")}";
                Add(false, change, memberPlace);
            }
        }

        foreach (var member in newMembers.EnumerateObject().Where(member => !oldMembers.TryGetProperty(member.Name, out _)))
        {
            var isRequired = newRequired.Contains(member.Name);
            Add(isRequired, $"'{path}{member.Name}' is new{(isRequired ? " and required" : "")}", place);
        }
    }

    /// <summary>Compares a member, or the values of a list or of a dictionary.</summary>
    /// <returns>Whether both have the same type, so that comparing more of them makes sense.</returns>
    private bool CompareValue(string path, JsonElement oldValue, JsonElement newValue, string[] place)
    {
        var subject = $"'{path}'";
        var (oldType, newType) = (GetType(oldValue, out var couldBeNull), GetType(newValue, out var canBeNull));
        if (oldType != newType)
        {
            Add(true, $"{subject} has the type '{newType}' and had '{oldType}'", place);
            return false;
        }

        if (couldBeNull != canBeNull) Add(couldBeNull, $"{subject} {(canBeNull ? "can be null and could not" : "cannot be null and could")}", place);
        foreach (var (keyword, text, isUpper) in s_limits) CompareLimit(subject, text, isUpper, oldValue, newValue, keyword, place);
        CompareEnum(subject, oldValue, newValue, place);
        CompareKeywords(subject, oldValue, newValue, isBreaking: true, place);

        if (oldType == "array")
        {
            CompareValue(path + "/*", oldValue.GetProperty("items"), newValue.GetProperty("items"), [.. place, "items"]);
        }
        else if (oldType == "object")
        {
            var oldEntry = oldValue.GetProperty("additionalProperties");
            var newEntry = newValue.GetProperty("additionalProperties");
            string[] entryPlace = [.. place, "additionalProperties"];
            CompareKeywords($"'{path}/*'", oldEntry, newEntry, isBreaking: false, entryPlace);
            CompareMembers(path + "/*/", oldEntry, newEntry, entryPlace);
        }

        return true;
    }

    private void CompareLimit(string subject, string text, bool isUpper, JsonElement oldValue, JsonElement newValue, string keyword, string[] place)
    {
        var hadLimit = oldValue.TryGetProperty(keyword, out var oldLimit);
        var hasLimit = newValue.TryGetProperty(keyword, out var newLimit);
        if (!hadLimit && !hasLimit) return;
        // Decimal rounds very small floating-point limits to zero. Use the same type as the writer.
        var floating = oldValue.TryGetProperty("format", out var format) && format.GetString() is "float" or "double";
        var difference = !hasLimit ? 1 : !hadLimit ? -1 : isUpper ? CompareNumbers(newLimit, oldLimit) : CompareNumbers(oldLimit, newLimit);
        if (difference == 0) return;
        Add(difference < 0, $"{subject} has {(hasLimit ? $"the {text} {newLimit.GetRawText()}" : $"no {text}")} and had {(hadLimit ? oldLimit.GetRawText() : "none")}", place);

        int CompareNumbers(JsonElement first, JsonElement second) =>
            floating ? first.GetDouble().CompareTo(second.GetDouble()) : first.GetDecimal().CompareTo(second.GetDecimal());
    }

    private void CompareEnum(string subject, JsonElement oldValue, JsonElement newValue, string[] place)
    {
        var (oldNames, newNames) = (GetNames(oldValue, "enum"), GetNames(newValue, "enum"));
        foreach (var name in oldNames.Except(newNames)) Add(true, $"the value '{name}' of {subject} is gone", place);
        foreach (var name in newNames.Except(oldNames)) Add(false, $"the value '{name}' of {subject} is new", place);
    }

    /// <summary>Compares the keywords of a program, which this library only knows by their <c>x-</c>.</summary>
    private void CompareKeywords(string subject, JsonElement oldValue, JsonElement newValue, bool isBreaking, string[] place)
    {
        foreach (var name in GetKeywords(oldValue).Union(GetKeywords(newValue)))
        {
            if (GetText(oldValue, name) != GetText(newValue, name)) Add(isBreaking, $"{subject} has {GetKeyword(newValue, name)} and had {GetKeyword(oldValue, name)}", place);
        }

        static IEnumerable<string> GetKeywords(JsonElement value) => value.EnumerateObject().Select(static member => member.Name).Where(static name => name.StartsWith("x-", StringComparison.Ordinal) && name is not (EnumDescriptions or ReplacedBy));

        static string GetKeyword(JsonElement value, string name) => value.TryGetProperty(name, out _) ? $"'{name}' {GetJson(value, name)}" : $"no '{name}'";
    }

    private static bool IsWriteOnly(JsonElement value) => value.TryGetProperty("writeOnly", out var writeOnly) && writeOnly.GetBoolean();

    /// <summary>Gets what a value is, with its format and without its limits.</summary>
    private static string GetType(JsonElement value, out bool canBeNull)
    {
        var type = value.GetProperty("type");
        canBeNull = type.ValueKind == JsonValueKind.Array;
        if (canBeNull)
        {
            if (type.GetArrayLength() != 2 || (type[0].GetString() == "null") == (type[1].GetString() == "null"))
                throw new FormatException("Expected a type and 'null' for a nullable member.");
            type = type[0].GetString() == "null" ? type[1] : type[0];
        }

        var name = type.GetString() ?? throw new FormatException("Expected a type name.");
        if (value.TryGetProperty("enum", out _)) name = "enum";
        if (IsWriteOnly(value)) name = $"write-only {name}";
        return string.Join(", ", s_typeKeywords.Where(keyword => value.TryGetProperty(keyword, out _)).Select(keyword => $"{keyword} {value.GetProperty(keyword).GetString()}").Prepend(name));
    }

    /// <summary>Gets the JSON name of the member that replaces another one, or null when none does.</summary>
    private static string? GetReplacement(JsonElement member)
    {
        if (!member.TryGetProperty(ReplacedBy, out var name)) return null;
        if (name.ValueKind != JsonValueKind.String) throw new FormatException($"'{ReplacedBy}' must be a JSON string.");
        return name.GetString();
    }

    /// <summary>Gets a list of names. The list of an enum that can be null contains null too.</summary>
    private static List<string> GetNames(JsonElement value, string name) =>
        value.TryGetProperty(name, out var names) ? [.. names.EnumerateArray().Where(static item => item.ValueKind != JsonValueKind.Null).Select(static item => item.GetString()!)] : [];

    /// <summary>Gets a member as a text that does not depend on white space, or on how a text is escaped.</summary>
    private static string? GetText(JsonElement value, string name) => value.TryGetProperty(name, out var member) ? JsonSerializer.Serialize(member) : null;

    private static string GetJson(JsonElement value, string name) => value.TryGetProperty(name, out var member) ? member.GetRawText() : "none";
}
