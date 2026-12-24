// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// Writes a value of an attribute into the schema of a record with a <see cref="JsonRpcSchemaAttribute"/>. It is on a constructor parameter or on a property of an attribute of your own.
/// </summary>
/// <param name="key">The keyword in the schema. It begins with <c>x-</c>, for example <c>x-unit</c>.</param>
/// <remarks>
/// The value of an enum is written by its name. <see langword="null"/> and <see langword="false"/> are left out, as is a property that is not set where the attribute is used.
/// </remarks>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property)]
public sealed class JsonRpcSchemaKeywordAttribute(string key) : Attribute
{
    /// <summary>Gets the keyword in the schema.</summary>
    public string Key { get; } = key;

    /// <summary>Gets or sets what the keyword describes. The attribute is an error where the schema has no such thing.</summary>
    public JsonRpcSchemaTarget Target { get; set; }
}
