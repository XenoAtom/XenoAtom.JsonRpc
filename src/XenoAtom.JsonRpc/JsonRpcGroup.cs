// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// Sends several calls in one message: the calls that this thread makes between <see cref="Begin"/> and <see cref="Dispose"/>, one message for each connection.
/// </summary>
/// <remarks>
/// <para>The service starts the calls in their order, before it reads another message, and sends the answers together, in as many messages as their size needs. A group is an envelope and not a transaction: when the third call fails, the first two have happened.</para>
/// <para>Put only calls together that end soon. The answers wait for the slowest call, also beyond the deadlines of the others.</para>
/// <para>A call that does not fit fails when it is made: see <see cref="JsonRpcOptions.MaxGroupCalls"/> and <see cref="JsonRpcOptions.MaxMessageBytes"/>. One that is cancelled before the end of the block is not sent.</para>
/// <para>A stream that is enumerated in the block is opened with the group. Asking for its next values is never part of a group, because the other answers would wait for them.</para>
/// <para>The calls leave with <see cref="Dispose"/>, so an <c>await</c> inside of the block would wait for ever. It does not compile, because a <see langword="ref"/> struct cannot be alive there. With runtime async, the compiler of SDK 11.0.101 misses this error: then <see cref="Dispose"/> throws, and the calls fail with <see cref="JsonRpcErrorCodes.WrongState"/>.</para>
/// <para>A method of a service that returns or begins to wait while its group is open has the same mistake. The connection ends the group then: its calls fail with <see cref="JsonRpcErrorCodes.WrongState"/>, and <see cref="JsonRpcOptions.OnFailure"/> gets the mistake.</para>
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
    // Null for a group inside of another one.
    private readonly OpenGroup? _group;

    // False only when an await has lost the content of this struct, or Begin was not called.
    private readonly bool _hasBegun;

    private JsonRpcGroup(OpenGroup? group)
    {
        _group = group;
        _hasBegun = true;
    }

    /// <summary>
    /// Begins a group on this thread. A group inside of another one joins it, and its calls leave with the outer one.
    /// </summary>
    /// <returns>The group. Dispose it on the same thread.</returns>
    public static JsonRpcGroup Begin() => new(OpenGroup.Begin());

    /// <summary>Gets whether this thread has an open group. An event loop can check it after each of its own callbacks to find one that was never disposed.</summary>
    public static bool IsOpen => OpenGroup.OfThread is not null;

    /// <summary>
    /// Sends the calls of the group. For a group inside of another one it does nothing.
    /// </summary>
    /// <exception cref="InvalidOperationException">There was an <c>await</c> in the block, or the group was already disposed. Its calls that are not sent fail.</exception>
    public void Dispose()
    {
        if (!_hasBegun) OpenGroup.EndLost();
        _group?.End();
    }
}
