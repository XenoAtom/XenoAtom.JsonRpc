// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// Sends several calls in one message: the calls that this thread makes between <see cref="Begin"/> and <see cref="Dispose"/>, one message for each connection.
/// </summary>
/// <remarks>
/// <para>The service starts the calls in their order, before it reads another message, and sends all answers together. A group is an envelope and not a transaction: when the third call fails, the first two have happened.</para>
/// <para>The calls leave with <see cref="Dispose"/>, so an <c>await</c> inside of the block would wait for ever. It does not compile, because a <see langword="ref"/> struct cannot be alive there.</para>
/// </remarks>
/// <example>
/// <code>
/// Task set;
/// Task&lt;ClockState&gt; state;
/// using (JsonRpcGroup.Begin())
/// {
///     set = clock.SetTimeAsync(DateTimeOffset.UtcNow, default);
///     state = clock.GetStateAsync(default);
/// }
/// await set;
/// </code>
/// </example>
public readonly ref struct JsonRpcGroup
{
    /// <summary>
    /// Begins a group on this thread. A group inside of another one joins it, and its calls leave with the outer one.
    /// </summary>
    /// <returns>The group. Dispose it on the same thread.</returns>
    public static JsonRpcGroup Begin() => throw new NotImplementedException();

    /// <summary>Gets whether this thread has an open group. An event loop can check it to find one that was never disposed.</summary>
    public static bool IsOpen => throw new NotImplementedException();

    /// <summary>
    /// Sends the calls of the group. For a group inside of another one it does nothing.
    /// </summary>
    /// <exception cref="InvalidOperationException">The group belongs to another thread, or it was already disposed. Its calls fail.</exception>
    public void Dispose() => throw new NotImplementedException();
}
