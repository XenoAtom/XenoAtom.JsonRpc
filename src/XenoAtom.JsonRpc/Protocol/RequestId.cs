// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// The id of a call that the other side made: a number, or a text of at most <see cref="MaxTextLength"/> characters.
/// </summary>
internal readonly record struct RequestId(long Number, string? Text = null)
{
    internal const int MaxTextLength = 128;
}
