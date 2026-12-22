using System.Text.Json.Serialization;
using XenoAtom.JsonRpc;

// Two connections in one process. Another transport connects two processes or two computers.
var (one, two) = JsonRpcMemoryTransport.CreatePair();

await using var service = new JsonRpcConnection(one);
service.Serve<IClock>(new Clock());
service.Start();

await using var client = new JsonRpcConnection(two);
client.Start();
var clock = client.GetClient<IClock>();

// Both calls leave in one message at the end of the block, and their answers come together.
Task set;
Task<ClockState> get;
using (JsonRpcGroup.Begin())
{
    set = clock.SetTimeAsync(new DateTimeOffset(2026, 12, 22, 18, 0, 0, TimeSpan.Zero), default);
    get = clock.GetStateAsync(default);
}
await set;
Console.WriteLine($"State: {await get}");

// A stream gives its values as the client asks for them.
await foreach (var state in clock.WatchStateAsync(default)) Console.WriteLine($"Watched: {state}");

// An error of the service becomes an exception of the client.
try
{
    await clock.SetTimeAsync(DateTimeOffset.MinValue, default);
}
catch (JsonRpcException exception)
{
    Console.WriteLine($"Error {exception.Code}: {exception.Message}");
}

/// <summary>A clock that can be read and set.</summary>
[JsonRpcContract("sample.clock", 1, Json = typeof(ClockJson))]
public interface IClock
{
    /// <summary>Gets the time of the clock.</summary>
    Task<ClockState> GetStateAsync(CancellationToken cancellationToken);

    /// <summary>Sets the clock.</summary>
    [JsonRpcPermission("set")]
    Task SetTimeAsync(DateTimeOffset time, CancellationToken cancellationToken);

    /// <summary>Gets the time of the clock, then each change of it.</summary>
    IAsyncEnumerable<ClockState> WatchStateAsync(CancellationToken cancellationToken);
}

/// <summary>The time of a clock.</summary>
/// <param name="Now">The time.</param>
/// <param name="IsSynchronized">Whether somebody has set the clock.</param>
public sealed record ClockState(DateTimeOffset Now, bool IsSynchronized);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(ClockState))]
public sealed partial class ClockJson : JsonSerializerContext;

internal sealed class Clock : IClock
{
    private ClockState _state = new(DateTimeOffset.UnixEpoch, false);

    public Task<ClockState> GetStateAsync(CancellationToken cancellationToken) => Task.FromResult(_state);

    public Task SetTimeAsync(DateTimeOffset time, CancellationToken cancellationToken)
    {
        if (time < DateTimeOffset.UnixEpoch) throw new JsonRpcException(1, "The clock begins in 1970.");
        _state = new ClockState(time, true);
        return Task.CompletedTask;
    }

    public async IAsyncEnumerable<ClockState> WatchStateAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        for (var i = 0; i < 3; i++)
        {
            yield return _state;
            await Task.Delay(10, cancellationToken);
            _state = _state with { Now = _state.Now.AddSeconds(1) };
        }
    }
}
