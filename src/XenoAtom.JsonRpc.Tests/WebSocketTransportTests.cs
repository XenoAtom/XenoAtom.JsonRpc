// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using XenoAtom.JsonRpc.Tests.HandWritten;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>What a <see cref="JsonRpcWebSocketTransport"/> makes of the messages and of the end of its WebSocket. The other side is played by the test.</summary>
[TestClass]
public sealed class WebSocketTransportTests
{
    [TestMethod]
    public async Task SendsOneTextMessage()
    {
        var (transport, socket) = await ConnectAsync();
        await transport.SendAsync(new JsonRpcMessage("[1]"u8.ToArray()), default);
        await transport.SendAsync(new JsonRpcMessage("[2]"u8.ToArray()), default);
        var buffer = new byte[100];
        foreach (var expected in (string[])["[1]", "[2]"])
        {
            var result = await socket.ReceiveAsync(buffer.AsMemory(), default);
            Assert.AreEqual(expected, Encoding.UTF8.GetString(buffer, 0, result.Count));
            Assert.AreEqual(WebSocketMessageType.Text, result.MessageType);
            Assert.IsTrue(result.EndOfMessage);
        }
    }

    [TestMethod]
    [DataRow(WebSocketMessageType.Text)]
    [DataRow(WebSocketMessageType.Binary)]
    public async Task ReadsAMessageInParts(WebSocketMessageType type)
    {
        var (transport, socket) = await ConnectAsync();
        await socket.SendAsync("[1"u8.ToArray(), type, endOfMessage: false, default);
        await socket.SendAsync(Array.Empty<byte>(), type, endOfMessage: false, default);
        await socket.SendAsync(",2]"u8.ToArray(), type, endOfMessage: false, default);
        await socket.SendAsync(Array.Empty<byte>(), type, endOfMessage: true, default);
        await socket.SendAsync("[3]"u8.ToArray(), type, endOfMessage: true, default);

        // The end of the first one comes when its length is already at the limit.
        Assert.AreEqual("[1,2]", Encoding.UTF8.GetString((await transport.ReceiveAsync(5, default))!.Value.Json.Span));
        Assert.AreEqual("[3]", Encoding.UTF8.GetString((await transport.ReceiveAsync(5, default))!.Value.Json.Span));
    }

    [TestMethod]
    [DataRow(WebSocketCloseStatus.NormalClosure)]
    [DataRow(WebSocketCloseStatus.EndpointUnavailable)]
    public async Task CloseOfTheOtherSideIsTheEnd(WebSocketCloseStatus status)
    {
        var (transport, socket) = await ConnectAsync();
        await socket.CloseOutputAsync(status, null, default);
        Assert.IsNull(await transport.ReceiveAsync(100, default));

        // It reads nothing anymore, so a call goes to the next connection.
        var exception = await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, transport.SendAsync(new JsonRpcMessage("[]"u8.ToArray()), default).AsTask());
        Assert.IsFalse(exception.MayHaveRun);

