// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc.Generators;

/// <summary>
/// Writes the schema of a record: a JSON Schema draft 7, with each type at its place and without a <c>$ref</c>.
/// </summary>
/// <remarks>
/// <para>
/// Projects commit this document, and <c>SchemaComparer</c> of XenoAtom.JsonRpc.Build compares it with the one of a later build, also of a later version of this library.
/// So the schema of a type must never change. There, each keyword of a member that begins with <c>x-</c> is a part of its type, unless that class knows it. So a new one that is written here must be known there first.
/// </para>
/// <para>
/// The document has <c>x-enum-descriptions</c>, the comments of the values of an enum, <c>x-replaced-by</c>, the member that replaces another one, and the keywords of <c>[JsonRpcSchemaKeyword]</c>, which are not in JSON Schema.
/// Beside <c>x-replaced-by</c>, it has <c>deprecated</c> of a later draft, which editors know.
/// </para>
/// </remarks>
internal static class SchemaWriter
{
    /// <summary>The build uses this marker to distinguish our documents from other draft 7 schemas.</summary>
    public const string Marker = "x-jsonrpc-schema";

    /// <summary>The descriptions of the values of an enum.</summary>
    public const string EnumDescriptions = "x-enum-descriptions";

    /// <summary>The JSON name of the member that replaces another one.</summary>
    public const string ReplacedBy = "x-replaced-by";

    /// <summary>
    /// Writes the schema.
    /// </summary>
    /// <param name="name">Its name.</param>
    /// <param name="record">The record.</param>
    public static string Write(string name, SchemaNode record)
    {
        var json = new JsonText();
        json.StartObject();
        json.Write("$schema", "\"http://json-schema.org/draft-07/schema#\"");
        json.Write("title", Literals.ToJson(name));
        json.Write(Marker, "true");
        WriteContent(json, record);
        json.EndObject();
        return json.ToString();
    }

    private static void WriteContent(JsonText json, SchemaNode node)
    {
        if (node.Description.Length > 0) json.Write("description", Literals.ToJson(node.Description));
        var (type, others) = node.Shape is TypeShape.Enum ? ("string", []) : node.Shape is TypeShape.Object ? ("object", []) : OpenRpcWriter.GetSimpleSchema(node.Shape);
        json.Write("type", node.CanBeNull ? $"[\"{type}\", \"null\"]" : $"\"{type}\"");

        // A range can hide the difference between two integer types. Keep their formats even then.
        var format = node.Shape switch
        {
            TypeShape.Byte => "uint8",
            TypeShape.SByte => "int8",
            TypeShape.Int16 => "int16",
            TypeShape.UInt16 => "uint16",
            TypeShape.Int32 => "int32",
            TypeShape.UInt32 => "uint32",
            _ => null,
        };
        if (format is not null) json.Write("format", Literals.ToJson(format));

        // The limits of the type, unless the property has its own, which are never wider
        foreach (var (key, value) in others)
        {
            if (!(key == "minimum" && node.Minimum is not null) && !(key == "maximum" && node.Maximum is not null)) json.Write(key, value);
        }

        if (node.Minimum is { } minimum) json.Write("minimum", minimum);
        if (node.Maximum is { } maximum) json.Write("maximum", maximum);
        if (node.MinLength is { } minLength) json.Write("minLength", Literals.ToText(minLength));
        if (node.MaxLength is { } maxLength) json.Write("maxLength", Literals.ToText(maxLength));
        if (node.MaxCount is { } maxCount) json.Write(node.Shape == TypeShape.List ? "maxItems" : "maxProperties", Literals.ToText(maxCount));
        if (node.Shape == TypeShape.Enum) WriteEnum(json, node);
        if (node.Shape == TypeShape.Object) WriteMembers(json, node);
        if (node.Element is { } element)
        {
            json.StartObject(node.Shape == TypeShape.List ? "items" : "additionalProperties");
            WriteContent(json, element);
            json.EndObject();
        }

        if (node.DefaultJson is { } defaultJson) json.Write("default", defaultJson);
        if (node.ReplacedBy is { } replacement)
        {
            json.Write("deprecated", "true");
            json.Write(ReplacedBy, Literals.ToJson(replacement));
        }

        foreach (var (key, value) in node.Keywords) json.Write(key, value);
    }

    private static void WriteEnum(JsonText json, SchemaNode node)
    {
        json.StartArray("enum");
        foreach (var value in node.Values) json.Write(null, Literals.ToJson(value.JsonName));
        if (node.CanBeNull) json.Write(null, "null"); // Draft 7 refuses what is not in the list, whatever the type says
        json.EndArray();
        json.StartObject(EnumDescriptions);
        foreach (var value in node.Values) json.Write(value.JsonName, Literals.ToJson(value.Documentation));
        json.EndObject();
    }

    private static void WriteMembers(JsonText json, SchemaNode node)
    {
        json.StartObject("properties");
        foreach (var member in node.Members)
        {
            json.StartObject(member.Name);
            WriteContent(json, member.Value);
            json.EndObject();
        }

        json.EndObject();
        if (node.Members.Any(static member => member.IsRequired)) json.WriteArray("required", node.Members.Where(static member => member.IsRequired).Select(static member => member.Name));
        json.Write("additionalProperties", "false");
    }
}
