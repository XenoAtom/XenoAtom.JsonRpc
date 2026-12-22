// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using XenoAtom.JsonRpc.Generated;

namespace XenoAtom.JsonRpc;

/// <summary>
/// A method for <see cref="JsonRpcDynamicClient"/>: its name, and what a caller has to know of it. It can be used for any number of calls.
/// </summary>
/// <remarks>
/// The OpenRPC description of a contract has all of it. Whether the method is a stream (<c>x-stream</c>) or a one-way method (<c>x-one-way</c>) decides which method of the client calls it.
/// </remarks>
public sealed class JsonRpcDynamicMethod
{
    /// <summary>
    /// Creates a method.
    /// </summary>
    /// <param name="name">The full name on the wire, for example <c>sample.clock/setTime</c>, <c>sample.clock.v2/setTime</c> or <c>rpc.discover</c>. The other side decides whether it knows the name.</param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty, or begins with <c>$/</c>. These methods belong to the connection.</exception>
    public JsonRpcDynamicMethod(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (name.StartsWith("$/", StringComparison.Ordinal)) throw new ArgumentException($"The method '{name}' belongs to the connection.", nameof(name));
        Name = name;
    }

    /// <summary>Gets the full name on the wire.</summary>
    public string Name { get; }

    /// <summary>
    /// Gets how long a call can take, <c>x-deadline-seconds</c> in a description. The default is <see langword="null"/> for <see cref="JsonRpcOptions.Deadline"/> of the connection. <see cref="Timeout.InfiniteTimeSpan"/> means no deadline.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The time is negative.</exception>
    public TimeSpan? Deadline
    {
        get;
        init
        {
            if (value is { } deadline) ArgumentOutOfRangeException.ThrowIfLessThan(deadline, Timeout.InfiniteTimeSpan, nameof(value));
            field = value;
        }
    }

    /// <summary>
    /// Gets whether the method can run twice without harm, <c>x-idempotent</c> in a description. Then a call or a stream goes on with the next connection when its own one ends, as with <see cref="IdempotentAttribute"/>.
    /// </summary>
    public bool IsIdempotent { get; init; }

    /// <inheritdoc />
    public override string ToString() => Name;

    /// <summary>Gets the method for one call.</summary>
    /// <param name="kind">What the caller expects.</param>
    /// <param name="hasParameters">Whether the call has parameters.</param>
    internal JsonRpcMethodInfo GetInfo(JsonRpcMethodFlags kind, bool hasParameters)
        => new(Name, kind | (IsIdempotent ? JsonRpcMethodFlags.Idempotent : JsonRpcMethodFlags.None), [], hasParameters) { Deadline = Deadline };
}
