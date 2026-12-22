// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace XenoAtom.JsonRpc.Tests.HandWritten;

/// <summary>
/// A contract whose code is written by hand in <see cref="HandWrittenContract"/>: it has no attribute, so the generator does not see it.
/// </summary>
// [JsonRpcContract("test.hand", 1, Minor = 2, Json = typeof(HandWrittenJson))]
public interface IHandWritten
{
    Task<State> GetStateAsync(CancellationToken cancellationToken);

    // [JsonRpcPermission("set")]
    Task SetTimeAsync(DateTimeOffset time, CancellationToken cancellationToken);

    // [Idempotent, Deadline(2.5)]
    ValueTask<int> AddAsync(int left, int right = 1, CancellationToken cancellationToken = default);

    // [OneWay]
    ValueTask LogAsync(string message, string? category, CancellationToken cancellationToken);

    Task<State?> FindAsync(StateKind kind, Query query, TimeSpan? age, byte[] data, CancellationToken cancellationToken);

    IAsyncEnumerable<State> WatchAsync(int count, CancellationToken cancellationToken);
}

public sealed record State(DateTimeOffset Now, bool IsSynchronized);

public sealed record Query(string Text, int Maximum = 10);

public enum StateKind
{
    Current,
    Previous,
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(State))]
[JsonSerializable(typeof(Query))]
[JsonSerializable(typeof(StateKind))]
public sealed partial class HandWrittenJson : JsonSerializerContext;
