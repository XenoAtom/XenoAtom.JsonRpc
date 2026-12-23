// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Buffers;
using System.Text.Json.Serialization;
using BenchmarkDotNet.Attributes;

namespace XenoAtom.JsonRpc.Benchmarks;

/// <summary>A call with 4 KiB out of a rented array: as an array, which needs a copy, and as a <see cref="ReadOnlyMemory{T}"/>.</summary>
[MemoryDiagnoser]
public class SliceBenchmarks
{
    private const int Length = 4096;

    private readonly byte[] _bytes = ArrayPool<byte>.Shared.Rent(Length);
    private readonly int[] _numbers = ArrayPool<int>.Shared.Rent(Length / sizeof(int));
    private IDisk _disk = null!;

    [GlobalSetup]
    public void Setup()
    {
        new Random(1).NextBytes(_bytes);
        for (var i = 0; i < _numbers.Length; i++) _numbers[i] = i;
        var (one, two) = JsonRpcMemoryTransport.CreatePair();
        var service = new JsonRpcConnection(one);
        service.Serve<IDisk>(new Disk());
        service.Start();
        var client = new JsonRpcConnection(two);
        client.Start();
        _disk = client.GetClient<IDisk>();
    }

    [Benchmark(Baseline = true)]
    public Task<int> BytesAsArray() => _disk.WriteArrayAsync(_bytes.AsSpan(0, Length).ToArray(), default);

    [Benchmark]
    public Task<int> BytesAsMemory() => _disk.WriteMemoryAsync(_bytes.AsMemory(0, Length), default);

    [Benchmark]
    public Task<int> NumbersAsArray() => _disk.WriteNumberArrayAsync(_numbers.AsSpan(0, Length / sizeof(int)).ToArray(), default);

    [Benchmark]
    public Task<int> NumbersAsMemory() => _disk.WriteNumberMemoryAsync(_numbers.AsMemory(0, Length / sizeof(int)), default);

    private sealed class Disk : IDisk
    {
        private static readonly Task<int> s_done = Task.FromResult(0);

        public Task<int> WriteArrayAsync(byte[] data, CancellationToken cancellationToken) => s_done;

        public Task<int> WriteMemoryAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken) => s_done;

        public Task<int> WriteNumberArrayAsync(int[] data, CancellationToken cancellationToken) => s_done;

        public Task<int> WriteNumberMemoryAsync(ReadOnlyMemory<int> data, CancellationToken cancellationToken) => s_done;
    }
}

[JsonRpcContract("benchmark.disk", 1, Json = typeof(DiskJson))]
internal interface IDisk
{
    Task<int> WriteArrayAsync(byte[] data, CancellationToken cancellationToken);

    Task<int> WriteMemoryAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken);

    Task<int> WriteNumberArrayAsync(int[] data, CancellationToken cancellationToken);

    Task<int> WriteNumberMemoryAsync(ReadOnlyMemory<int> data, CancellationToken cancellationToken);
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(int[])), JsonSerializable(typeof(ReadOnlyMemory<int>))]
internal sealed partial class DiskJson : JsonSerializerContext;
