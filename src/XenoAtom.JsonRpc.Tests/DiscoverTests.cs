// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using XenoAtom.JsonRpc.Tests.HandWritten;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>The method <c>rpc.discover</c>. The tests of the generator check its answer for real descriptions.</summary>
[TestClass]
public sealed class DiscoverTests
{
    private const string HandWritten = """{"jsonrpc":"2.0","id":1,"result":{"openrpc":"1.4.0"}}""";
    private const string Large = """{"jsonrpc":"2.0","id":1,"result":{}}""";
    private const string Merged = """{"jsonrpc":"2.0","id":1,"result":{"openrpc":"1.4.0","info":{"title":"test.hand, test.large","version":"1.2, 1.0"},"methods":[],"components":{"schemas":{}},"x-contracts":{}}}""";

    [TestMethod]
    [DataRow("", HandWritten)]
    [DataRow(""","params":{}""", HandWritten)]
    [DataRow(""","params":[]""", HandWritten)]
    [DataRow(""","params":{"contract":null}""", HandWritten)]
    [DataRow(""","params":{"contract":"test.hand"}""", HandWritten)]
    [DataRow(""","params":["test.hand"]""", HandWritten)]
    [DataRow(""","params":["test.large"]""", """{"jsonrpc":"2.0","id":1,"error":{"code":-32602,"message":"The contract is not served. Served are: test.hand"}}""")]
    [DataRow(""","params":[""]""", """{"jsonrpc":"2.0","id":1,"error":{"code":-32602,"message":"The contract is not served. Served are: test.hand"}}""")]
    [DataRow(""","params":[1]""", """{"jsonrpc":"2.0","id":1,"error":{"code":-32602,"message":"The parameter 'contract' has a wrong value"}}""")]
    [DataRow(""","params":{"name":"test.hand"}""", """{"jsonrpc":"2.0","id":1,"error":{"code":-32602,"message":"The parameter 'name' is unknown"}}""")]
    public async Task OneContract(string parameters, string answer) => Assert.AreEqual(answer, await DiscoverAsync(parameters, connection => connection.Serve<IHandWritten>(new HandWrittenService())));

    [TestMethod]
    [DataRow("", Merged)]
    [DataRow(""","params":["test.hand"]""", HandWritten)]
    [DataRow(""","params":["test.large"]""", Large)]
    public async Task SeveralContracts(string parameters, string answer) => Assert.AreEqual(answer, await DiscoverAsync(parameters, static connection =>
    {
        connection.Serve<IHandWritten>(new HandWrittenService());
        connection.Serve<ILarge>(new LargeService());
    }));

    [TestMethod]
    public async Task NoContract() => Assert.AreEqual("""{"jsonrpc":"2.0","id":1,"error":{"code":-32601,"message":"Method not found"}}""", await DiscoverAsync("", static _ => { }));

    [TestMethod]
    public async Task NeedsNoPermission() =>
        Assert.AreEqual(HandWritten, await DiscoverAsync("", static connection => connection.Serve<IHandWritten>(new HandWrittenService()), new JsonRpcOptions { Authorize = static _ => false }));

    private static async Task<string> DiscoverAsync(string parameters, Action<JsonRpcConnection> serve, JsonRpcOptions? options = null)
    {
        var (connection, peer) = Peer.Connect(options, isStarted: false);
        await using var _ = connection;
        serve(connection);
        connection.Start();
        await peer.SendAsync($$"""{"jsonrpc":"2.0","id":1,"method":"rpc.discover"{{parameters}}}""");
        return peer.Take();
    }
}
