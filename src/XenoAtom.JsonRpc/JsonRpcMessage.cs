// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// One message of a <see cref="IJsonRpcTransport"/>.
/// </summary>
/// <param name="Json">The JSON in UTF-8, without a byte order mark. See <see cref="IJsonRpcTransport"/> for how long it is valid.</param>
/// <param name="Attachments">What cannot be JSON, such as file descriptors, in the order in which the JSON names them.</param>
public readonly record struct JsonRpcMessage(ReadOnlyMemory<byte> Json, IReadOnlyList<IDisposable> Attachments)
{
    /// <summary>What cannot be JSON, such as file descriptors, in the order in which the JSON names them. It is empty when a transport did not set it.</summary>
    public IReadOnlyList<IDisposable> Attachments { get => field ?? []; init; } = Attachments;

    /// <summary>
    /// Creates a message without attachments.
    /// </summary>
    /// <param name="json">The JSON in UTF-8.</param>
    public JsonRpcMessage(ReadOnlyMemory<byte> json) : this(json, [])
    {
    }
}
