// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// Limits how many values a list or a dictionary has in a record with a <see cref="JsonRpcSchemaAttribute"/>.
/// </summary>
/// <param name="count">The highest number of values, from 1.</param>
/// <remarks>
/// This attribute exists because the one of .NET, <c>[MaxLength]</c>, gives a warning about trimming.
/// </remarks>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter)]
public sealed class MaxCountAttribute(int count) : Attribute
{
    /// <summary>Gets the highest number of values.</summary>
    public int Count { get; } = count;
}