        var closing = transport.DisposeAsync();
        Assert.AreEqual(WebSocketMessageType.Close, (await socket.ReceiveAsync(new byte[10].AsMemory(), default)).MessageType);
        Assert.AreEqual(WebSocketCloseStatus.NormalClosure, socket.CloseStatus);
        await closing.AsTask().WaitAsync(Expect.Limit);
    }

    [TestMethod]
    public async Task CloseWithoutAStatusIsTheEnd()
    {
        // As close() of a browser. .NET cannot send it.
        var (service, client) = await TransportPair.CreateSocketsAsync();
        var transport = new JsonRpcWebSocketTransport(WebSocket.CreateFromStream(client, new WebSocketCreationOptions()));
        await service.WriteAsync(new byte[] { 0x88, 0 });
        Assert.IsNull(await transport.ReceiveAsync(100, default));
        await service.DisposeAsync();
        await transport.DisposeAsync().AsTask().WaitAsync(Expect.Limit);
    }

    [TestMethod]
    public async Task CloseWithAnErrorTellsItsStatus()
    {
        var (transport, socket) = await ConnectAsync();
        var connection = new JsonRpcConnection(transport);
        connection.Start();
        var call = connection.GetClient<IHandWritten>().GetStateAsync(default);
        await socket.CloseOutputAsync(WebSocketCloseStatus.MessageTooBig, "Over 10 bytes", default);

        await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, call);
        var exception = await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, connection.Completion);
        Assert.AreEqual("The other side has closed the WebSocket with the status 1009 'Over 10 bytes'.", Assert.IsExactInstanceOfType<WebSocketException>(exception.InnerException).Message);
    }

    [TestMethod]
    public async Task OtherSideThatDisappearsEndsTheConnection()
    {
        var (transport, socket) = await ConnectAsync();
        var connection = new JsonRpcConnection(transport);
        connection.Start();
        var call = connection.GetClient<IHandWritten>().GetStateAsync(default);
        await socket.ReceiveAsync(new byte[1000].AsMemory(), default);
        socket.Abort();

        Assert.IsTrue((await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, call)).MayHaveRun);
        await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, connection.Completion);
    }

    [TestMethod]
    public async Task ReadsOnAfterAFailedSend()
    {
        // As a socket whose other side has closed: writing fails, but what came before is still there.
        var (service, client) = await TransportPair.CreateSocketsAsync();
        var transport = new JsonRpcWebSocketTransport(WebSocket.CreateFromStream(new ReadOnlyPipe(client), new WebSocketCreationOptions()));
        await WebSocket.CreateFromStream(service, new WebSocketCreationOptions { IsServer = true }).SendAsync("[1]"u8.ToArray(), WebSocketMessageType.Text, endOfMessage: true, default);
        await Assert.ThrowsExactlyAsync<WebSocketException>(() => transport.SendAsync(new JsonRpcMessage("[]"u8.ToArray()), default).AsTask());
        Assert.AreEqual("[1]", Encoding.UTF8.GetString((await transport.ReceiveAsync(5, default))!.Value.Json.Span));
        await transport.DisposeAsync().AsTask().WaitAsync(Expect.Limit);
    }

    [TestMethod]
    public async Task OtherSideThatDoesNotAnswerIsNotWaitedForLong()
    {
        var (transport, socket) = await ConnectAsync();
        var receiving = transport.ReceiveAsync(100, default).AsTask();
        var watch = Stopwatch.StartNew();
        await transport.DisposeAsync().AsTask().WaitAsync(Expect.Limit);
        Assert.IsGreaterThan(TimeSpan.FromSeconds(0.9), watch.Elapsed);
        Assert.IsLessThan(TimeSpan.FromSeconds(10), watch.Elapsed);
        await Assert.ThrowsAsync<Exception>(() => receiving.WaitAsync(Expect.Limit));

        // It is told that the WebSocket is closed.
        await transport.DisposeAsync();
        await Expect.ErrorAsync(JsonRpcErrorCodes.Unavailable, transport.SendAsync(new JsonRpcMessage("[]"u8.ToArray()), default).AsTask());
        socket.Dispose();
    }

    [TestMethod]
    public void WebSocketMustBeConnected()
    {
        using var socket = new ClientWebSocket();
        Assert.AreEqual("webSocket", Assert.ThrowsExactly<ArgumentException>(() => new JsonRpcWebSocketTransport(socket)).ParamName);
        Assert.ThrowsExactly<ArgumentNullException>(() => new JsonRpcWebSocketTransport(null!));
    }

    private static async Task<(JsonRpcWebSocketTransport Transport, WebSocket OtherSide)> ConnectAsync()
    {
        var (service, client) = await TransportPair.CreateWebSocketsAsync();
        return (new JsonRpcWebSocketTransport(client), service);
    }

    private sealed class ReadOnlyPipe(Stream stream) : Stream
    {
        public override bool CanRead => true;

        public override bool CanWrite => true;

        public override bool CanSeek => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => stream.ReadAsync(buffer, cancellationToken);

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromException(new IOException("Broken pipe"));

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) stream.Dispose();
            base.Dispose(disposing);
        }
    }
}
