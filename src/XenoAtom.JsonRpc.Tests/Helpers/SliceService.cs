// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Collections.Concurrent;
using System.Text.Json.Serialization;
using XenoAtom.JsonRpc.Tests;

[assembly: XenoAtom.JsonRpc.JsonRpcAttachment(typeof(Handle), typeof(HandleConverter))]

namespace XenoAtom.JsonRpc.Tests;

/// <summary>A contract with arrays. <see cref="IMemories"/> is the same one with <see cref="ReadOnlyMemory{T}"/>.</summary>
[JsonRpcContract("test.arrays", 1, Json = typeof(SliceJson))]
internal interface IArrays
{
    Task<byte[]> EchoBytesAsync(byte[] value, CancellationToken cancellationToken);

    Task<byte[]?> EchoOptionalBytesAsync(byte[]? value, CancellationToken cancellationToken);

    Task<int[]> EchoNumbersAsync(int[] value, CancellationToken cancellationToken);

    Task<int[]?> EchoOptionalNumbersAsync(int[]? value, CancellationToken cancellationToken);

    Task<ArrayBox> EchoBoxAsync(ArrayBox value, CancellationToken cancellationToken);

    IAsyncEnumerable<byte[]> StreamBytesAsync(byte[] value, CancellationToken cancellationToken);

    IAsyncEnumerable<string?[]> StreamTextsAsync(string?[] value, CancellationToken cancellationToken);
}

[JsonRpcContract("test.memories", 1, Json = typeof(SliceJson))]
internal interface IMemories
{
    Task<ReadOnlyMemory<byte>> EchoBytesAsync(ReadOnlyMemory<byte> value, CancellationToken cancellationToken);

    Task<ReadOnlyMemory<byte>?> EchoOptionalBytesAsync(ReadOnlyMemory<byte>? value, CancellationToken cancellationToken);

    Task<ReadOnlyMemory<int>> EchoNumbersAsync(ReadOnlyMemory<int> value, CancellationToken cancellationToken);

    Task<ReadOnlyMemory<int>?> EchoOptionalNumbersAsync(ReadOnlyMemory<int>? value, CancellationToken cancellationToken);

    Task<MemoryBox> EchoBoxAsync(MemoryBox value, CancellationToken cancellationToken);

    IAsyncEnumerable<ReadOnlyMemory<byte>> StreamBytesAsync(ReadOnlyMemory<byte> value, CancellationToken cancellationToken);

    IAsyncEnumerable<ReadOnlyMemory<string?>> StreamTextsAsync(ReadOnlyMemory<string?> value, CancellationToken cancellationToken);
}

internal sealed record ArrayBox(byte[] Bytes, byte[]? Optional, int[] Numbers, int[]? OptionalNumbers)
{
    public List<byte[]> List { get; set; } = [];

    public Dictionary<string, double[]> Values { get; set; } = [];

    public byte[][] Nested { get; set; } = [];

    public int?[] Gaps { get; set; } = [];

    public Shape[] Shapes { get; set; } = [];

    public DayOfWeek[] Days { get; set; } = [];
}

internal sealed record MemoryBox(ReadOnlyMemory<byte> Bytes, ReadOnlyMemory<byte>? Optional, ReadOnlyMemory<int> Numbers, ReadOnlyMemory<int>? OptionalNumbers)
{
    public List<ReadOnlyMemory<byte>> List { get; set; } = [];

    public Dictionary<string, ReadOnlyMemory<double>> Values { get; set; } = [];

    public ReadOnlyMemory<ReadOnlyMemory<byte>> Nested { get; set; }

    public ReadOnlyMemory<int?> Gaps { get; set; }

    public ReadOnlyMemory<Shape> Shapes { get; set; }

    public ReadOnlyMemory<DayOfWeek> Days { get; set; }
}

