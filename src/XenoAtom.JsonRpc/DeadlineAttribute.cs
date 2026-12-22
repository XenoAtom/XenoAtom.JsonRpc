// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// Sets how long a call of a method can take, instead of <see cref="JsonRpcOptions.Deadline"/>.
/// </summary>
/// <param name="seconds">The time in seconds, more than 0.</param>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class DeadlineAttribute(double seconds) : Attribute
{
    /// <summary>Gets the time in seconds.</summary>
    public double Seconds { get; } = seconds;
}
