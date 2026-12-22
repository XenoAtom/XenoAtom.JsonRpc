// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// Marks a method that uses an array where a span would be natural, because it contains an <c>await</c>. With runtime async, the compiler of SDK 11.0.101 does not report
/// a span that is used after an <c>await</c> (https://github.com/dotnet/roslyn/issues/86469). Change these methods when the compiler is corrected.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
internal sealed class ArrayInsteadOfSpanAttribute : Attribute;
