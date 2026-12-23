// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>The bytes that <see cref="JsonRpcStreamTransport"/> reads and writes.</summary>
[TestClass]
public sealed class StreamTransportTests
{
    [TestMethod]
    [DataRow(JsonRpcFraming.ContentLength, "Content-Length: 7\r\n\r\n\"\u00e9\u20ac\"Content-Length: 2\r\n\r\n[]")]
    [DataRow(JsonRpcFraming.Lines, "\"\u00e9\u20ac\"\n[]\n")]
    public async Task WritesTheFraming(JsonRpcFraming framing, string expected)
    {
        var output = new RecordingStream();
        var transport = new JsonRpcStreamTransport(Stream.Null, output, framing);
        await transport.SendAsync(new JsonRpcMessage("\"\u00e9\u20ac\""u8.ToArray()), default);
        await transport.SendAsync(new JsonRpcMessage("[]"u8.ToArray()), default);
        Assert.AreEqual(expected, Encoding.UTF8.GetString(output.ToArray()));
        // One message is one write, and does not wait in a buffer.
        Assert.AreEqual(2, output.WriteCount);
        Assert.AreEqual(2, output.FlushCount);
    }

    [TestMethod]
    public async Task FormattedJsonBecomesOneLine()
    {
        var output = new RecordingStream();
        var transport = new JsonRpcStreamTransport(Stream.Null, output, JsonRpcFraming.Lines);
        await transport.SendAsync(new JsonRpcMessage("{\r\n  \"a\": \"x\\ny\"\n}"u8.ToArray()), default);
        Assert.AreEqual("{    \"a\": \"x\\ny\" }\n", Encoding.UTF8.GetString(output.ToArray()));
    }

    [TestMethod]
    [DataRow(JsonRpcFraming.ContentLength, "Content-Length: 5\r\n\r\n\"abc\"Content-Length: 2\r\n\r\n[]content-length:4 \r\nContent-Type: application/vscode-jsonrpc; charset=utf-8\r\n\r\n\"\n\"x")]
    [DataRow(JsonRpcFraming.ContentLength, "Content-Length: 5\n\n\"abc\"X-Other: a:b\nContent-Length:\t2\n\n[]Content-Length: 0004\r\n\n\"\n\"x")]
    [DataRow(JsonRpcFraming.Lines, "\"abc\"\n[]\n\"\"\"x\n")]
    [DataRow(JsonRpcFraming.Lines, "\r\n\n\"abc\"\r\n\r\n\n[]\r\n\"\"\"x\r\n\r\n")]
    public async Task ReadsMessagesThatArriveInPieces(JsonRpcFraming framing, string text)
    {
        string[] expected = ["\"abc\"", "[]", framing == JsonRpcFraming.Lines ? "\"\"\"x" : "\"\n\"x"];
        var bytes = Encoding.UTF8.GetBytes(text);
        for (var first = 1; first <= bytes.Length; first++)
        {
            foreach (var next in (int[])[1, 7, bytes.Length])
            {
                var transport = new JsonRpcStreamTransport(new PiecesStream(bytes, first, next), Stream.Null, framing);
                foreach (var message in expected) Assert.AreEqual(message, await ReceiveAsync(transport));
                Assert.IsNull(await transport.ReceiveAsync(1000, default));
            }
        }
    }

    [TestMethod]
    [DataRow(JsonRpcFraming.ContentLength, "Content-Length: 5\r\n\r\n\"abc\"")]
    [DataRow(JsonRpcFraming.Lines, "\"abc\"\n")]
    public async Task EndInTheMiddleOfAMessageIsAnError(JsonRpcFraming framing, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        for (var length = 1; length < bytes.Length; length++)
        {
            var transport = new JsonRpcStreamTransport(new MemoryStream(bytes, 0, length), Stream.Null, framing);
            await Assert.ThrowsExactlyAsync<EndOfStreamException>(() => transport.ReceiveAsync(1000, default).AsTask(), $"Length {length}");
        }
    }

