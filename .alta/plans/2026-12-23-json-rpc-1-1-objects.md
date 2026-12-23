---
title: "XenoAtom.JsonRpc 1.1: objects with a connection of their own"
status: in-progress
created: 2026-12-23
summary: A method of a contract can return an object. The caller gets a generated client for it, and both sides talk over a connection that exists only for this object. Melody's display service returns its surfaces this way (plan 11 of the services of Melody).
---

# XenoAtom.JsonRpc 1.1: objects with a connection of their own

A service returns an instance of an interface, and the caller gets a client for it. Each object has its own connection, so a slow one does not hold back the others, and the end of the connection ends the object.

It comes after [1.0](2026-12-22-json-rpc-1-0.md), on the branch `add/objects`, and goes to `main` after the tag 1.0.0.

## What it looks like

```csharp
[JsonRpcContract("melody.display", 1, Json = typeof(DisplayJson), MaxAttachments = 16)]
public interface IDisplay
{
    Task<ISurface> CreateSurfaceAsync(SurfaceOptions options, CancellationToken cancellationToken = default);
}

/// <summary>One surface. It lives as long as its connection.</summary>
[JsonRpcObject]
public interface ISurface : IAsyncDisposable
{
    [OneWay]
    Task PresentAsync(int image, OwnedFd? rendered, CancellationToken cancellationToken = default);

    IAsyncEnumerable<SurfaceEvent> ReadEventsAsync(CancellationToken cancellationToken = default);
}
```

## The public API

| Member | Meaning |
| :--- | :--- |
| `JsonRpcObjectAttribute` | Marks the interface of an object. It has no arguments, and a library can derive its own attribute from it. |
| `JsonRpcOptions.CreateObjectPair` | `Func<(IJsonRpcTransport Own, IDisposable ForPeer)>?`: makes a connection for an object of a service. `ForPeer` leaves as the attachment of the answer. |
| `JsonRpcOptions.OpenObject` | `Func<IDisposable, IJsonRpcTransport>?`: makes the transport of the caller from the attachment. |
| `JsonRpcOptions.MaxObjects` | How many objects the services of a connection can have at the same time, 64 by default. |
| `JsonRpcMethodInfo.ReturnsObject` | Whether a method returns an object. |
| `JsonRpcMemoryTransport.CreateObjectPair`, `OpenObject` | Both options for tests. `CreateObjectPair()` is for objects without attachments, and the overload `(int maxAttachments, Func<IDisposable, IDisposable> copyAttachment)` for the others. |
| `XenoAtom.JsonRpc.Generated` | `JsonRpcMethodFlags.Object`, `JsonRpcCall.ReturnObject`, `JsonRpcRequest.SendObjectAsync`, `JsonRpcClient.CloseAsync` |

## The messages

- **The answer** is `{"jsonrpc":"2.0","id":1,"result":{"$object":0}}`. The number is the position of the attachment. The form belongs to the library, because a memory transport and a socket have different attachments.
- **On the connection of the object**, its methods are called as those of a contract: `melody.display/surface.present`. The name is that of the interface without its `I`, then a point, then the name of the method.
- **The description** lists the methods of an object after those of the contract, with `"x-object": "melody.display/surface"`. The result of the method that returns it is a schema with the same `x-object`.

## The rules

1. **An object belongs to the contract that returns it:** its JSON context, limits and version. The generator writes its methods with those of the contract, and nobody can serve or call it alone.
2. **The settings are those of the connection that created it,** `State`, `Context`, `Authorize` and `OnFailure` included. `JsonRpcConnection.Current` in a method of the object is the connection of the object, so the service ends an object with `Current.CloseAsync(reason)`.
3. **The instance is disposed exactly once, after its last method, on the `Context`:** when its connection ends for any reason, when the call was cancelled or its connection ended before the service returned the instance, and when the answer cannot be sent or opened.
4. **An object ends with the connection that created it,** with the same reason. `Completion` of that connection waits until the object is disposed.
5. **The client of an object never moves to another connection.** `DisposeAsync` closes its connection.
6. **`MaxObjects` counts from the start of the call until the end of `DisposeAsync`,** otherwise calls at the same time could pass it. Objects that objects return count for the first connection. One more is `Exhausted`.
7. **Without `CreateObjectPair`,** or on a transport without attachments, the method is not there (`-32601`), and the service is not asked. Without `OpenObject`, the call fails with `WrongState` and is not sent.
8. **A message that is not allowed on the connection of an object goes to `OnFailure`,** because the service does not see this connection. That a caller is gone is no failure.

## The errors of the build

`JRPC011` for each use of an object that does not work, and its text says what is possible: only `Task<T>` and `ValueTask<T>` of a method can return one. It covers a parameter, a member of a type, a value of a stream, an item of a list or dictionary, an interface that is generic, not visible, or not exactly an `IAsyncDisposable`, two objects of a contract with the same name, and a contract without `MaxAttachments`.

## Steps

- [x] 1. **Runtime:** the connection of an object, its end, the limit, the memory transport. With a contract and a client written by hand.
- [x] 2. **Generator:** parser, client and service of an object, `JRPC011`. No step runs again after a change in an unrelated file.
- [x] 3. **Description:** OpenRPC, `rpc.discover`, comparison (`JRPC101` to `JRPC103`). `JsonRpcDynamicClient` fails with a clear error and disposes the attachment.
- [x] 4. **Documentation and sample:** `doc/contracts.md`, `doc/connections.md`, `doc/messages.md`, `doc/transports.md`, `doc/contract-files.md`, `readme.md`, and an alarm in `HelloRpc`.
- [x] 5. **Benchmark:** a one-way call on an object costs the same as on a normal connection (`ObjectBenchmarks`: 496 B on both, about 0.8 µs on both).
- [x] 6. **Reviews**, as for 1.0: `codex:gpt-6-astra@xhigh` for the whole, `antigravity-acp:gemini-4-neon@high` for the state of the connections. They found six faults, which are corrected with tests: a generic object that crashed the compiler, generated names that hide each other (two), a `Completion` that came before `OpenObject` had ended, an attachment that was disposed twice, and a failure of an object that was not reported.
- [x] 7. **To `main`** after the tag 1.0.0, then the release 1.1.0. Nothing goes to `main` between a version tag and the end of its release run, because dotnet-releaser only publishes the newest commit of `main`. The objects went there too early, and stopped the first attempt of 1.0.0.

## How it is verified

- [x] The instance is disposed exactly once after `DisposeAsync` of the client, a lost connection, the end of the first connection, a cancelled call whose answer arrives later, and an answer that cannot be sent (`ObjectTests`).
- [x] After 1,000 objects nothing is left (`MemoryTests`).
- [x] The same with generated code, also with NativeAOT and trimming, without warnings. A project outside of the repository uses the package for this.
- [x] All tests pass on Windows, on Linux and in the CI, with and without runtime async.
- [x] A one-way call on an object takes the same time and bytes as on a normal connection.
