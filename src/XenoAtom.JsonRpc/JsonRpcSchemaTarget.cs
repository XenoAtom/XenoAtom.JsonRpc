// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// Specifies what a <see cref="JsonRpcSchemaKeywordAttribute"/> describes.
/// </summary>
public enum JsonRpcSchemaTarget
{
    /// <summary>The record or the property that has the attribute.</summary>
    Value = 0,

    /// <summary>A string property or each string in a list.</summary>
    Text = 1,

    /// <summary>The keys of a dictionary. The keyword appears on the dictionary, beside <c>additionalProperties</c>.</summary>
    Keys = 2,
}
