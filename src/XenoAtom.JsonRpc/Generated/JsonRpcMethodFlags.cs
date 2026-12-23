// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc.Generated;

/// <summary>
/// For generated code: what the attributes and the result of a method say.
/// </summary>
[Flags]
public enum JsonRpcMethodFlags
{
    /// <summary>A call with an answer.</summary>
    None = 0,

    /// <summary>The method has a <see cref="OneWayAttribute"/>.</summary>
    OneWay = 1,

    /// <summary>The method has an <see cref="IdempotentAttribute"/>.</summary>
    Idempotent = 2,

    /// <summary>The method returns an <see cref="IAsyncEnumerable{T}"/>.</summary>
    Stream = 4,

    /// <summary>The result, or a value of the stream, can be <see langword="null"/>. Without this flag, an answer with <c>null</c> is an error for the client.</summary>
    NullableResult = 8,

    /// <summary>The method returns an object with a connection of its own. See <see cref="JsonRpcObjectAttribute"/>.</summary>
    Object = 16,
}