/// <summary>A contract whose parameters are slices of arrays that the test overwrites.</summary>
[JsonRpcContract("test.slices", 1, Json = typeof(SliceJson), MaxAttachments = 3)]
internal interface ISlices
{
    Task SendAsync(ReadOnlyMemory<byte> bytes, ReadOnlyMemory<int> numbers, SliceBox box, CancellationToken cancellationToken);

    [Idempotent]
    Task SendAgainAsync(ReadOnlyMemory<byte> bytes, ReadOnlyMemory<int> numbers, SliceBox box, CancellationToken cancellationToken);

    [OneWay]
    Task LogAsync(ReadOnlyMemory<byte> bytes, ReadOnlyMemory<int> numbers, SliceBox box, CancellationToken cancellationToken);

    [Idempotent]
    IAsyncEnumerable<ReadOnlyMemory<byte>> StreamAsync(ReadOnlyMemory<byte> bytes, ReadOnlyMemory<int> numbers, SliceBox box, CancellationToken cancellationToken);

    Task<ISliceObject> OpenAsync(ReadOnlyMemory<byte> bytes, ReadOnlyMemory<int> numbers, SliceBox box, CancellationToken cancellationToken);

    /// <summary>Gets the names.</summary>
    Task<ReadOnlyMemory<string>> ReadAsync(ReadOnlyMemory<Handle> files, CancellationToken cancellationToken);

    /// <summary>Gets the length, which is 0 without the parameters.</summary>
    Task<int> CountAsync(ReadOnlyMemory<byte> bytes = default, ReadOnlyMemory<int> numbers = default, ReadOnlyMemory<byte>? optional = null, CancellationToken cancellationToken = default);
}

[JsonRpcObject]
internal interface ISliceObject : IAsyncDisposable
{
    Task SendAsync(ReadOnlyMemory<byte> bytes, ReadOnlyMemory<int> numbers, SliceBox box, CancellationToken cancellationToken);
}

internal sealed record SliceBox(ReadOnlyMemory<byte> Bytes, ReadOnlyMemory<int> Numbers);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(ArrayBox)), JsonSerializable(typeof(int[])), JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(MemoryBox)), JsonSerializable(typeof(ReadOnlyMemory<int>)), JsonSerializable(typeof(ReadOnlyMemory<string>))]
[JsonSerializable(typeof(SliceBox)), JsonSerializable(typeof(ReadOnlyMemory<Handle>))]
internal sealed partial class SliceJson : JsonSerializerContext;

internal sealed class ArrayService : IArrays
{
    public Task<byte[]> EchoBytesAsync(byte[] value, CancellationToken cancellationToken) => Task.FromResult(value);

    public Task<byte[]?> EchoOptionalBytesAsync(byte[]? value, CancellationToken cancellationToken) => Task.FromResult(value);

    public Task<int[]> EchoNumbersAsync(int[] value, CancellationToken cancellationToken) => Task.FromResult(value);

    public Task<int[]?> EchoOptionalNumbersAsync(int[]? value, CancellationToken cancellationToken) => Task.FromResult(value);

    public Task<ArrayBox> EchoBoxAsync(ArrayBox value, CancellationToken cancellationToken) => Task.FromResult(value);

    public IAsyncEnumerable<byte[]> StreamBytesAsync(byte[] value, CancellationToken cancellationToken) => RepeatAsync(value);

    public IAsyncEnumerable<string?[]> StreamTextsAsync(string?[] value, CancellationToken cancellationToken) => RepeatAsync(value);

    public static async IAsyncEnumerable<T> RepeatAsync<T>(T value)
    {
        yield return value;
        yield return value;
        await Task.CompletedTask;
    }
}

internal sealed class MemoryService : IMemories
{
    public Task<ReadOnlyMemory<byte>> EchoBytesAsync(ReadOnlyMemory<byte> value, CancellationToken cancellationToken) => Task.FromResult(value);

    public Task<ReadOnlyMemory<byte>?> EchoOptionalBytesAsync(ReadOnlyMemory<byte>? value, CancellationToken cancellationToken) => Task.FromResult(value);

