// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Collections.Concurrent;
using System.Text;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>
/// The other side of a connection, played by the test: it sends and receives texts. With the memory transport everything happens before <see cref="SendAsync"/> returns.
/// </summary>
internal sealed class Peer
{
    private readonly IJsonRpcTransport _transport;

    // A transport sends one message at a time, and OnMessage can send while the previous one is still on its way.
    private readonly SemaphoreSlim _sending = new(1, 1);

    private Peer(IJsonRpcTransport transport) => _transport = transport;

    /// <summary>The messages that came, in their order.</summary>
    public ConcurrentQueue<string> Received { get; } = new();

    /// <summary>What to do with each message, for example answer.</summary>
    public Action<string>? OnMessage { get; set; }

    /// <summary>Ends when the connection has closed its transport.</summary>
    public TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Connects to a new connection.</summary>
    /// <param name="options">Its settings.</param>
    /// <param name="service">What it serves: nothing, one of the services of the tests, or an array of them.</param>
    /// <param name="isReading">Whether the peer reads at once.</param>
    /// <param name="isStarted">Whether the connection is started.</param>
    public static (JsonRpcConnection Connection, Peer Peer) Connect(JsonRpcOptions? options = null, object? service = null, bool isReading = true, bool isStarted = true)
    {
        var (one, two) = JsonRpcMemoryTransport.CreatePair();
        var connection = new JsonRpcConnection(one, options);
        foreach (var item in service as object[] ?? [service!]) Serve(connection, item);
        var peer = new Peer(two);
        if (isReading) peer.Read();
        if (isStarted) connection.Start();
        return (connection, peer);
    }

    private static void Serve(JsonRpcConnection connection, object? service)
    {
        if (service is HandWritten.IHandWritten contract) connection.Serve(contract);
        if (service is ILarge large) connection.Serve(large);
        if (service is IStreams streams) connection.Serve(streams);
        if (service is IShapes shapes) connection.Serve(shapes);
    }

    public void Read() => _ = ReadAsync();

    public Task SendAsync(string json) => SendAsync(Encoding.UTF8.GetBytes(json));

    public async Task SendAsync(byte[] json)
    {
        await _sending.WaitAsync();
        try
        {
            await _transport.SendAsync(new JsonRpcMessage(json), default);
        }
        finally
        {
            _sending.Release();
        }
    }

    public Task CloseAsync() => _transport.DisposeAsync().AsTask();

    /// <summary>Takes the next message.</summary>
    public string Take() => Received.TryDequeue(out var message) ? message : throw new AssertFailedException("There is no message.");

    private async Task ReadAsync()
    {
        while (await _transport.ReceiveAsync(int.MaxValue, default).ConfigureAwait(false) is { } message)
        {
            var text = Encoding.UTF8.GetString(message.Json.Span);
            Received.Enqueue(text);
            OnMessage?.Invoke(text);
        }
        Closed.TrySetResult();
    }
}
