// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// Generates a draft 7 JSON Schema from a class or record. The build compares it with the published schema.
/// </summary>
/// <param name="name">The schema name without the file extension. For example, <c>sample.clock.settings</c> produces <c>sample.clock.settings.schema.json</c>.</param>
/// <remarks>
/// The generator reads arguments where the attribute is used. It does not run constructors.
/// A derived attribute must pass its parameter <paramref name="name"/> unchanged to the base constructor.
/// Mark other parameters or properties with <see cref="JsonRpcSchemaKeywordAttribute"/> to include them in the schema.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public class JsonRpcSchemaAttribute(string name) : Attribute
{
    /// <summary>Gets the name of the schema.</summary>
    public string Name { get; } = name;

    /// <summary>Gets or sets the <see cref="System.Text.Json.Serialization.JsonSerializerContext"/> that reads and writes the record. It is required.</summary>
    public Type? Json { get; set; }
}
