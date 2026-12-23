// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using BenchmarkDotNet.Attributes;
using XenoAtom.JsonRpc.Generated;
using XenoAtom.JsonRpc.Tests;

namespace XenoAtom.JsonRpc.Benchmarks;

/// <summary>The call of <see cref="CallBenchmarks"/> over the transports between processes. Both sides are in this process.</summary>
[MemoryDiagnoser]
public class TransportBenchmarks
{
    private static readonly DateTimeOffset s_time = new(2026, 12, 22, 18, 0, 0, TimeSpan.Zero);
    private JsonRpcConnection _service = null!;
    private JsonRpcConnection _clientConnection = null!;
    private IFiveValues _client = null!;

    [Params(TransportKind.WebSocket, TransportKind.ContentLength, TransportKind.Lines)]
    public TransportKind Kind { get; set; }

    [GlobalSetup]
    public async Task Setup()
    {
        JsonRpcContract<IFiveValues>.Register(new FiveValuesContract());
        var (service, client) = await TransportPair.CreateAsync(Kind);
        _service = new JsonRpcConnection(service);
        _service.Serve<IFiveValues>(new FiveValuesService());
        _service.Start();
        _clientConnection = new JsonRpcConnection(client);
        _clientConnection.Start();
        _client = _clientConnection.GetClient<IFiveValues>();
    }

    [GlobalCleanup]
    public async Task Cleanup()
    {
        await _clientConnection.DisposeAsync();
        await _service.DisposeAsync();
    }

    [Benchmark]
    public Task<int> Call() => _client.SetAsync(7, "living room", true, 21.5, s_time, default);
}
