// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text;
using System.Threading.Channels;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>A transport whose sending and receiving the test decides. A receive waits until the test delivers a message or an end, or until the transport is disposed.</summary>
internal sealed class TestTransport(Func<JsonRpcMessage, ValueTask> send) : IJsonRpcTransport
{
    private readonly Channel<string> _incoming = Channel.CreateUnbounded<string>();
    private volatile bool _isDisposed;

    public bool IsDisposed => _isDisposed;

    public Func<int> GetMaxAttachments { get; init; } = static () => 0;

    public int MaxAttachments => GetMaxAttachments();

    /// <summary>Lets the connection receive a message.</summary>
    /// <remarks>It does not set the attachments, as the transport of another library can do.</remarks>
    public void Deliver(string json) => _incoming.Writer.TryWrite(json);

    /// <summary>Lets the connection receive the end, after the messages before it.</summary>
    public void End(Exception? exception = null) => _incoming.Writer.TryComplete(exception);

    public ValueTask SendAsync(JsonRpcMessage message, CancellationToken cancellationToken) => send(message);

    public async ValueTask<JsonRpcMessage?> ReceiveAsync(int maxBytes, CancellationToken cancellationToken)
        => await _incoming.Reader.WaitToReadAsync(CancellationToken.None).ConfigureAwait(false) && _incoming.Reader.TryRead(out var json) ? new JsonRpcMessage { Json = Encoding.UTF8.GetBytes(json) } : null;

    public ValueTask DisposeAsync()
    {
        _isDisposed = true;
        End();
        return ValueTask.CompletedTask;
    }
}
