# Messages

This page is for the other side in another language. In C#, you do not need it.

The messages are [JSON-RPC 2.0](https://www.jsonrpc.org/specification) in UTF-8. The examples use the contract of [Contracts](contracts.md). `-->` goes to the service, and `<--` comes from it. How messages are separated is a matter of the [transport](transports.md).

Each side can call the other one, so both send and receive all of these messages.

## Calls

```text
--> {"jsonrpc":"2.0","id":1,"method":"sample.notes/get","params":{"id":1}}
<-- {"jsonrpc":"2.0","id":1,"result":{"id":1,"text":"Buy milk","priority":"High","due":null}}
```

| Member | Rule |
| :--- | :--- |
| `jsonrpc` | Always `"2.0"` |
| `id` | An integer or a string of up to 128 characters. It must not be that of another open call. Use increasing numbers from 1, see [Closing](#closing). |
| `method` | The name of the contract, `/`, and the name of the method. From version 2 on, the contract has its version: `sample.door.v2/open`. |
| `params` | An object with the names of the parameters, or an array with their positions. It can be left out when there are none. |
| `traceparent`, `tracestate` | Optional, as in [W3C Trace Context](https://www.w3.org/TR/trace-context/) |

The members can come in any order. The same call with positions, where the last parameters can be left out when they are optional:

```text
--> {"jsonrpc":"2.0","id":2,"method":"sample.notes/add","params":["Call Ada","Low"]}
<-- {"jsonrpc":"2.0","id":2,"result":2}
--> {"jsonrpc":"2.0","id":3,"method":"sample.notes/add","params":["Water the plants"]}
<-- {"jsonrpc":"2.0","id":3,"result":3}
```

A method without a result answers `"result":null`.

A call without an `id` is a notification and gets no answer, also when it fails. Methods with `[OneWay]` are called like this:

```text
--> {"jsonrpc":"2.0","method":"sample.notes/reportRead","params":{"id":1}}
```

### Unknown members

- **In a request, an unknown parameter or member is an error**, so a request is never half understood.
- **In an answer, ignore members that you do not know.** A newer service can send more.

## Errors

```text
--> {"jsonrpc":"2.0","id":1,"method":"sample.notes/get","params":{"id":9}}
<-- {"jsonrpc":"2.0","id":1,"error":{"code":-32014,"message":"There is no note 9."}}
```

[Connections](connections.md#errors) has the list of the codes. Two of them have a member `data`:

```text
--> {"jsonrpc":"2.0","id":1,"method":"sample.notes/add","params":{"text":"Call Ada"}}
<-- {"jsonrpc":"2.0","id":1,"error":{"code":-32010,"message":"Denied","data":{"permission":"sample.notes/write"}}}
```

An internal error has the reference for the log of the service instead: `"data":{"reference":"5f0c2f6d9b1e4a73"}`.

The `id` is `null` when the message is not a valid call, or when its id is still in use. A message that is not JSON ends the connection:

```text
--> {"jsonrpc":
<-- {"jsonrpc":"2.0","id":null,"error":{"code":-32700,"message":"The message is not JSON"}}
<-- {"jsonrpc":"2.0","method":"$/closed","params":{"code":-32700,"message":"The message is not JSON","last":0}}
```

## Cancellation

`$/cancelRequest` cancels a call by its id. The call still gets exactly one answer. It is the error -32800, or the result when that was faster. Here, the call that waits for the next value of a [stream](#streams) is cancelled:

```text
--> {"jsonrpc":"2.0","id":1,"method":"sample.notes/watchCount"}
<-- {"jsonrpc":"2.0","id":1,"result":{"token":1,"values":[1]}}
--> {"jsonrpc":"2.0","id":2,"method":"$/enumerator/next","params":{"token":1}}
--> {"jsonrpc":"2.0","method":"$/cancelRequest","params":{"id":2}}
<-- {"jsonrpc":"2.0","id":2,"error":{"code":-32800,"message":"Cancelled"}}
```

The service does not know the deadline of a call. A caller that no longer waits sends `$/cancelRequest`.

## Streams

The first answer has a `token` and the values that are there at once. With the token, the client asks for more. The service answers when there is a value:

```text
--> {"jsonrpc":"2.0","id":1,"method":"sample.notes/watchCount"}
<-- {"jsonrpc":"2.0","id":1,"result":{"token":1,"values":[1]}}
--> {"jsonrpc":"2.0","id":2,"method":"$/enumerator/next","params":{"token":1}}
<-- {"jsonrpc":"2.0","id":2,"result":{"values":[2],"finished":false}}
--> {"jsonrpc":"2.0","method":"$/enumerator/abort","params":{"token":1}}
```

- **The end:** a first answer without `token` has all values of the stream. Later, `"finished":true` marks the last answer, which can have values too.
- **No values:** the first answer can have an empty list. An answer to `$/enumerator/next` has at least one value, unless it is the last one.
- **An error** as the answer to `$/enumerator/next` ends the stream. So does cancelling that call.
- **One at a time:** send the next `$/enumerator/next` after the answer to the previous one.
- **Stop:** send `$/enumerator/abort` when you do not want the rest. Otherwise the stream stays open until the connection ends.

[StreamJsonRpc](https://github.com/microsoft/vs-streamjsonrpc) uses the same messages for cancellation and streams.

## Groups

A group is an array of calls, a *batch* in JSON-RPC. The answers come together when all calls have ended, in the order in which they ended:

```text
--> [{"jsonrpc":"2.0","id":1,"method":"sample.notes/add","params":["Call Ada"]},{"jsonrpc":"2.0","id":2,"method":"sample.notes/get","params":[1]}]
<-- [{"jsonrpc":"2.0","id":1,"result":2},{"jsonrpc":"2.0","id":2,"result":{"id":1,"text":"Buy milk","priority":"High","due":null}}]
```

Find an answer by its `id`, and not by its position. Answers that do not fit into one message come in several, also when too many of them wait for slow calls, and a message with one answer can come without the array.

## Attachments

What the JSON of an attachment looks like is a matter of its [converter](contracts.md#attachments). Usually it has the position of the attachment in the list that the transport carries beside the message, from 0 on.

In a group, each call or answer with attachments has their number in the member `attachments`. The positions begin at 0 in each of them. The first part takes the first ones of the list, and so on. Outside of a group, this member is not allowed.

## Objects

When a method returns an [object](contracts.md#objects), the result has the position of an attachment. This attachment is the other end of a new connection:

```text
--> {"jsonrpc":"2.0","id":1,"method":"sample.library/open","params":{"title":"Momo"}}
<-- {"jsonrpc":"2.0","id":1,"result":{"$object":0}}
```

The methods of the object are called on the new connection. Between `/` and the name of the method, they have the name of the object and a point:

```text
--> {"jsonrpc":"2.0","id":1,"method":"sample.library/book.readPage","params":{"number":5}}
<-- {"jsonrpc":"2.0","id":1,"result":"Page 5 of Momo"}
```

Everything on this page is also true for this connection, and its ids begin anew. Close it to end the object. When you do not want the object, dispose the attachment.

## Closing

A side that closes the connection first sends `$/closed`:

```text
--> {"jsonrpc":"2.0","id":1,"method":"sample.notes/get","params":{"id":1}}
<-- {"jsonrpc":"2.0","id":1,"result":{"id":1,"text":"Buy milk","priority":"High","due":null}}
<-- {"jsonrpc":"2.0","method":"$/closed","params":{"last":1}}
```

- `last` is the highest numeric id of a call that this side has started, or 0. Calls with a higher id have not run, and can be sent again on another connection.
- With a [reason](connections.md#close-with-a-reason), there are also `code`, `message` and `data`, as in an error. Then your open calls have ended with this error.

A side that does not send `$/closed` before it ends the connection is no problem. The other one then assumes that all open calls may have run.

Ignore other notifications whose name begins with `$/` and that you do not know.

## Values

| C# | JSON |
| :--- | :--- |
| `bool` | `true`, `false` |
| Integers, also `long` and `ulong` | A number without a fraction. JavaScript rounds numbers above $2^{53}$. |
| `float`, `double`, `decimal` | A number |
| `string` | A string |
| `Guid` | `"0f8fad5b-d9cb-469f-a165-70867728950e"` |
| `DateTimeOffset` | `"2026-12-24T18:00:00+00:00"` |
| `DateTime` | The same, with `Z`, an offset or nothing at the end, depending on its `Kind` |
| `TimeSpan` | `"1.02:03:04.5000000"`: days, hours, minutes, seconds. Days and fractions can be missing. |
| `byte[]`, `ReadOnlyMemory<byte>` | A string in Base64 |
| Enum | Its name: `"High"`. When it is read, upper and lower case do not matter. A number is an error. |
| Enum with `[Flags]` | The names with `, ` between them: `"Read, Write"`. No flag is the name of the value 0, or the number `0` when there is no such name. |
| List, array, or `ReadOnlyMemory<T>` | An array |
| Dictionary | An object |
| Class, record or struct | An object with the members in camelCase |
| Derived type | An object that also has `$type`, or the member that the contract names. It can be at any position. |
| `null` | `null` |

Names of members and parameters must match exactly, also in upper and lower case. A member that is there twice is an error. Numbers in quotes are an error.

The [description](contract-files.md) of a contract has a JSON Schema for each of its types.
