// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// Marks a property as replaced by another property of the same root record.
/// The build allows removal of the old property only if the last published schema marks it as replaced.
/// </summary>
/// <param name="name">The C# name of the replacement, for example <c>nameof(Sources)</c>. It must name a different public property in the same record's JSON. The replacement cannot itself be marked as replaced.</param>
/// <remarks>
/// On a record with <see cref="JsonRpcSchemaAttribute"/>, apply the mark to the old property or its positional parameter, not both.
/// A property of a dictionary entry cannot have a replacement.
/// The generator writes <c>"deprecated": true</c> and <c>"x-replaced-by"</c> with the JSON name of the replacement.
/// The attribute does not change how JSON is read or convert values. Never reuse the JSON name of a removed property.
/// </remarks>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter)]
public sealed class ReplacedByAttribute(string name) : Attribute
{
    /// <summary>Gets the C# name of the property that replaces this one.</summary>
    public string Name { get; } = name;
}
