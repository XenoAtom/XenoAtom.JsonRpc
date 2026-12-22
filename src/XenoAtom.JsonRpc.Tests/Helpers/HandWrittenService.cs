// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using XenoAtom.JsonRpc.Tests.HandWritten;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>A service whose methods the test replaces.</summary>
internal sealed class HandWrittenService : IHandWritten
{
    public static readonly State DefaultState = new(new DateTimeOffset(2026, 12, 22, 18, 0, 0, TimeSpan.Zero), true);

    public Func<CancellationToken, Task<State>> GetState { get; set; } = static _ => Task.FromResult(DefaultState);

    public Func<DateTimeOffset, CancellationToken, Task> SetTime { get; set; } = static (_, _) => Task.CompletedTask;

    public Func<int, int, CancellationToken, ValueTask<int>> Add { get; set; } = static (left, right, _) => new ValueTask<int>(left + right);

    public Func<string, string?, CancellationToken, ValueTask> Log { get; set; } = static (_, _, _) => ValueTask.CompletedTask;

    public Func<StateKind, Query, TimeSpan?, byte[], CancellationToken, Task<State?>> Find { get; set; } = static (_, _, _, _, _) => Task.FromResult<State?>(null);

    public Task<State> GetStateAsync(CancellationToken cancellationToken) => GetState(cancellationToken);

    public Task SetTimeAsync(DateTimeOffset time, CancellationToken cancellationToken) => SetTime(time, cancellationToken);

    public ValueTask<int> AddAsync(int left, int right, CancellationToken cancellationToken) => Add(left, right, cancellationToken);

    public ValueTask LogAsync(string message, string? category, CancellationToken cancellationToken) => Log(message, category, cancellationToken);

    public Task<State?> FindAsync(StateKind kind, Query query, TimeSpan? age, byte[] data, CancellationToken cancellationToken) => Find(kind, query, age, data, cancellationToken);

    public IAsyncEnumerable<State> WatchAsync(int count, CancellationToken cancellationToken) => throw new NotSupportedException();
}
