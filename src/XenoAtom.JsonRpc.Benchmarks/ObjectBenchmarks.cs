// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using BenchmarkDotNet.Attributes;

namespace XenoAtom.JsonRpc.Benchmarks;

/// <summary>A one-way call and a normal one on a contract, and on an object with a connection of its own. Both should cost the same.</summary>
[MemoryDiagnoser]
public class ObjectBenchmarks
{
    private IDisplay _display = null!;
    private ISurface _surface = null!;

    [GlobalSetup]
    public async Task Setup()
    {
        var (one, two) = JsonRpcMemoryTransport.CreatePair(1, static attachment => attachment);
        var service = new JsonRpcConnection(one, new JsonRpcOptions { CreateObjectPair = static () => JsonRpcMemoryTransport.CreateObjectPair(1, static attachment => attachment) });
        service.Serve<IDisplay>(new Display());
        service.Start();
        var client = new JsonRpcConnection(two, new JsonRpcOptions { OpenObject = JsonRpcMemoryTransport.OpenObject });
        client.Start();
        _display = client.GetClient<IDisplay>();
        _surface = await _display.CreateSurfaceAsync(default);
    }

    [Benchmark(Baseline = true)]
    public Task OneWayOnContract() => _display.PresentAsync(3, default);

    [Benchmark]
    public Task OneWayOnObject() => _surface.PresentAsync(3, default);

    [Benchmark]
    public Task<int> CallOnContract() => _display.GetCountAsync(3, default);

    [Benchmark]
    public Task<int> CallOnObject() => _surface.GetCountAsync(3, default);

    /// <summary>Creates an object with its connection, and ends both.</summary>
    [Benchmark]
    public async Task CreateAndDispose() => await (await _display.CreateSurfaceAsync(default)).DisposeAsync();

    private sealed class Display : IDisplay, ISurface
    {
        public Task<ISurface> CreateSurfaceAsync(CancellationToken cancellationToken) => Task.FromResult<ISurface>(new Display());

        public Task PresentAsync(int image, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<int> GetCountAsync(int image, CancellationToken cancellationToken) => Task.FromResult(image);

        public ValueTask DisposeAsync() => default;
    }
}

[JsonRpcContract("benchmark.display", 1, MaxAttachments = 1)]
internal interface IDisplay
{
    Task<ISurface> CreateSurfaceAsync(CancellationToken cancellationToken);

    [OneWay]
    Task PresentAsync(int image, CancellationToken cancellationToken);

    Task<int> GetCountAsync(int image, CancellationToken cancellationToken);
}

[JsonRpcObject]
internal interface ISurface : IAsyncDisposable
{
    [OneWay]
    Task PresentAsync(int image, CancellationToken cancellationToken);

    Task<int> GetCountAsync(int image, CancellationToken cancellationToken);
}