    public Task<ReadOnlyMemory<int>> EchoNumbersAsync(ReadOnlyMemory<int> value, CancellationToken cancellationToken) => Task.FromResult(value);

    public Task<ReadOnlyMemory<int>?> EchoOptionalNumbersAsync(ReadOnlyMemory<int>? value, CancellationToken cancellationToken) => Task.FromResult(value);

    public Task<MemoryBox> EchoBoxAsync(MemoryBox value, CancellationToken cancellationToken) => Task.FromResult(value);

    public IAsyncEnumerable<ReadOnlyMemory<byte>> StreamBytesAsync(ReadOnlyMemory<byte> value, CancellationToken cancellationToken) => ArrayService.RepeatAsync(value);

    public IAsyncEnumerable<ReadOnlyMemory<string?>> StreamTextsAsync(ReadOnlyMemory<string?> value, CancellationToken cancellationToken) => ArrayService.RepeatAsync(value);
}

/// <summary>Keeps everything that it gets, as a service may do.</summary>
internal sealed class SliceService : ISlices
{
    public ConcurrentQueue<(string Method, ReadOnlyMemory<byte> Bytes, ReadOnlyMemory<int> Numbers, SliceBox Box)> Received { get; } = new();

    /// <summary>What <see cref="StreamAsync"/> returns.</summary>
    public Func<CancellationToken, IAsyncEnumerable<ReadOnlyMemory<byte>>>? Stream { get; set; }

    public Task SendAsync(ReadOnlyMemory<byte> bytes, ReadOnlyMemory<int> numbers, SliceBox box, CancellationToken cancellationToken) => AddAsync("send", bytes, numbers, box);

    public Task SendAgainAsync(ReadOnlyMemory<byte> bytes, ReadOnlyMemory<int> numbers, SliceBox box, CancellationToken cancellationToken) => AddAsync("sendAgain", bytes, numbers, box);

    public Task LogAsync(ReadOnlyMemory<byte> bytes, ReadOnlyMemory<int> numbers, SliceBox box, CancellationToken cancellationToken) => AddAsync("log", bytes, numbers, box);

    public IAsyncEnumerable<ReadOnlyMemory<byte>> StreamAsync(ReadOnlyMemory<byte> bytes, ReadOnlyMemory<int> numbers, SliceBox box, CancellationToken cancellationToken)
    {
        AddAsync("stream", bytes, numbers, box);
        return Stream?.Invoke(cancellationToken) ?? ArrayService.RepeatAsync(bytes);
    }

    public Task<ISliceObject> OpenAsync(ReadOnlyMemory<byte> bytes, ReadOnlyMemory<int> numbers, SliceBox box, CancellationToken cancellationToken)
    {
        AddAsync("open", bytes, numbers, box);
        return Task.FromResult<ISliceObject>(new Item(this));
    }

    public Task<ReadOnlyMemory<string>> ReadAsync(ReadOnlyMemory<Handle> files, CancellationToken cancellationToken)
    {
        var names = new List<string>();
        foreach (var file in files.Span)
        {
            using (file) names.Add(file.Name);
        }
        return Task.FromResult<ReadOnlyMemory<string>>(names.ToArray());
    }

    public Task<int> CountAsync(ReadOnlyMemory<byte> bytes, ReadOnlyMemory<int> numbers, ReadOnlyMemory<byte>? optional, CancellationToken cancellationToken) => Task.FromResult(bytes.Length + numbers.Length + (optional?.Length ?? 0));

    private Task AddAsync(string method, ReadOnlyMemory<byte> bytes, ReadOnlyMemory<int> numbers, SliceBox box)
    {
        Received.Enqueue((method, bytes, numbers, box));
        return Task.CompletedTask;
    }

    private sealed class Item(SliceService all) : ISliceObject
    {
        public Task SendAsync(ReadOnlyMemory<byte> bytes, ReadOnlyMemory<int> numbers, SliceBox box, CancellationToken cancellationToken) => all.AddAsync("item", bytes, numbers, box);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
