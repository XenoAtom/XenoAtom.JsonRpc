// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc.Generators;

/// <summary>
/// A part of a schema: the record, one of its members, or the values of a list or of a dictionary. <see cref="SchemaParser"/> fills it and <see cref="SchemaWriter"/> writes it.
/// It is no model of the generator, which keeps only the finished document.
/// </summary>
internal sealed class SchemaNode(TypeShape shape)
{
    /// <summary>The kind of the value: a simple one, an enum, a list, a dictionary or an object.</summary>
    public TypeShape Shape { get; } = shape;

    public bool CanBeNull { get; init; }

    public string Description { get; init; } = "";

    /// <summary>The limits of a number in JSON, or null when only its type limits it.</summary>
    public string? Minimum { get; set; }

    public string? Maximum { get; set; }

    /// <summary>The limits for the length of a text.</summary>
    public int? MinLength { get; set; }

    public int? MaxLength { get; set; }

    /// <summary>The highest number of values of a list or a dictionary.</summary>
    public int? MaxCount { get; set; }

    /// <summary>The values of an enum.</summary>
    public EquatableArray<EnumValueModel> Values { get; init; }

    /// <summary>The values of a list or a dictionary.</summary>
    public SchemaNode? Element { get; init; }

    /// <summary>The members of an object.</summary>
    public List<SchemaMember> Members { get; } = [];

    /// <summary>The default value in JSON, or null for a required member and for what is no member.</summary>
    public string? DefaultJson { get; set; }

    /// <summary>The JSON name of the member that replaces this one, or null when none does.</summary>
    public string? ReplacedBy { get; set; }

    /// <summary>Whether to add the writeOnly annotation to this value.</summary>
    public bool IsWriteOnly { get; set; }

    /// <summary>The keywords of <c>[JsonRpcSchemaKeyword]</c>, each with its value in JSON.</summary>
    public List<(string Key, string Json)> Keywords { get; } = [];
}

/// <param name="Name">The name in JSON.</param>
/// <param name="Value">Its schema.</param>
/// <param name="IsRequired">Whether an object without it is refused.</param>
internal sealed record SchemaMember(string Name, SchemaNode Value, bool IsRequired);
