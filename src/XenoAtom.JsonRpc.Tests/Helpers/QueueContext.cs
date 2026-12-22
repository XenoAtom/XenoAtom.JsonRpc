// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Collections.Concurrent;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>A context with a thread of its own, as an event loop has it.</summary>
internal sealed class QueueContext : SynchronizationContext, IDisposable
{
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = [];
    private readonly Thread _thread;

    public QueueContext()
    {
        _thread = new Thread(Run) { IsBackground = true };
        _thread.Start();
    }

    /// <summary>How often something was posted.</summary>
    public int PostCount;

    public int ThreadId => _thread.ManagedThreadId;

    public override void Post(SendOrPostCallback callback, object? state)
    {
        Interlocked.Increment(ref PostCount);
        try
        {
            _queue.Add((callback, state));
        }
        catch (InvalidOperationException)
        {
            // A test that failed leaves code behind that still ends. An exception here would end the process and hide the error of the test.
            base.Post(callback, state);
        }
    }

    public Task<T> RunAsync<T>(Func<Task<T>> function)
    {
        var result = new TaskCompletionSource<Task<T>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Add((_ => result.SetResult(function()), null));
        return result.Task.Unwrap();
    }

    public void Dispose()
    {
        _queue.CompleteAdding();
        _thread.Join();
    }

    private void Run()
    {
        SetSynchronizationContext(this);
        foreach (var (callback, state) in _queue.GetConsumingEnumerable()) callback(state);
    }
}
