// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// Marks a property of a record with a <see cref="JsonRpcSchemaAttribute"/> as replaced by another property of the same record.
/// Once the schema is published with the mark, a later version of the record can remove the property.
/// </summary>
/// <param name="name">The C# name of the property that replaces this one, for example <c>nameof(Sources)</c>. It must be a public property of the same record that is in its JSON and is not replaced itself.</param>
/// <remarks>
/// The generator adds <c>"deprecated": true</c> and <c>"x-replaced-by"</c> with the JSON name of the other property to the schema.
/// The mark is only for the properties of the root record, and not for those of a record in a dictionary.
/// It does not change how JSON is read, and it does not convert values. Never use the name of a removed property again.
/// </remarks>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter)]
public sealed class ReplacedByAttribute(string name) : Attribute
{
    /// <summary>Gets the C# name of the property that replaces this one.</summary>
    public string Name { get; } = name;
}
