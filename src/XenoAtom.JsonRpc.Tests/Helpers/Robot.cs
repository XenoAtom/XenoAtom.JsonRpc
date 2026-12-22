// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text.Json.Serialization;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>A contract whose code the generator writes.</summary>
[JsonRpcContract("test.robot", 2, Json = typeof(RobotJson))]
internal interface IRobot
{
    Task<Position> GetPositionAsync(CancellationToken cancellationToken);

    [JsonRpcPermission("move")]
    Task<Position> MoveAsync(int x, int y = 7, CancellationToken cancellationToken = default);

    Task<string?> FindNameAsync(int id, CancellationToken cancellationToken);

    Task ResetAsync(CancellationToken cancellationToken);

    [Idempotent]
    Task<int> MeasureAsync(CancellationToken cancellationToken);

    [OneWay]
    Task LogAsync(string text, CancellationToken cancellationToken);

    IAsyncEnumerable<Position> CountAsync(int count, CancellationToken cancellationToken);

    [Idempotent]
    IAsyncEnumerable<int?> WatchAsync(CancellationToken cancellationToken);
}

internal sealed record Position(int X, int Y);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Position))]
internal sealed partial class RobotJson : JsonSerializerContext;

/// <summary>A service whose methods the test replaces.</summary>
internal sealed class Robot : IRobot
{
    public Func<CancellationToken, Task<int>> Measure { get; set; } = static _ => Task.FromResult(1);

    public Func<CancellationToken, IAsyncEnumerable<Position>> Count { get; set; } = static _ => throw new NotSupportedException();

    public Func<CancellationToken, IAsyncEnumerable<int?>> Watch { get; set; } = static _ => throw new NotSupportedException();

    public TaskCompletionSource<string> Logged { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<Position> GetPositionAsync(CancellationToken cancellationToken) => Task.FromResult(new Position(1, 2));

    public Task<Position> MoveAsync(int x, int y, CancellationToken cancellationToken) => Task.FromResult(new Position(x, y));

    public Task<string?> FindNameAsync(int id, CancellationToken cancellationToken) => Task.FromResult(id == 1 ? "one" : null);

    public Task ResetAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<int> MeasureAsync(CancellationToken cancellationToken) => Measure(cancellationToken);

    public Task LogAsync(string text, CancellationToken cancellationToken)
    {
        Logged.TrySetResult(text);
        return Task.CompletedTask;
    }

    public IAsyncEnumerable<Position> CountAsync(int count, CancellationToken cancellationToken) => Count(cancellationToken);

    public IAsyncEnumerable<int?> WatchAsync(CancellationToken cancellationToken) => Watch(cancellationToken);
}

/// <summary>A client that does not know the contract, and a robot.</summary>
internal sealed class RobotPair
{
    public RobotPair(Robot? robot = null, JsonRpcOptions? serviceOptions = null, JsonRpcOptions? clientOptions = null)
    {
        var (one, two) = JsonRpcMemoryTransport.CreatePair();
        ServiceConnection = new JsonRpcConnection(one, serviceOptions);
        ServiceConnection.Serve<IRobot>(robot ?? new Robot());
        ServiceConnection.Start();
        ClientConnection = new JsonRpcConnection(two, clientOptions);
        ClientConnection.Start();
        Client = new JsonRpcDynamicClient(ClientConnection);
    }

    public JsonRpcConnection ServiceConnection { get; }

    public JsonRpcConnection ClientConnection { get; }

    public JsonRpcDynamicClient Client { get; }
}
