// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc.Tests;

/// <summary>Sends nothing before the gate is open.</summary>
/// <param name="inner">The transport that sends.</param>
/// <param name="gate">Ends when the messages can leave.</param>
/// <param name="entered">Ends when the first message waits.</param>
/// <param name="copyAttachment">Copies an attachment, because the connection disposes its own when a message waits.</param>
internal sealed class GatedTransport(IJsonRpcTransport inner, Task gate, TaskCompletionSource? entered = null, Func<IDisposable, IDisposable>? copyAttachment = null) : IJsonRpcTransport
{
    public int MaxAttachments => inner.MaxAttachments;

    public ValueTask SendAsync(JsonRpcMessage message, CancellationToken cancellationToken)
    {
        var copies = message.Attachments.Select(item => copyAttachment!(item)).ToArray();
        entered?.TrySetResult();
        return SendAsync();

        async ValueTask SendAsync()
        {
            try
            {
                await gate.ConfigureAwait(false);
                await inner.SendAsync(message with { Attachments = copies }, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                foreach (var copy in copies) copy.Dispose();
            }
        }
    }

    public ValueTask<JsonRpcMessage?> ReceiveAsync(int maxBytes, CancellationToken cancellationToken) => inner.ReceiveAsync(maxBytes, cancellationToken);

    public ValueTask DisposeAsync() => inner.DisposeAsync();
}
