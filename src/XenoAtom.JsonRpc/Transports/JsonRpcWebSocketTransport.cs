// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Net.WebSockets;

namespace XenoAtom.JsonRpc;

/// <summary>
/// Sends each message as one text message of a <see cref="WebSocket"/>. It also reads binary messages, if they contain JSON.
/// </summary>
/// <remarks>
/// The settings of the WebSocket decide when a side that has disappeared without a word is found, for example <see cref="ClientWebSocketOptions.KeepAliveInterval"/> and <see cref="ClientWebSocketOptions.KeepAliveTimeout"/>.
/// </remarks>
public sealed class JsonRpcWebSocketTransport : IJsonRpcTransport
{
    private static readonly TimeSpan s_closeTimeout = TimeSpan.FromSeconds(1);

    private readonly WebSocket _webSocket;
    private readonly ReceiveBuffer _received = new();
    private bool _isDisposed;

    /// <summary>
    /// Creates a transport.
    /// </summary>
    /// <param name="webSocket">The WebSocket of a client that is connected, or of a server. The transport owns it.</param>
    /// <exception cref="ArgumentException">The WebSocket is not connected yet.</exception>
    public JsonRpcWebSocketTransport(WebSocket webSocket)
    {
        ArgumentNullException.ThrowIfNull(webSocket);
        // It can have been closed since it was connected. The first message then tells that.
        if (webSocket.State is WebSocketState.None or WebSocketState.Connecting) throw new ArgumentException("Connect the WebSocket before you create the transport.", nameof(webSocket));
        _webSocket = webSocket;
    }

    /// <inheritdoc />
    /// <remarks>Only <see cref="DisposeAsync"/> ends a send that waits, and not the token: a WebSocket cannot be closed in order after a cancelled operation.</remarks>
    public ValueTask SendAsync(JsonRpcMessage message, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return ValueTask.FromCanceled(cancellationToken);
        // After its close message, the other side reads nothing anymore.
        if (_webSocket.State != WebSocketState.Open) return ValueTask.FromException(new JsonRpcException(JsonRpcErrorCodes.Unavailable, "The WebSocket is closed."));
        return _webSocket.SendAsync(message.Json, WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);
    }

    /// <inheritdoc />
    /// <remarks>Only <see cref="DisposeAsync"/> ends a receive that waits, and not the token.</remarks>
    public async ValueTask<JsonRpcMessage?> ReceiveAsync(int maxBytes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _received.Read(_received.Length);
        while (true)
        {
            var result = await _webSocket.ReceiveAsync(_received.GetSpace(_received.Length + 1), CancellationToken.None).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                if (_webSocket.CloseStatus is null or WebSocketCloseStatus.NormalClosure or WebSocketCloseStatus.EndpointUnavailable or WebSocketCloseStatus.Empty) return null;
                throw new WebSocketException($"The other side has closed the WebSocket with the status {(int)_webSocket.CloseStatus} '{_webSocket.CloseStatusDescription}'.");
            }

            _received.Add(result.Count);
            if (_received.Length > maxBytes) throw JsonRpcException.CreateTooLarge();
            if (result.EndOfMessage) return new JsonRpcMessage(_received.Unread);
        }
    }

    /// <inheritdoc />
    /// <remarks>It waits up to one second until the other side has closed too. Otherwise the last messages could get lost on their way.</remarks>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _isDisposed, true)) return;
        if (_webSocket.State is WebSocketState.Open or WebSocketState.CloseReceived or WebSocketState.CloseSent)
        {
            using var timeout = new CancellationTokenSource(s_closeTimeout);
            try
            {
                // Reads what is still on its way, also when a receive waits.
                await _webSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The other side has disappeared or does not answer.
            }
        }
        _webSocket.Dispose();
    }
}
