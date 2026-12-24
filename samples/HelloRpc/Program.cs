using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using XenoAtom.JsonRpc;

// Two connections in one process. Another transport connects two processes or two computers.
// This pair carries one attachment, which the alarms below need for their own connections.
var (one, two) = JsonRpcMemoryTransport.CreatePair(1, static attachment => attachment);

await using var service = new JsonRpcConnection(one, new JsonRpcOptions { CreateObjectPair = JsonRpcMemoryTransport.CreateObjectPair });
service.Serve<IClock>(new Clock());
service.Start();

await using var client = new JsonRpcConnection(two, new JsonRpcOptions { OpenObject = JsonRpcMemoryTransport.OpenObject });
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

// An object stays in the service, and has a connection of its own. The end of the block disposes it there.
await using (var alarm = await clock.SetAlarmAsync(new DateTimeOffset(2026, 12, 23, 7, 0, 0, TimeSpan.Zero), default))
{
    await alarm.SnoozeAsync(TimeSpan.FromMinutes(5), default);
    Console.WriteLine($"Alarm: {await alarm.GetTimeAsync(default)}");
}

// An error of the service becomes an exception of the client.
try
{
    await clock.SetTimeAsync(DateTimeOffset.MinValue, default);
}
catch (JsonRpcException exception)
{
    Console.WriteLine($"Error {exception.Code}: {exception.Message}");
}

// A client without the interface knows the contract only by its description. Its parameters and results are JSON.
var dynamicClient = new JsonRpcDynamicClient(client);
var description = await dynamicClient.CallAsync(new JsonRpcDynamicMethod("rpc.discover"), null, default);
foreach (var method in description.GetProperty("methods").EnumerateArray()) Console.WriteLine($"Method: {method.GetProperty("name")}");

await dynamicClient.CallAsync(new JsonRpcDynamicMethod("sample.clock/setTime"), JsonElement.Parse("""{"time":"2027-01-01T00:00:00Z"}"""), default);
await foreach (var state in dynamicClient.StreamAsync(new JsonRpcDynamicMethod("sample.clock/watchState"), null, default)) Console.WriteLine($"JSON: {state}");

// The settings of the clock are a record with a schema: contracts/sample.clock.settings.schema.json. A member that is missing has its default value.
var settings = JsonSerializer.Deserialize("""{"hours":24,"cities":["Paris"]}""", ClockJson.Default.ClockSettings)!;
Console.WriteLine($"Settings: {settings.Hours} hours, {settings.Color} hands, {string.Join(", ", settings.Cities)}");

/// <summary>A clock that can be read and set.</summary>
[JsonRpcContract("sample.clock", 1, Minor = 1, MaxAttachments = 1, Json = typeof(ClockJson))]
public interface IClock
{
    /// <summary>Gets the time of the clock.</summary>
    Task<ClockState> GetStateAsync(CancellationToken cancellationToken);

    /// <summary>Sets the clock.</summary>
    [JsonRpcPermission("set")]
    Task SetTimeAsync(DateTimeOffset time, CancellationToken cancellationToken);

    /// <summary>Gets the time of the clock, then each change of it.</summary>
    IAsyncEnumerable<ClockState> WatchStateAsync(CancellationToken cancellationToken);

    /// <summary>Sets an alarm.</summary>
    Task<IAlarm> SetAlarmAsync(DateTimeOffset time, CancellationToken cancellationToken);
}

/// <summary>An alarm of a clock. It is set until its connection ends.</summary>
[JsonRpcObject]
public interface IAlarm : IAsyncDisposable
{
    /// <summary>Gets when it rings.</summary>
    Task<DateTimeOffset> GetTimeAsync(CancellationToken cancellationToken);

    /// <summary>Makes it ring later.</summary>
    [OneWay]
    Task SnoozeAsync(TimeSpan duration, CancellationToken cancellationToken);
}

/// <summary>The time of a clock.</summary>
/// <param name="Now">The time.</param>
/// <param name="IsSynchronized">Whether somebody has set the clock.</param>
public sealed record ClockState(DateTimeOffset Now, bool IsSynchronized);

/// <summary>How the clock looks.</summary>
[JsonRpcSchema("sample.clock.settings", Json = typeof(ClockJson))]
public sealed record ClockSettings
{
    /// <summary>The number of hours on the dial.</summary>
    [Range(12, 24)]
    public int Hours { get; init; } = 12;

    /// <summary>The color of the hands.</summary>
    public HandColor Color { get; init; } = HandColor.Black;

    /// <summary>The cities whose time is shown below the dial.</summary>
    [MaxCount(4), StringLength(40, MinimumLength = 1)]
    public IReadOnlyList<string> Cities { get; init; } = [];
}

/// <summary>The color of a hand.</summary>
public enum HandColor
{
    /// <summary>Black, for a light dial.</summary>
    Black,

    /// <summary>White, for a dark dial.</summary>
    White,
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(ClockState))]
[JsonSerializable(typeof(ClockSettings))]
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

    public Task<IAlarm> SetAlarmAsync(DateTimeOffset time, CancellationToken cancellationToken) => Task.FromResult<IAlarm>(new Alarm(time));
}

internal sealed class Alarm(DateTimeOffset time) : IAlarm
{
    private DateTimeOffset _time = time;

    public Task<DateTimeOffset> GetTimeAsync(CancellationToken cancellationToken) => Task.FromResult(_time);

    public Task SnoozeAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        _time += duration;
        return Task.CompletedTask;
    }

    // The library calls it once, also when the client is gone without a word.
    public ValueTask DisposeAsync()
    {
        Console.WriteLine("The alarm is off");
        return default;
    }
}
