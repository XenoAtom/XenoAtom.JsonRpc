# Connections

A `JsonRpcConnection` sends and receives the messages of one side. The other side has one too.

```csharp
var (one, two) = JsonRpcMemoryTransport.CreatePair();
await using var left = new JsonRpcConnection(one);
left.Serve<IWorker>(new Worker());
left.Start();

var listener = new Listener();
await using var right = new JsonRpcConnection(two);
right.Serve<IListener>(listener);
right.Start();

string result = await right.GetClient<IWorker>().WorkAsync(default);
```

`IWorker` and `IListener` are two contracts, and each side serves one of them. A method of a service finds its caller with `JsonRpcConnection.Current`, and can call it back:

```csharp
public async Task<string> WorkAsync(CancellationToken cancellationToken)
{
    // The caller also serves a contract, on the same connection
    IListener listener = JsonRpcConnection.Current!.GetClient<IListener>();
    await listener.ReportAsync(50, cancellationToken);
    return "done";
}
```

## Life of a connection

| Step | What happens |
| :--- | :--- |
| `new JsonRpcConnection(transport, options)` | Nothing is read yet. The connection owns the transport from now on. |
| `new JsonRpcConnection(connect, options)` | The same with a function that opens the transport. `Start` calls it, and calls wait [until it is done](#when-a-connection-ends). |
| `Serve<T>(service)` | Offers a contract. It is only possible before `Start`. Several connections can share one service, and the connection never disposes it. |
| `Start()` | Reads messages, and sends the calls that were made before |
| `GetClient<T>()` | Creates a client, at any time. Nobody checks that the other side serves the contract: when it does not, each call fails with `MethodNotFound`. |
| `CloseAsync()` or `DisposeAsync()` | Ends the connection, cancels the methods that run, and disposes the transport |

Two members tell about the end, whoever caused it:

- **`Closed`** is a token that is cancelled first, before any open call fails. A callback of it must not wait.
- **`Completion`** is a task that ends last, when no method of a service runs any more and all streams are disposed. It fails with a `JsonRpcException` when there is a reason.

`CloseAsync` does not wait for the methods of services. So a method can close its own connection. Answers and one-way calls that wait are still sent, for at most one second.

### Close with a reason

```csharp
await server.CloseAsync(new JsonRpcException(JsonRpcErrorCodes.WrongState, "The service is updated."));
```

The other side gets this reason: its `Completion`, its open calls and its later calls fail with this code and message. The code `Unavailable` is an exception. It counts as no reason, so the calls can go to [another connection](#when-a-connection-ends).

This also works before `Start`, to refuse a client:

```csharp
var refused = new JsonRpcConnection(one);
await refused.CloseAsync(new JsonRpcException(JsonRpcErrorCodes.Denied, "Too many clients."));
```

## Errors

A service reports an error with a `JsonRpcException`. The caller gets the same code and message:

```csharp
if (time < DateTimeOffset.UnixEpoch) throw new JsonRpcException(1, "The clock begins in 1970.");
```

```csharp
try
{
    await clock.SetTimeAsync(DateTimeOffset.MinValue, default);
}
catch (JsonRpcException exception)
{
    Console.WriteLine($"Error {exception.Code}: {exception.Message}");
}
```

Use codes from 1 for the errors of your contract, or one of `JsonRpcErrorCodes`:

| Name | Code | Meaning |
| :--- | ---: | :--- |
| `ParseError` | -32700 | The message is not JSON |
| `InvalidRequest` | -32600 | The message is JSON, but not a valid call |
| `MethodNotFound` | -32601 | The other side does not serve the method |
| `InvalidParams` | -32602 | A parameter is missing, unknown or has a wrong value |
| `InternalError` | -32603 | The service failed in an unexpected way, or the answer cannot be read |
| `UnknownStream` | -32001 | The stream does not exist, or it has ended |
| `Denied` | -32010 | The caller does not have the `Permission` |
| `Unavailable` | -32011 | The connection has ended |
| `DeadlineExceeded` | -32012 | The call took longer than its deadline |
| `Exhausted` | -32013 | A [limit](#limits) was reached |
| `NotFound` | -32014 | Something that the caller named does not exist. Only your service throws it. |
| `WrongState` | -32015 | The call is not possible now. Your service throws it. So does a [group](#groups) with a mistake, and a call that returns an [object](#objects) without `OpenObject`. |
| `Cancelled` | -32800 | The service ended the call as cancelled |

Errors come through the task of the call, also when the call was never sent. Only an argument that cannot be written, such as null or an enum value that does not exist, throws at once.

After `Unavailable` and `DeadlineExceeded`, look at `MayHaveRun`. When it is `false`, the method has certainly not run, and it is safe to call it again.

### Unexpected exceptions

Any other exception of a service stays there, because its text can contain secrets. The caller gets `InternalError` with a random `Reference`. `OnFailure` gets the same reference and the exception, so you can find it in the log:

```csharp
var serviceOptions = new JsonRpcOptions
{
    OnFailure = failure => log.Add($"{failure.Reference} {failure.Method} {failure.Exception}"),
};
```

Set `OnFailure` in each service. Nothing else reports these exceptions, and it is also told about errors that no caller can get, such as those of `[OneWay]` methods.

> [!NOTE]
> A `JsonRpcException` that a service gets from *another* service counts as unexpected. When a method lets it escape, its caller gets `InternalError`. Otherwise the caller would read "Denied" about a permission that it never asked for. Catch the exception and throw a new one to pass an error on.

## Deadlines and cancellation

Each call has a deadline. It is 10 seconds, or `JsonRpcOptions.Deadline`, or that of `[Deadline]` on the method. `Timeout.InfiniteTimeSpan` in the options means none. The side of the caller measures it. After it, the call fails with `DeadlineExceeded`.

When the `CancellationToken` of a call is cancelled, its task ends at once with an `OperationCanceledException`.

In both cases the service is told, and the token of its method is cancelled. The method can still run for a while, and counts for `MaxCalls` until it ends.

## When a connection ends

A client asks an `IJsonRpcConnectionProvider` for the connection of each call. `JsonRpcConnection` is a provider that always returns itself. With one of your own, a client goes on after the other side has started again. This one works with every transport:

```csharp
public sealed class ReconnectingProvider(Func<CancellationToken, ValueTask<IJsonRpcTransport>> open, JsonRpcOptions? options = null) : IJsonRpcConnectionProvider, IAsyncDisposable
{
    private readonly Lock _gate = new();
    private JsonRpcConnection? _connection;
    private bool _isDisposed;

    public JsonRpcConnection GetConnection()
    {
        lock (_gate)
        {
            if (_isDisposed) throw new JsonRpcException(JsonRpcErrorCodes.Unavailable, "The provider is disposed.");
            if (_connection is null || _connection.Closed.IsCancellationRequested)
            {
                _connection = new JsonRpcConnection(ConnectAsync, options);
                _connection.Start();
            }
            return _connection;
        }
    }

    public async ValueTask DisposeAsync()
    {
        JsonRpcConnection? connection;
        lock (_gate)
        {
            _isDisposed = true;
            connection = _connection;
        }
        if (connection is not null) await connection.DisposeAsync();
    }

    private async ValueTask<IJsonRpcTransport> ConnectAsync(CancellationToken cancellationToken)
    {
        var delay = TimeSpan.FromMilliseconds(100);
        while (true)
        {
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attempt.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                return await open(attempt.Token);
            }
            catch (Exception exception) when (exception is not JsonRpcException && !cancellationToken.IsCancellationRequested)
            {
                // Write the exception to your log
            }

            await Task.Delay(delay, cancellationToken);
            if (delay < TimeSpan.FromSeconds(3)) delay *= 2;
        }
    }
}
```

It gets a function that opens the transport once, for example a WebSocket:

```csharp
await using var provider = new ReconnectingProvider(async cancellationToken =>
{
    var webSocket = new ClientWebSocket();
    await webSocket.ConnectAsync(address, cancellationToken);
    return new JsonRpcWebSocketTransport(webSocket);
});
INotes notes = JsonRpcContract<INotes>.Info.CreateClient(provider);
```

- **`GetConnection` returns at once**, as every provider must. The connection opens its transport itself. Calls wait for it meanwhile, each with its own deadline.
- **The loop tries again for ever**, and waits a little longer after each attempt. The longest wait is shorter than the deadline of 10 seconds, so a call finds a service that has just started again. When there is none, the call fails with `DeadlineExceeded`, and `MayHaveRun` is `false`.
- **To give up**, let the exception leave the loop. The calls that wait then fail with `Unavailable`, and this exception is inside of theirs. The next call starts again.
- **When a new attempt cannot help**, for example after a wrong password, throw a `JsonRpcException` in the function. With another code than `Unavailable`, all calls that wait fail with this code and message.

What happens with the calls that are open when the connection ends:

| The call | Without `[Idempotent]` | With `[Idempotent]` |
| :--- | :--- | :--- |
| Has certainly not run | Goes to the next connection | Goes to the next connection |
| May have run | Fails with `Unavailable`, `MayHaveRun` is `true` | Is sent once more, on the next connection |

- A call changes its connection at most once, and its deadline goes on.
- When the provider has no other connection, the call fails with `Unavailable`.
- When the other side has closed with a [reason](#close-with-a-reason), the calls fail with it and are not sent again.
- When sending fails, the connection still reads for up to one second. The last answers and the reason of the other side are often still on their way.

For streams, see [below](#streams-and-reconnection).

## Permissions

A method with `[JsonRpcPermission("write")]` in the contract `sample.notes` needs the permission `sample.notes/write`. `Authorize` decides whether the other side has it. `State` is an object of your own, for example who the other side is:

```csharp
var options = new JsonRpcOptions
{
    State = new User("Ada", CanWrite: false),
    Authorize = request => request.Connection.State is User { CanWrite: true },
};
```

> [!WARNING]
> Without `Authorize`, every call is allowed.

- It is asked before the parameters are read. A call that is refused fails with `Denied`, and its `Permission` names what is missing.
- It is not asked for methods without a permission, and not for `rpc.discover`.
- It must answer fast, because no other message is read meanwhile. An exception refuses the call.
- `request.Permission` is the full name. It is [the same in all versions](contracts.md#versions) of a contract.

In a method of a service, `JsonRpcConnection.Current!.State` is the same object.

## Streams

A method that returns `IAsyncEnumerable<T>` is a stream. The service writes it with `yield return`, and the client reads it with `await foreach`:

```csharp
await foreach (var state in clock.WatchStateAsync(default))
{
    Console.WriteLine(state.Now.Second);
    if (++count == 3) break; // This also stops the stream of the service
}
```

- **The client asks for the values.** A client that reads slowly makes the service wait, and nothing piles up.
- One answer has the values that are there at once, up to 64 values or 32 KiB. The service is therefore a little ahead of the client.
- Each enumeration is a call of its own. It is sent when the first value is asked for.
- The deadline counts only until the first answer. After that, a stream can be quiet for ever.
- An error comes after the values before it, and ends the stream.
- To stop a stream, leave the loop or cancel the token. This cancels the token of the service and disposes its enumerator.

### Streams and reconnection

Without `[Idempotent]`, a stream whose connection ends fails with `Unavailable`. With it, the enumeration goes on with the next connection: the method is called again, and the loop sees no exception. So such a stream must begin with the current state, and not with the next change:

```csharp
public async IAsyncEnumerable<int> WatchCountAsync([EnumeratorCancellation] CancellationToken cancellationToken)
{
    while (true)
    {
        Task changed;
        int count;
        lock (_notes)
        {
            changed = _changed.Task;
            count = _notes.Count;
        }

        yield return count;
        await changed.WaitAsync(cancellationToken);
    }
}
```

> [!IMPORTANT]
> Give a value at the start of each `[Idempotent]` stream. The stream can change its connection only once until the next value arrives. One that gives no value at its start fails with `Unavailable` when a second connection ends.

## Objects

A method can return an [object](contracts.md#objects) that stays in the service. Each one has a connection of its own, and the service returns a new instance for each call:

```csharp
public sealed class Library : ILibrary
{
    public Task<IBook> OpenAsync(string title, CancellationToken cancellationToken) => Task.FromResult<IBook>(new Book(title));
}

public sealed class Book(string title) : IBook
{
    private int _bookmark;

    public Task<string> ReadPageAsync(int number, CancellationToken cancellationToken) => Task.FromResult($"Page {number} of {title}");

    public Task SetBookmarkAsync(int page, CancellationToken cancellationToken)
    {
        _bookmark = page;
        return Task.CompletedTask;
    }

    // Called once, when nobody uses the book any more
    public ValueTask DisposeAsync()
    {
        Console.WriteLine($"Closed at page {_bookmark}");
        return default;
    }
}
```

Each side needs a setting for it:

```csharp
var (one, two) = JsonRpcMemoryTransport.CreatePair(1, static attachment => attachment);

await using var server = new JsonRpcConnection(one, new JsonRpcOptions
{
    CreateObjectPair = JsonRpcMemoryTransport.CreateObjectPair,
});
server.Serve<ILibrary>(new Library());
server.Start();

await using var connection = new JsonRpcConnection(two, new JsonRpcOptions { OpenObject = JsonRpcMemoryTransport.OpenObject });
connection.Start();
ILibrary library = connection.GetClient<ILibrary>();
```

- **`CreateObjectPair`** makes a new connection: a transport for this side, and its other end, which leaves as an attachment of the answer. Without it, the method does not exist for the caller, and the call fails with `MethodNotFound`.
- **`OpenObject`** makes a transport of the end that arrives. Without it, the call fails with `WrongState` and is not sent.
- **The transport between both sides must carry attachments.** The WebSocket and the stream transport cannot. [Your own transport](transports.md#objects) can use a pair of sockets.

### The end of an object

The library calls `DisposeAsync` of the instance exactly once, after its last method has ended. This happens:

- when the caller has disposed its client, or its process has ended,
- when the connection that created the object ends, with the same reason,
- when a method of the object closes its connection with `JsonRpcConnection.Current!.CloseAsync(reason)`,
- when nobody gets the object, because the call was cancelled or the answer could not be sent.

`DisposeAsync` of the client does not wait for the one of the instance. After the end, all calls of this client fail with `Unavailable`, or with the reason. They never go to another connection. So after a service has started again, ask it for a new object.

### The connection of an object

- **It has the options of the connection that created it,** also `State`, `Authorize` and `Context`. The limits count for each connection alone, only `MaxObjects` counts for all together.
- **It is not in order with the others:** a call to the library can overtake an earlier one to the book. When the order matters, wait for the first call.
- **In a method of the object,** `JsonRpcConnection.Current` is this connection.

## Groups

A group sends several calls in one message:

```csharp
Task set;
Task<ClockState> get;
using (JsonRpcGroup.Begin())
{
    set = clock.SetTimeAsync(new DateTimeOffset(2026, 12, 22, 18, 0, 0, TimeSpan.Zero), default);
    get = clock.GetStateAsync(default);
}
await set;
Console.WriteLine($"State: {await get}");
```

The calls leave at the end of the block. The service starts them in their order.

- **Await the tasks after the block.** An `await` inside would wait for calls that are not sent yet. It does not compile, or `Dispose` throws and the calls fail with `WrongState`.
- **A group is not a transaction.** When the third call fails, the first two have happened. Each call has its own permission check, result or error.
- A group takes the calls that this code makes on this thread, for all connections. There is one message for each connection.
- A call that does not fit into the message fails when it is made, and the others are sent.
- A stream can be opened in a group. Its next values are never part of one.
- A group inside of another one joins it.

> [!WARNING]
> The answers of a group come together. A slow call holds back the answers of all others, also beyond their deadlines: these calls then fail with `DeadlineExceeded` although they have run. Put only calls together that end soon.

## Threads

A connection has no thread of its own. Calls can be made from any thread.

**Methods of a service** start in the order in which the calls arrive, and can overlap at an `await`. They start on the thread where the transport received the message. With `JsonRpcOptions.Context`, they start on this `SynchronizationContext` instead, for example that of an event loop. Results and values of streams are also written there, directly after the method has ended. So a method can return an object that the service changes later on the same context. The context must work until `Completion` has ended.

> [!NOTE]
> The memory transport delivers a message on the thread of its sender. Without a `Context`, a service then runs on the thread of the caller, and also in the `SynchronizationContext` of the caller.

**Code after a call** goes on as usual:

| The call is made | The code after `await` runs |
| :--- | :--- |
| In a `SynchronizationContext`, for example of a user interface | There, with one post |
| Elsewhere | On the thread pool |

A `ContinueWith` with `ExecuteSynchronously` on a call that was made in a `SynchronizationContext` runs where the call ends. This can be the thread that reads the messages, so it must not wait there.

## Tracing

When a call is made inside of an `Activity`, the other side learns its id. The service gets an activity for each call, with the name of the method and this parent. It comes from the source `XenoAtom.JsonRpc`, and only when somebody listens to it. With OpenTelemetry, add the source with `AddSource("XenoAtom.JsonRpc")`.

`IsTracingEnabled = false` turns both off. The first use of `Activity` in a process takes about 0.2 ms with NativeAOT and 5 ms without, which a program that must start fast can save.

## Limits

These are properties of `JsonRpcOptions`. The options cannot change after they are created, and several connections can share them.

| Limit | Default | When it is reached |
| :--- | ---: | :--- |
| `Deadline` | 10 s | The call fails with `DeadlineExceeded` |
| `MaxMessageBytes` | 64 KiB | A call or a result that is larger fails with `Exhausted`. A larger message from the other side ends the connection. |
| `MaxQueuedBytes` | 1 MiB | For calls that wait to be sent: a new one fails with `Exhausted`. Each counts with the length of its message. For answers: no message is read until the other side has read so many of them that half is left. Each counts with all the memory that it holds, which is 168 bytes for a text of 40 bytes. When this takes longer than `Deadline`, the connection ends with `Exhausted`. Answers that wait for the slowest call of their [group](#groups) count too, but do not stop the reading: above the limit, they leave without it. |
| `MaxCalls` | 256 | In each direction. Further calls fail with `Exhausted`. |
| `MaxStreams` | 64 | How many streams the other side can have open. Further ones fail with `Exhausted`. |
| `MaxObjects` | 64 | How many [objects](#objects) the services of a connection can have, with those that objects return. An object counts until its `DisposeAsync` has ended. Further calls fail with `Exhausted`. |
| `MaxGroupCalls` | 64 | A call that does not fit into the group fails with `Exhausted` |
| `MaxDepth` | 32 | How deep objects and arrays can be nested. A deeper message fails with `InvalidRequest`. |

> [!IMPORTANT]
> Use the same `MaxMessageBytes` on both sides. A call that is too large for its own side fails alone. One that is too large only for the other side ends the connection, with all its calls.

`TimeProvider` is the clock for the deadlines. A test can replace it.
