// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// Tells that calling a method twice does the same as calling it once. When the connection ends during a call, the call is sent once more, on the next connection.
/// </summary>
/// <remarks>
/// On a method that returns an <see cref="IAsyncEnumerable{T}"/> it means that the stream begins with the current state, so it can be asked again at any time.
/// When the connection ends, the enumeration goes on with the next connection, and its code sees the current state again instead of an exception.
/// Such a stream has to give a value at its start: until the next value arrives, it goes on only once, and a second end of the connection is an exception.
/// </remarks>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class IdempotentAttribute : Attribute;
