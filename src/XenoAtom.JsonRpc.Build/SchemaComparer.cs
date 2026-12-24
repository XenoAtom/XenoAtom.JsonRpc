// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace XenoAtom.JsonRpc.Build;

/// <summary>
/// Compares two schemas of a record with the same name. A schema has no version: JSON that somebody has stored stays valid and keeps its meaning.
/// </summary>
/// <remarks>
/// <code>
/// Change                                                     | Result
/// -----------------------------------------------------------+-----------
/// Member, or value of an enum, gone or renamed               | breaking
/// Another type or format of a value                          | breaking
/// Limit narrower or new, or cannot be null and could         | breaking
/// Keyword of a member that begins with x-, other, new, gone  | breaking, because it is a part of the type
/// Member new and required, or required and was optional      | breaking
/// Member, or value of an enum, new                           | compatible
/// Limit wider or gone, or can be null and could not          | compatible
/// Member optional, and was required                          | compatible
/// Another default value                                      | compatible
/// Keyword of the record that begins with x-, other, new, gone| compatible
/// Descriptions, order of members and values                  | no change
/// </code>
/// <para>
/// Another keyword that this class does not know is no change: a newer version of this library can write more into a schema.
/// </para>
/// </remarks>
internal sealed class SchemaComparer
{
    /// <summary>The comments of the values of an enum: the only keyword with <c>x-</c> of this library.</summary>
    private const string EnumDescriptions = "x-enum-descriptions";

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
        var (oldMembers, newMembers) = (oldObject.GetProperty("properties"), newObject.GetProperty("properties"));
        var (oldRequired, newRequired) = (GetNames(oldObject, "required"), GetNames(newObject, "required"));
        foreach (var member in oldMembers.EnumerateObject())
        {
            var subject = $"'{path}{member.Name}'";
            string[] memberPlace = [.. place, $"{JsonSerializer.Serialize(member.Name)}: {{"];
            if (!newMembers.TryGetProperty(member.Name, out var newMember))
            {
                Add(true, $"{subject} is gone", memberPlace);
                continue;
            }

            var (wasRequired, isRequired) = (oldRequired.Contains(member.Name), newRequired.Contains(member.Name));
            if (wasRequired != isRequired) Add(isRequired, $"{subject} is {(isRequired ? "required and was optional" : "optional and was required")}", memberPlace);
            var hasSameType = CompareValue(path + member.Name, member.Value, newMember, memberPlace);
            if (hasSameType && wasRequired == isRequired && GetText(member.Value, "default") != GetText(newMember, "default"))
                Add(false, $"{subject} has the default value {GetJson(newMember, "default")} and had {GetJson(member.Value, "default")}", memberPlace);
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

        if (oldValue.TryGetProperty("items", out var oldItems)) CompareValue(path + "/*", oldItems, newValue.GetProperty("items"), [.. place, "\"items\": {"]);
        if (!oldValue.TryGetProperty("additionalProperties", out var oldEntry) || oldEntry.ValueKind != JsonValueKind.Object) return true;
        var newEntry = newValue.GetProperty("additionalProperties");
        string[] entryPlace = [.. place, "\"additionalProperties\": {"];
        CompareKeywords($"'{path}/*'", oldEntry, newEntry, isBreaking: true, entryPlace);
        CompareMembers(path + "/*/", oldEntry, newEntry, entryPlace);
        return true;
    }

    private void CompareLimit(string subject, string text, bool isUpper, JsonElement oldValue, JsonElement newValue, string keyword, string[] place)
    {
        var hadLimit = oldValue.TryGetProperty(keyword, out var oldLimit);
        var hasLimit = newValue.TryGetProperty(keyword, out var newLimit);
        if (!hadLimit && !hasLimit) return;
        var difference = !hasLimit ? 1 : !hadLimit ? -1 : isUpper ? CompareNumbers(newLimit, oldLimit) : CompareNumbers(oldLimit, newLimit);
        if (difference == 0) return;
        Add(difference < 0, $"{subject} has {(hasLimit ? $"the {text} {newLimit.GetRawText()}" : $"no {text}")} and had {(hadLimit ? oldLimit.GetRawText() : "none")}", place);
    }

    private static int CompareNumbers(JsonElement first, JsonElement second) =>
        first.TryGetDecimal(out var firstDecimal) && second.TryGetDecimal(out var secondDecimal) ? firstDecimal.CompareTo(secondDecimal) : first.GetDouble().CompareTo(second.GetDouble());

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

        static IEnumerable<string> GetKeywords(JsonElement value) => value.EnumerateObject().Select(static member => member.Name).Where(static name => name.StartsWith("x-", StringComparison.Ordinal) && name != EnumDescriptions);

        static string GetKeyword(JsonElement value, string name) => value.TryGetProperty(name, out _) ? $"'{name}' {GetJson(value, name)}" : $"no '{name}'";
    }

    /// <summary>Gets what a value is, with its format and without its limits.</summary>
    private static string GetType(JsonElement value, out bool canBeNull)
    {
        var type = value.GetProperty("type");
        canBeNull = type.ValueKind == JsonValueKind.Array;
        var name = canBeNull ? type.EnumerateArray().Select(static item => item.GetString()!).First(static item => item != "null") : type.GetString()!;
        if (value.TryGetProperty("enum", out _)) name = "enum";
        return string.Join(", ", s_typeKeywords.Where(keyword => value.TryGetProperty(keyword, out _)).Select(keyword => $"{keyword} {value.GetProperty(keyword).GetString()}").Prepend(name));
    }

    /// <summary>Gets a list of names. The list of an enum that can be null contains null too.</summary>
    private static List<string> GetNames(JsonElement value, string name) =>
        value.TryGetProperty(name, out var names) ? [.. names.EnumerateArray().Where(static item => item.ValueKind != JsonValueKind.Null).Select(static item => item.GetString()!)] : [];

    /// <summary>Gets a member as a text that does not depend on white space, or on how a text is escaped.</summary>
    private static string? GetText(JsonElement value, string name) => value.TryGetProperty(name, out var member) ? JsonSerializer.Serialize(member) : null;

    private static string GetJson(JsonElement value, string name) => value.TryGetProperty(name, out var member) ? member.GetRawText() : "none";
}
