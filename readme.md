# XenoAtom.JsonRpc [![ci](https://github.com/XenoAtom/XenoAtom.JsonRpc/actions/workflows/ci.yml/badge.svg)](https://github.com/XenoAtom/XenoAtom.JsonRpc/actions/workflows/ci.yml) [![NuGet](https://img.shields.io/nuget/v/XenoAtom.JsonRpc.svg)](https://www.nuget.org/packages/XenoAtom.JsonRpc/)

<img align="right" width="256px" height="256px" src="https://raw.githubusercontent.com/XenoAtom/XenoAtom.JsonRpc/main/img/XenoAtom.JsonRpc.png">

XenoAtom.JsonRpc turns a C# interface into a client and a service that call each other over a connection. The messages are standard [JSON-RPC 2.0](https://www.jsonrpc.org/specification), so the other side can also be a program in another language.

A source generator writes the code. There is no reflection, and it works with NativeAOT.

## ✨ Features

- **The contract is a C# interface**: calls, streams (`IAsyncEnumerable<T>`) and notifications are normal methods
- **Checked by the compiler**: what cannot be sent is an error of the build, with the line to add or to change
- **Safe by default**: each call has a deadline, each connection has limits, and an unexpected exception never leaves the service
- **Both directions**: each side of a connection can serve contracts and call those of the other side
- **Reconnection**: a call that has certainly not run goes to the next connection by itself
- **Permissions**: a method names the permission that it needs, and the service decides who has it
- **Groups**: several calls in one message
- **Attachments**: things that cannot be JSON, such as file descriptors, when the transport can carry them
- **Objects**: a method can return an object that stays in the service, with a connection of its own
- **A public description**: an [OpenRPC](https://spec.open-rpc.org/) document for each contract, and an error of the build when a change would break existing clients
- **Schemas of records**: a JSON Schema for the settings of a program, with descriptions, default values and limits, and an error of the build when a change would break existing files
- **Transports**: WebSocket, streams and pipes, memory, or one of your own
- **Tracing** with `System.Diagnostics.Activity`

## 📐 Requirements

XenoAtom.JsonRpc targets `net10.0` and `net11.0`. It needs the SDK of .NET 10 or later, and has no dependency.

## 📦 Package

```sh
dotnet add package XenoAtom.JsonRpc
```

This is the only package. The source generator is inside. Add it to each project that contains a contract, see [Projects and the generator](doc/contracts.md#projects-and-the-generator).

## 🚀 Quick start

Create a console project, add the package, and add these three files.

**`IClock.cs`** is the contract. The `JsonSerializerContext` tells `System.Text.Json` which types to read and write.

```csharp
using System.Text.Json.Serialization;
using XenoAtom.JsonRpc;

[JsonRpcContract("sample.clock", 1, Json = typeof(ClockJson))]
public interface IClock
{
    Task<ClockState> GetStateAsync(CancellationToken cancellationToken);

    Task SetTimeAsync(DateTimeOffset time, CancellationToken cancellationToken);

    IAsyncEnumerable<ClockState> WatchStateAsync(CancellationToken cancellationToken);
}

public sealed record ClockState(DateTimeOffset Now, bool IsSynchronized);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(ClockState))]
public sealed partial class ClockJson : JsonSerializerContext;
```

**`Clock.cs`** is the service. It is a normal class that implements the interface.

```csharp
using System.Runtime.CompilerServices;
using XenoAtom.JsonRpc;

public sealed class Clock : IClock
{
    private ClockState _state = new(DateTimeOffset.UnixEpoch, false);

    public Task<ClockState> GetStateAsync(CancellationToken cancellationToken) => Task.FromResult(_state);

    public Task SetTimeAsync(DateTimeOffset time, CancellationToken cancellationToken)
    {
        if (time < DateTimeOffset.UnixEpoch) throw new JsonRpcException(1, "The clock begins in 1970.");
        _state = new ClockState(time, true);
        return Task.CompletedTask;
    }

    public async IAsyncEnumerable<ClockState> WatchStateAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        while (true)
        {
            yield return _state;
            await Task.Delay(100, cancellationToken);
            _state = _state with { Now = _state.Now.AddSeconds(1) };
        }
    }
}
```

**`Program.cs`** connects both. Here they are in one process, which is also useful for tests.

```csharp
using XenoAtom.JsonRpc;

var (one, two) = JsonRpcMemoryTransport.CreatePair();

// The side of the service
await using var server = new JsonRpcConnection(one);
server.Serve<IClock>(new Clock());
server.Start();

// The side of the client
await using var connection = new JsonRpcConnection(two);
connection.Start();
IClock clock = connection.GetClient<IClock>();

await clock.SetTimeAsync(new DateTimeOffset(2026, 12, 24, 18, 0, 0, TimeSpan.Zero), default);
Console.WriteLine(await clock.GetStateAsync(default));

try
{
    await clock.SetTimeAsync(DateTimeOffset.MinValue, default);
}
catch (JsonRpcException exception)
{
    Console.WriteLine($"Error {exception.Code}: {exception.Message}");
}

var count = 0;
await foreach (var state in clock.WatchStateAsync(default))
{
    Console.WriteLine(state.Now.Second);
    if (++count == 3) break; // This also stops the stream of the service
}
```

It writes the state of the clock, `Error 1: The clock begins in 1970.`, and the seconds `0`, `1` and `2`.

For two processes or two computers, only the transport is another one: see [Transports](doc/transports.md).

## 📖 Documentation

| Page | Content |
| :--- | :--- |
| [Contracts](doc/contracts.md) | Attributes, allowed types, attachments, objects, versions, and contract diagnostics (`JRPC001` to `JRPC011`, `JRPC017`) |
| [Connections](doc/connections.md) | Life of a connection, errors, deadlines, cancellation, reconnection, permissions, streams, objects, groups, threads, tracing and limits |
| [Transports](doc/transports.md) | WebSocket, streams and pipes, memory, and how to write your own |
| [Contract files](doc/contract-files.md) | Descriptions, publishing, compatible changes, `rpc.discover`, and calls without the interface |
| [Schemas of records](doc/schemas.md) | `[JsonRpcSchema]`, descriptions, default values, limits, keywords of your own, replaced members, and the errors `JRPC012` to `JRPC016` |
| [Messages](doc/messages.md) | What is on the wire, for the other side in another language |

[HelloRpc](samples/HelloRpc/Program.cs) is a complete sample in one file.

## 🪪 License

This software is released under the [BSD-2-Clause license](https://opensource.org/licenses/BSD-2-Clause).

## 🤗 Author

Alexandre Mutel aka [xoofx](https://xoofx.github.io).
