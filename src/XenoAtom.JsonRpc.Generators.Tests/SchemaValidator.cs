// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text.Json;
using System.Text.RegularExpressions;

namespace XenoAtom.JsonRpc.Generators.Tests;

/// <summary>
/// Validates JSON with a JSON Schema draft 7: the keywords that the schemas of OpenRPC and of our descriptions use. Another keyword is an error, so nothing is skipped in silence.
/// </summary>
/// <param name="root">The document that contains the schemas.</param>
/// <param name="others">The documents that it refers to by their address.</param>
internal sealed class SchemaValidator(JsonElement root, IReadOnlyDictionary<string, JsonElement>? others = null)
{
    private static readonly HashSet<string> s_annotations = ["$id", "$schema", "$comment", "title", "description", "default", "examples", "definitions", "readOnly", "contentEncoding", "deprecated"];

    /// <summary>
    /// Validates a value.
    /// </summary>
    /// <returns>The errors with their place in the value.</returns>
    public List<string> Validate(JsonElement value) => Validate(root, value);

    public List<string> Validate(JsonElement schema, JsonElement value)
    {
        var errors = new List<string>();
        Validate(root, schema, value, "$", errors);
        return errors;
    }

    private bool IsValid(JsonElement document, JsonElement schema, JsonElement value)
    {
        var errors = new List<string>();
        Validate(document, schema, value, "", errors);
        return errors.Count == 0;
    }

    private void Validate(JsonElement document, JsonElement schema, JsonElement value, string path, List<string> errors)
    {
        if (schema.ValueKind is JsonValueKind.True) return;
        if (schema.ValueKind is JsonValueKind.False)
        {
            errors.Add($"{path}: nothing is allowed here");
            return;
        }

        // Draft 7 ignores what is beside a $ref
        if (schema.TryGetProperty("$ref", out var reference))
        {
            var (target, targetSchema) = Resolve(document, reference.GetString()!);
            Validate(target, targetSchema, value, path, errors);
            return;
        }

        foreach (var keyword in schema.EnumerateObject())
        {
            var expected = keyword.Value;
            var valid = keyword.Name switch
            {
                _ when s_annotations.Contains(keyword.Name) || keyword.Name.StartsWith("x-", StringComparison.Ordinal) => true,
                "type" => expected.ValueKind == JsonValueKind.Array ? expected.EnumerateArray().Any(type => HasType(type.GetString()!, value)) : HasType(expected.GetString()!, value),
                "enum" => expected.EnumerateArray().Any(item => JsonElement.DeepEquals(item, value)),
                "const" => JsonElement.DeepEquals(expected, value),
                "minimum" => value.ValueKind != JsonValueKind.Number || value.GetDecimal() >= expected.GetDecimal(),
                "maximum" => value.ValueKind != JsonValueKind.Number || value.GetDecimal() <= expected.GetDecimal(),
                "exclusiveMinimum" => value.ValueKind != JsonValueKind.Number || value.GetDecimal() > expected.GetDecimal(),
                "minLength" => value.ValueKind != JsonValueKind.String || value.GetString()!.EnumerateRunes().Count() >= expected.GetInt32(),
                "pattern" => value.ValueKind != JsonValueKind.String || Regex.IsMatch(value.GetString()!, expected.GetString()!, RegexOptions.ECMAScript),
                "format" => value.ValueKind != JsonValueKind.String || HasFormat(expected.GetString()!, value.GetString()!),
                "maxLength" => value.ValueKind != JsonValueKind.String || value.GetString()!.EnumerateRunes().Count() <= expected.GetInt32(),
                "maxItems" => value.ValueKind != JsonValueKind.Array || value.GetArrayLength() <= expected.GetInt32(),
                "maxProperties" => value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Count() <= expected.GetInt32(),
                "minItems" => value.ValueKind != JsonValueKind.Array || value.GetArrayLength() >= expected.GetInt32(),
                "uniqueItems" => value.ValueKind != JsonValueKind.Array || !expected.GetBoolean() || value.EnumerateArray().Select(static item => item.GetRawText()).Distinct().Count() == value.GetArrayLength(),
                "required" => value.ValueKind != JsonValueKind.Object || expected.EnumerateArray().All(name => value.TryGetProperty(name.GetString()!, out _)),
                "oneOf" => expected.EnumerateArray().Count(item => IsValid(document, item, value)) == 1,
                "anyOf" => expected.EnumerateArray().Any(item => IsValid(document, item, value)),
                "allOf" => expected.EnumerateArray().All(item => IsValid(document, item, value)),
                "items" => ValidateItems(document, expected, value, path, errors),
                "additionalItems" => true, // Only has a meaning when "items" is an array
                "properties" or "patternProperties" or "additionalProperties" => true, // Below
                "propertyNames" => true, // Only {} and formats in the schemas of the tests
                _ => throw new NotSupportedException($"The keyword {keyword.Name}"),
            };
            if (!valid) errors.Add($"{path}: {keyword.Name} {expected.GetRawText()} for {value.GetRawText()}");
        }

        if (value.ValueKind == JsonValueKind.Object) ValidateMembers(document, schema, value, path, errors);
    }

