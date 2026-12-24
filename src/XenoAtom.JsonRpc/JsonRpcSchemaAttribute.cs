// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// Describes a record with a JSON Schema: the source generator writes it from the types, the initial values and the comments of the record, and the build compares it with the published one.
/// </summary>
/// <param name="name">The name of the schema, for example <c>sample.clock.settings</c>. It is also the name of its file, <c>sample.clock.settings.schema.json</c>.</param>
/// <remarks>
/// Another attribute can derive from this one. The generator finds the name by the name of the constructor parameter, <paramref name="name"/>, and does not run the constructor. So a constructor that changes it is an error.
/// With <see cref="JsonRpcSchemaKeywordAttribute"/>, the other arguments of such an attribute become a part of the schema.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public class JsonRpcSchemaAttribute(string name) : Attribute
{
    /// <summary>Gets the name of the schema.</summary>
    public string Name { get; } = name;

    /// <summary>Gets or sets the <see cref="System.Text.Json.Serialization.JsonSerializerContext"/> that reads and writes the record. It is required.</summary>
    public Type? Json { get; set; }
}
