// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>A transport between processes, with the kind of stream that is under it in the tests.</summary>
public enum TransportKind
{
    /// <summary>A WebSocket over a socket.</summary>
    WebSocket,

    /// <summary>Two anonymous pipes, as those of a child process, with <see cref="JsonRpcFraming.ContentLength"/>.</summary>
    ContentLength,

    /// <summary>One named pipe for both directions, with <see cref="JsonRpcFraming.Lines"/>.</summary>
    Lines,
}

/// <summary>Connects two transports, or the streams under them.</summary>
internal static class TransportPair
{
    public static async Task<(IJsonRpcTransport Service, IJsonRpcTransport Client)> CreateAsync(TransportKind kind)
    {
        switch (kind)
        {
            case TransportKind.WebSocket:
            {
                var (service, client) = await CreateWebSocketsAsync();
                return (new JsonRpcWebSocketTransport(service), new JsonRpcWebSocketTransport(client));
            }
            case TransportKind.ContentLength:
            {
                var (serviceInput, clientOutput) = CreatePipe();
                var (clientInput, serviceOutput) = CreatePipe();
                return (new JsonRpcStreamTransport(serviceInput, serviceOutput, JsonRpcFraming.ContentLength), new JsonRpcStreamTransport(clientInput, clientOutput, JsonRpcFraming.ContentLength));
            }
            default:
            {
                var (service, client) = await CreateNamedPipeAsync();
                return (new JsonRpcStreamTransport(service, service, JsonRpcFraming.Lines), new JsonRpcStreamTransport(client, client, JsonRpcFraming.Lines));
            }
        }
    }

    public static async Task<(WebSocket Service, WebSocket Client)> CreateWebSocketsAsync()
    {
        var (service, client) = await CreateSocketsAsync();
        return (WebSocket.CreateFromStream(service, new WebSocketCreationOptions { IsServer = true }), WebSocket.CreateFromStream(client, new WebSocketCreationOptions()));
    }

    public static async Task<(NetworkStream Service, NetworkStream Client)> CreateSocketsAsync()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var client = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        var connecting = client.ConnectAsync(listener.LocalEndpoint);
        var service = await listener.AcceptSocketAsync();
        service.NoDelay = true;
        await connecting;
        return (new NetworkStream(service, ownsSocket: true), new NetworkStream(client, ownsSocket: true));
    }

    public static async Task<(Stream Service, Stream Client)> CreateNamedPipeAsync()
    {
        var name = $"JsonRpc.{Guid.NewGuid():N}"; // Short, because macOS allows 104 characters for the path of its socket, with the one of the temporary folder
        var service = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Task.WhenAll(service.WaitForConnectionAsync(), client.ConnectAsync());
        return (service, client);
    }

    private static (Stream Input, Stream Output) CreatePipe()
    {
        var output = new AnonymousPipeServerStream(PipeDirection.Out);
        return (new AnonymousPipeClientStream(PipeDirection.In, output.ClientSafePipeHandle), output);
    }
}
