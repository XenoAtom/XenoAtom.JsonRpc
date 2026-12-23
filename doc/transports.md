# Transports

A transport carries the messages between two connections. It does not look into them. Both sides must use the same kind of transport.

| Transport | For |
| :--- | :--- |
| [`JsonRpcWebSocketTransport`](#websocket) | Two computers, or a browser |
| [`JsonRpcStreamTransport`](#streams) | Two processes, over the standard input and output or a named pipe |
| [`JsonRpcMemoryTransport`](#memory) | Two parts of one process, and tests |
| [`IJsonRpcTransport`](#your-own-transport) | Everything else, for example a socket that also carries file descriptors |

A connection owns its transport, and the transport owns its WebSocket or its streams. So it is enough to dispose the connection.

> [!IMPORTANT]
> A transport does not know who is on the other side. Encryption and the check of a user are the work of what is under it, such as `wss://` or the access rights of a pipe. [Permissions](connections.md#permissions) then decide what this user can call.

The examples use the contract and the service of the [quick start](../readme.md#-quick-start).

## WebSocket

Each message is one text message of the WebSocket.

The server, with ASP.NET Core:

```csharp
var app = WebApplication.CreateBuilder(args).Build();
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15), KeepAliveTimeout = TimeSpan.FromSeconds(15) });

var clock = new Clock();
app.Map("/rpc", async (HttpContext context) =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }

    var webSocket = await context.WebSockets.AcceptWebSocketAsync();
    await using var connection = new JsonRpcConnection(new JsonRpcWebSocketTransport(webSocket));
    connection.Serve<IClock>(clock);
    connection.Start();

    // The WebSocket ends with the request, so the request waits for the connection
    await connection.Completion.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
});
```

The client, which can also [connect by itself](connections.md#when-a-connection-ends) and again after an interruption:

```csharp
var webSocket = new ClientWebSocket();
webSocket.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
webSocket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(15);
await webSocket.ConnectAsync(new Uri("ws://localhost:5000/rpc"), default);

await using var connection = new JsonRpcConnection(new JsonRpcWebSocketTransport(webSocket));
connection.Start();
IClock clock = connection.GetClient<IClock>();
```

- **A computer that disappears** sends no end. Without `KeepAliveTimeout`, this can stay unnoticed for a long time. The deadlines of the calls work in any case.
- **The end:** the transport sends the close message and waits up to one second for that of the other side, so that the last messages arrive.
- **The status of a close message:** `Completion` fails when the other side closes with another status than 1000, 1001 or none. The inner exception contains the status and its text.
- **Binary messages** with JSON are read too.

## Streams

A stream has no messages, only bytes. So both sides must use the same framing:

| `JsonRpcFraming` | Bytes of a message | Used by |
| :--- | :--- | :--- |
| `ContentLength` | `Content-Length: 25`, an empty line, and the JSON. The lines end with `\r\n`. | The language server protocol, StreamJsonRpc |
| `Lines` | The JSON and `\n`. The JSON has no line break. | Simple tools and scripts |

A reader is less strict: lines can end with `\n` or `\r\n`, `ContentLength` ignores other headers, and `Lines` ignores empty lines. The headers of `ContentLength`, including the terminating empty line, are limited to 1024 bytes.

### A child process

The parent starts the process and talks to it over its standard input and output:

```csharp
var start = new ProcessStartInfo("clock-service") { RedirectStandardInput = true, RedirectStandardOutput = true };
using var process = Process.Start(start)!;

await using var connection = new JsonRpcConnection(new JsonRpcStreamTransport(process.StandardOutput.BaseStream, process.StandardInput.BaseStream, JsonRpcFraming.ContentLength));
connection.Start();
IClock clock = connection.GetClient<IClock>();
```

The child process:

```csharp
await using var connection = new JsonRpcConnection(new JsonRpcStreamTransport(Console.OpenStandardInput(), Console.OpenStandardOutput(), JsonRpcFraming.ContentLength));
connection.Serve<IClock>(new Clock());
connection.Start();
await connection.Completion;
```

When the parent closes its connection or ends, the input of the child ends. Then `Completion` ends too, and so does the process.

> [!WARNING]
> Nothing else may write to the standard output of the child: one `Console.WriteLine` breaks the connection. Write the log to `Console.Error`.

### A named pipe

```csharp
var pipe = new NamedPipeServerStream("clock", PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
await pipe.WaitForConnectionAsync();
await using var connection = new JsonRpcConnection(new JsonRpcStreamTransport(pipe, pipe, JsonRpcFraming.ContentLength));
```

The client does the same with a `NamedPipeClientStream` and `ConnectAsync`. Both sides need `PipeOptions.Asynchronous`. Without it, Windows does not write to a pipe while somebody reads from it, and the first call hangs.

### Threads

Some streams have no asynchronous access. While a connection waits for a message from such a stream, it keeps one thread of the pool busy:

- `Console.OpenStandardInput()`, on each system,
- an anonymous pipe, on Windows,
- the redirected output of a child process, on Windows with .NET 10. With .NET 11 it is asynchronous.

One connection of this kind does no harm. With many of them the pool can run out of threads, and .NET adds new ones only slowly, so calls on all connections wait and can miss their deadlines. Then use named pipes with `PipeOptions.Asynchronous`, or set `ThreadPoolMinThreads` in the project file to more than the number of these connections.

### The end of a stream

The end of the input is the normal end of the connection. `Completion` fails when the input ends in the middle of a message, or contains something that is not in the framing.

> [!NOTE]
> Over a raw TCP connection, the other side can lose the last messages, also the [reason of a close](connections.md#close-with-a-reason). When one side closes its socket before it has read everything, the system resets the connection. Calls then fail with `Unavailable`, and `Completion` fails. The WebSocket transport avoids this, because both sides close together.

## Memory

```csharp
var (one, two) = JsonRpcMemoryTransport.CreatePair();
```

There is no thread and no queue: the other side reads a message on the thread that sends it. Use [`JsonRpcOptions.Context`](connections.md#threads) to run the methods of a service elsewhere.

The other overload of `CreatePair` carries [attachments](contracts.md#attachments). It gets a function that copies them, as a socket does with a file descriptor.

`CreateObjectPair` and `OpenObject` are the two settings for [objects](connections.md#objects). When the methods of an object have attachments or return further objects, use the overload with a limit and a function, as for `CreatePair`.

## Your own transport

Implement `IJsonRpcTransport`: `SendAsync`, `ReceiveAsync` and `DisposeAsync`. [JsonRpcStreamTransport.cs](../src/XenoAtom.JsonRpc/Transports/JsonRpcStreamTransport.cs) is an example.

**What the connection promises**

- It never runs `SendAsync` twice at the same time, nor `ReceiveAsync`. But one of each can run at once.
- It cancels the token of both before it calls `DisposeAsync`.

**What the transport must do**

- **Keep the order** of the messages, and never return a part of one.
- **Tell whether a message may have left.** `SendAsync` throws a `JsonRpcException` with `MayHaveRun` `false` only when certainly nothing of it has left. The call in it then goes to [another connection](connections.md#when-a-connection-ends). Any other exception means that the call may have run.
- **Read on after a failed send.** The other side has often just closed, and its last answers and its reason are still to be read.
- **Refuse a message that is larger than `maxBytes`** with a `JsonRpcException` and the code `Exhausted`, before all of it is in memory.
- **Return `null` at the end**, when the other side has closed. An exception means that something went wrong.
- **Keep the JSON valid until the next `ReceiveAsync`**, also when `DisposeAsync` is called meanwhile. One buffer is enough, but do not give it back to a pool in `DisposeAsync`.
- **End both** `SendAsync` and `ReceiveAsync` in `DisposeAsync`. It can come at any time, also while another thread is just starting one of them. Not every .NET stream can be disposed at this moment, so use a lock when yours cannot.

The connection reads on where the task of `ReceiveAsync` ends. So the transport decides on which thread the methods of a service start, except with `JsonRpcOptions.Context`.

**Attachments:** `MaxAttachments` tells how many one message can carry. `SendAsync` copies them before it returns, or takes a hold of their handles. `MaxAttachments` of a contract counts for each call and each answer, but a [group](connections.md#groups) has those of all its calls in one message.

### Objects

[Objects](connections.md#objects) need a connection of their own. When the transport carries attachments, two functions in the `JsonRpcOptions` are enough:

- **`CreateObjectPair`**, on the side of the service, makes a connection, for example a pair of connected sockets. It returns a transport for the first one, and the second one as an attachment.
- **`OpenObject`**, on the side of the caller, gets the attachment that has arrived, and returns a transport that owns it.

They run on different threads. `CreateObjectPair` runs on [`Context`](connections.md#threads) when there is one, as the methods of the service. `OpenObject` runs on the thread that reads the message, which can be any thread. So a transport that belongs to one thread has to go there by itself. `OpenObject` must not wait for that, because the connection reads no other message meanwhile.

When the attachment is disposed and nobody has opened it, `ReceiveAsync` of the first transport must return `null`. A pair of sockets does this by itself, as soon as no process has the second one open any more. That is how the service learns that nobody wants the object.
