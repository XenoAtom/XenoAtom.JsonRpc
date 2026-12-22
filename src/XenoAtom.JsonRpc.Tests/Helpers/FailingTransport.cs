// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc.Tests;

/// <summary>A transport whose sending fails from the moment the test chooses. Receiving goes on.</summary>
internal sealed class FailingTransport(IJsonRpcTransport inner) : IJsonRpcTransport
{
    private volatile bool _isFailing;
    private volatile bool _isRefusing;

    /// <summary>Lets each following send fail.</summary>
    /// <param name="isRefusing">Whether the message certainly does not leave. Otherwise it arrives, and the transport fails after that.</param>
    public void Fail(bool isRefusing)
    {
        _isRefusing = isRefusing;
        _isFailing = true;
    }

    public async ValueTask SendAsync(JsonRpcMessage message, CancellationToken cancellationToken)
    {
        var isFailing = _isFailing;
        if (isFailing && _isRefusing) throw new JsonRpcException(JsonRpcErrorCodes.Unavailable, "EPIPE");
        await inner.SendAsync(message, cancellationToken).ConfigureAwait(false);
        if (isFailing) throw new IOException("broken");
    }

    public ValueTask<JsonRpcMessage?> ReceiveAsync(int maxBytes, CancellationToken cancellationToken) => inner.ReceiveAsync(maxBytes, cancellationToken);

    public ValueTask DisposeAsync() => inner.DisposeAsync();
}
