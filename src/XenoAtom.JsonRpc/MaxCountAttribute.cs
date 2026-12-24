// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// Sets the maximum number of items in a list or entries in a dictionary in a generated JSON Schema.
/// </summary>
/// <param name="count">The maximum count. The generator reports an error if it is less than 1.</param>
/// <remarks>
/// Unlike <c>[MaxLength]</c>, this attribute does not cause a trimming warning. It does not validate values at runtime.
/// </remarks>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter)]
public sealed class MaxCountAttribute(int count) : Attribute
{
    /// <summary>Gets the highest number of values.</summary>
    public int Count { get; } = count;
}