    [TestMethod]
    [DataRow("\r\n[]", "A message has no Content-Length.")]
    [DataRow("Content-Type: x\r\n\r\n[]", "A message has no Content-Length.")]
    [DataRow("{\"jsonrpc\":\"2.0\",\"method\":\"a\"}\n", "Both sides must use the same framing")]
    [DataRow("Service has started\nContent-Length: 2\r\n\r\n[]", "Both sides must use the same framing")]
    [DataRow(": 2\r\n\r\n[]", "Both sides must use the same framing")]
    [DataRow("Content-Length: -2\r\n\r\n[]", "is wrong")]
    [DataRow("Content-Length: 2.0\r\n\r\n[]", "is wrong")]
    [DataRow("Content-Length: 2 3\r\n\r\n[]", "is wrong")]
    [DataRow("Content-Length:\r\n\r\n[]", "is wrong")]
    [DataRow("Content-Length: 99999999999999999999999\r\n\r\n[]", "is wrong")]
    [DataRow("Content-Length: 2\r\nContent-Length: 2\r\n\r\n[]", "is wrong")]
    public async Task WrongHeaderIsAnError(string text, string expected)
    {
        var transport = new JsonRpcStreamTransport(new MemoryStream(Encoding.UTF8.GetBytes(text)), Stream.Null, JsonRpcFraming.ContentLength);
        var exception = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => transport.ReceiveAsync(1000, default).AsTask());
        Assert.Contains(expected, exception.Message);
    }

    [TestMethod]
    [DataRow("x")]
    [DataRow("X-Other: x\r\n")]
    public async Task EndlessHeaderIsAnError(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(text, 10_000)));
        var input = new MemoryStream(bytes);
        var transport = new JsonRpcStreamTransport(input, Stream.Null, JsonRpcFraming.ContentLength);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => transport.ReceiveAsync(1000, default).AsTask());
        Assert.IsLessThan(5000L, input.Position);
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(1024)]
    [DataRow(4096)]
    public async Task CompleteHeaderHasTheSameLimitAsAPartialHeader(int pieceSize)
    {
        const string prefix = "Content-Length: 2\r\nX-Note: ";
        const string suffix = "\r\n\r\n";
        foreach (var headerLength in new[] { 1024, 1025 })
        {
            var header = prefix + new string('a', headerLength - prefix.Length - suffix.Length) + suffix;
            await using var transport = new JsonRpcStreamTransport(new PiecesStream(Encoding.UTF8.GetBytes(header + "[]"), pieceSize, pieceSize), Stream.Null, JsonRpcFraming.ContentLength);
            if (headerLength == 1024) Assert.AreEqual("[]", await ReceiveAsync(transport));
            else await Assert.ThrowsExactlyAsync<InvalidDataException>(() => transport.ReceiveAsync(1000, default).AsTask());
        }
    }

    [TestMethod]
    [DataRow(JsonRpcFraming.ContentLength, "Content-Length: 1001\r\n\r\n")]
    [DataRow(JsonRpcFraming.ContentLength, "Content-Length: 18446744073709551615\r\n\r\n")]
    [DataRow(JsonRpcFraming.Lines, "")]
    public async Task TooLargeMessageIsNotRead(JsonRpcFraming framing, string header)
    {
        var bytes = Encoding.UTF8.GetBytes(header + new string('x', 1_000_000));
        var input = new MemoryStream(bytes);
        var transport = new JsonRpcStreamTransport(input, Stream.Null, framing);
        await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, transport.ReceiveAsync(1000, default).AsTask());
        Assert.IsLessThan(5000L, input.Position);
    }

    [TestMethod]
    public async Task LineAtTheLimitIsRead()
    {
        var line = new string('x', 1000);
        var transport = new JsonRpcStreamTransport(new PiecesStream(Encoding.UTF8.GetBytes(line + "\r\n" + line + "\n" + line + "x\n"), 1001, 1), Stream.Null, JsonRpcFraming.Lines);
        Assert.AreEqual(line, await ReceiveAsync(transport));
        Assert.AreEqual(line, await ReceiveAsync(transport));
        await Expect.ErrorAsync(JsonRpcErrorCodes.Exhausted, transport.ReceiveAsync(1000, default).AsTask());
    }

    [TestMethod]
    public async Task DisposesEachStreamOnce()
    {
        var input = new RecordingStream();
        var output = new RecordingStream();
        await new JsonRpcStreamTransport(input, output, JsonRpcFraming.Lines).DisposeAsync();
        Assert.AreEqual(1, input.DisposeCount);
        Assert.AreEqual(1, output.DisposeCount);

        var both = new RecordingStream();
        await new JsonRpcStreamTransport(both, both, JsonRpcFraming.Lines).DisposeAsync();
        Assert.AreEqual(1, both.DisposeCount);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task StreamIsNotDisposedWhileItsUseStarts(bool isRead, bool isSameStream)
    {
        using var stream = new SlowStartStream();
        var transport = new JsonRpcStreamTransport(isRead || isSameStream ? stream : Stream.Null, !isRead || isSameStream ? stream : Stream.Null, JsonRpcFraming.Lines) { StartLimit = Timeout.InfiniteTimeSpan };
        var use = Task.Run(() => isRead ? transport.ReceiveAsync(1000, default).AsTask() : transport.SendAsync(new JsonRpcMessage("{}"u8.ToArray()), default).AsTask());
        await stream.IsStarting.Task.WaitAsync(Expect.Limit);
        var disposal = Task.Run(() => transport.DisposeAsync().AsTask());
        await Task.Delay(50);
        Assert.IsFalse(stream.IsDisposed);

        stream.MayStart.Set();
        await use.WaitAsync(Expect.Limit);
        await disposal.WaitAsync(Expect.Limit);
        Assert.IsTrue(stream.IsDisposed);
        Assert.IsFalse(stream.WasDisposedDuringAStart);
    }

    [TestMethod]
    public async Task StreamThatBlocksIsDisposed()
    {
        using var stream = new SlowStartStream();
        var transport = new JsonRpcStreamTransport(stream, Stream.Null, JsonRpcFraming.Lines) { StartLimit = TimeSpan.FromMilliseconds(10) };
        var receive = Task.Run(() => transport.ReceiveAsync(1000, default).AsTask());
        await stream.IsStarting.Task.WaitAsync(Expect.Limit);
        await Task.Run(() => transport.DisposeAsync().AsTask()).WaitAsync(Expect.Limit);
        Assert.IsTrue(stream.IsDisposed);
        // The disposal ends the read, as it does with a socket.
        await receive.WaitAsync(Expect.Limit);
    }

    [TestMethod]
    public void ArgumentsAreChecked()
    {
        var closed = new MemoryStream();
        closed.Dispose();
        var readOnly = new MemoryStream([], writable: false);
        Assert.AreEqual("input", Assert.ThrowsExactly<ArgumentNullException>(() => new JsonRpcStreamTransport(null!, Stream.Null, JsonRpcFraming.Lines)).ParamName);
        Assert.AreEqual("output", Assert.ThrowsExactly<ArgumentNullException>(() => new JsonRpcStreamTransport(Stream.Null, null!, JsonRpcFraming.Lines)).ParamName);
        Assert.AreEqual("input", Assert.ThrowsExactly<ArgumentException>(() => new JsonRpcStreamTransport(closed, Stream.Null, JsonRpcFraming.Lines)).ParamName);
        Assert.AreEqual("output", Assert.ThrowsExactly<ArgumentException>(() => new JsonRpcStreamTransport(Stream.Null, readOnly, JsonRpcFraming.Lines)).ParamName);
        Assert.AreEqual("framing", Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new JsonRpcStreamTransport(Stream.Null, Stream.Null, (JsonRpcFraming)2)).ParamName);
    }

    private static async Task<string> ReceiveAsync(JsonRpcStreamTransport transport) => Encoding.UTF8.GetString((await transport.ReceiveAsync(1000, default))!.Value.Json.Span);

    /// <summary>A stream that gives its bytes in pieces.</summary>
    private sealed class PiecesStream(byte[] bytes, int first, int next) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var length = Position == 0 ? first : next;
            return base.ReadAsync(buffer[..Math.Min(buffer.Length, length)], cancellationToken);
        }
    }

    /// <summary>A stream whose reads and writes block before they return their task, until they may start or the stream is disposed.</summary>
    private sealed class SlowStartStream : MemoryStream
    {
        private volatile bool _isStarting;

        public TaskCompletionSource IsStarting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ManualResetEventSlim MayStart { get; } = new();

        public bool IsDisposed { get; private set; }

        public bool WasDisposedDuringAStart { get; private set; }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Start();
            return new ValueTask<int>(0);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Start();
            return ValueTask.CompletedTask;
        }

        public override ValueTask DisposeAsync()
        {
            WasDisposedDuringAStart |= _isStarting;
            IsDisposed = true;
            MayStart.Set();
            return ValueTask.CompletedTask;
        }

        private void Start()
        {
            _isStarting = true;
            IsStarting.TrySetResult();
            MayStart.Wait();
            _isStarting = false;
        }
    }

    private sealed class RecordingStream : MemoryStream
    {
        public int WriteCount { get; private set; }

        public int FlushCount { get; private set; }

        public int DisposeCount { get; private set; }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            WriteCount++;
            return base.WriteAsync(buffer, cancellationToken);
        }

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            FlushCount++;
            return base.FlushAsync(cancellationToken);
        }

        public override ValueTask DisposeAsync()
        {
            DisposeCount++;
            return base.DisposeAsync();
        }
    }
}
