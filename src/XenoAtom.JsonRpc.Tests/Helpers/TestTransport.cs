// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc.Tests;

/// <summary>A transport whose sending the test decides. It receives nothing until it is disposed.</summary>
internal sealed class TestTransport(Func<JsonRpcMessage, ValueTask> send) : IJsonRpcTransport
{
    private readonly TaskCompletionSource<JsonRpcMessage?> _end = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool IsDisposed => _end.Task.IsCompleted;

    public ValueTask SendAsync(JsonRpcMessage message, CancellationToken cancellationToken) => send(message);

    public ValueTask<JsonRpcMessage?> ReceiveAsync(int maxBytes, CancellationToken cancellationToken) => new(_end.Task);

    public ValueTask DisposeAsync()
    {
        _end.TrySetResult(null);
        return ValueTask.CompletedTask;
    }
}