    private bool ValidateItems(JsonElement document, JsonElement schema, JsonElement value, string path, List<string> errors)
    {
        if (value.ValueKind != JsonValueKind.Array) return true;
        var i = 0;
        foreach (var item in value.EnumerateArray()) Validate(document, schema, item, $"{path}[{i++}]", errors);
        return true;
    }

    private void ValidateMembers(JsonElement document, JsonElement schema, JsonElement value, string path, List<string> errors)
    {
        foreach (var member in value.EnumerateObject())
        {
            var isKnown = false;
            if (schema.TryGetProperty("properties", out var properties) && properties.TryGetProperty(member.Name, out var property))
            {
                isKnown = true;
                Validate(document, property, member.Value, $"{path}.{member.Name}", errors);
            }

            if (schema.TryGetProperty("patternProperties", out var patterns))
            {
                foreach (var pattern in patterns.EnumerateObject().Where(pattern => Regex.IsMatch(member.Name, pattern.Name)))
                {
                    isKnown = true;
                    Validate(document, pattern.Value, member.Value, $"{path}.{member.Name}", errors);
                }
            }

            if (!isKnown && schema.TryGetProperty("additionalProperties", out var additional)) Validate(document, additional, member.Value, $"{path}.{member.Name}", errors);
        }
    }

    private (JsonElement Document, JsonElement Schema) Resolve(JsonElement document, string reference)
    {
        var index = reference.IndexOf('#');
        var address = (index < 0 ? reference : reference[..index]).TrimEnd('/');
        if (address.Length > 0) document = others![address];
        var schema = document;
        if (index >= 0)
        {
            foreach (var part in reference[(index + 1)..].Split('/', StringSplitOptions.RemoveEmptyEntries)) schema = schema.GetProperty(Uri.UnescapeDataString(part).Replace("~1", "/").Replace("~0", "~"));
        }

        return (document, schema);
    }

    private static bool HasType(string type, JsonElement value) => type switch
    {
        "null" => value.ValueKind == JsonValueKind.Null,
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "string" => value.ValueKind == JsonValueKind.String,
        "array" => value.ValueKind == JsonValueKind.Array,
        "object" => value.ValueKind == JsonValueKind.Object,
        "number" => value.ValueKind == JsonValueKind.Number,
        "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number) && decimal.IsInteger(number),
        _ => throw new NotSupportedException($"The type {type}"),
    };

    private static bool HasFormat(string format, string value) => format switch
    {
        "date-time" => Regex.IsMatch(value, @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d+)?(Z|[+-]\d{2}:\d{2})$"),
        "uuid" => Guid.TryParseExact(value, "D", out _),
        "uri" or "uri-reference" or "regex" => true,
        _ => throw new NotSupportedException($"The format {format}"),
    };
}
