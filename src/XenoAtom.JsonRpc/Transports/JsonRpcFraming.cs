// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// How a <see cref="JsonRpcStreamTransport"/> finds the end of a message.
/// </summary>
public enum JsonRpcFraming
{
    /// <summary>A header with the size before each message, as in the language server protocol: <c>Content-Length: 123</c> and an empty line.</summary>
    ContentLength,

    /// <summary>One message on each line. The JSON of a message contains no line break.</summary>
    Lines,
}
