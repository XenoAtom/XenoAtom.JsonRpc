// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// What a <see cref="JsonRpcSchemaKeywordAttribute"/> describes.
/// </summary>
public enum JsonRpcSchemaTarget
{
    /// <summary>The record or the property that has the attribute.</summary>
    Value,

    /// <summary>The text of a property, or each text of its list.</summary>
    Text,

    /// <summary>The keys of a dictionary. The keyword is beside the schema of its values.</summary>
    Keys,
}
