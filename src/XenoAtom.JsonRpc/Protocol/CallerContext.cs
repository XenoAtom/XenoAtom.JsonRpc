// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// Is the current context while a call ends its task, so that the code that awaits the task never continues inside of the read loop.
/// </summary>
/// <remarks>
/// <see cref="TaskCreationOptions.RunContinuationsAsynchronously"/> ensures this too. But a method that is compiled with runtime async then first goes to the pool, and only there it finds out that it has
/// to go on in the context of its caller. This costs a work item of the pool and a change of thread for each call of an event loop. Without the option, an <see langword="await"/> continues directly in its
/// own context or when there is none. This context is neither, so the runtime posts to the context of the caller at once, and an <see langword="await"/> without a context goes to the pool.
/// Only a continuation with <see cref="TaskContinuationOptions.ExecuteSynchronously"/> does not look at the context. So a call that is made without one keeps the option, as it gains nothing here.
/// </remarks>
internal sealed class CallerContext : SynchronizationContext
{
    // The runtime ignores a context whose type is SynchronizationContext itself.
    private static readonly CallerContext s_instance = new();

    /// <summary>Gets the options for the task of a call that is made now.</summary>
    internal static TaskCreationOptions TaskOptions
        => Current is { } context && context.GetType() != typeof(SynchronizationContext) ? TaskCreationOptions.None : TaskCreationOptions.RunContinuationsAsynchronously;

    /// <summary>Makes this context the current one until the result is disposed.</summary>
    internal static Scope Enter()
    {
        var previous = Current;
        SetSynchronizationContext(s_instance);
        return new Scope(previous);
    }

    internal readonly ref struct Scope(SynchronizationContext? previous)
    {
        public void Dispose() => SetSynchronizationContext(previous);
    }
}
