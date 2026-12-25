# Contract files

The generator writes a description of each contract: an [OpenRPC 1.4](https://spec.open-rpc.org/) document in JSON, with a JSON Schema (draft 7) for each type. The [descriptions](#descriptions) come from the XML comments on the interface and its types.

You can do three things with it:

- [Publish it](#publish-a-contract), so that the build finds changes that break existing clients.
- [Get it from a running service](#rpcdiscover).
- [Call a contract](#call-without-the-interface) for which you have no interface.

For JSON files such as application settings, see [Schemas of records](schemas.md).

## Publish a contract

```sh
dotnet build -p:UpdateContracts=true
```

This writes `contracts/sample.clock.openrpc.json` into the project. **Commit this file.** From then on, the contract is published, and each build compares the interface with the file. Before that, nothing is compared, and you can change everything.

The command publishes the contracts and the [schemas](schemas.md) of the project that is built, and not those of the projects that it references. For a solution, it publishes those of all its projects.

### Change a published contract

A published version only grows. A client works with each service that has the same major version and an equal or higher minor version. For example, after you have added a method:

```text
contracts/sample.clock.openrpc.json(1): error JRPC102: 'sample.clock' is published as 1.0 and has changed since: the method 'sample.clock/setTime' is new. Set Minor = 1 in the attribute of the contract.
```

1. Set `Minor = 1` in `[JsonRpcContract]`. Further additions need nothing more until the next publication.
2. When you release, build with `-p:UpdateContracts=true` again, and commit the file.

A change that breaks clients needs a [new major version](contracts.md#versions). It is a second interface with a file of its own (`sample.clock.v2.openrpc.json`). Keep the first one as long as somebody uses it.

> [!TIP]
> Was a contract published too early, and no program uses it yet? Delete its file, and build with `-p:UpdateContracts=true`. An update never writes over a file that has an error.

### Errors of the build

| Code | Problem | What to do |
| :--- | :--- | :--- |
| `JRPC101` | The change breaks programs, or the project has no such contract any more | Undo it, or add a new major version. When the contract is no longer offered, delete its file. |
| `JRPC102` | The change is compatible, but `Minor` is not higher. Or `Minor` is lower than in the file. | Set `Minor` to the number in the message |
| `JRPC103` | The file is not a description of this contract | Restore it, or delete it and publish again |

### Which changes are compatible

It depends on the direction. A service refuses members that it does not know. A client ignores them, but cannot read an enum value that it does not know.

| Change | In a request | In an answer |
| :--- | :--- | :--- |
| New member, optional | Compatible | Compatible |
| New member, required | Breaks | Compatible |
| Member removed or renamed | Breaks | Breaks |
| Member becomes required | Breaks | No change |
| Another type, also a larger number (`int` to `long`) | Breaks | Breaks |
| Can be null now | Compatible | Breaks |
| Cannot be null any more | Breaks | Compatible |
| New enum value or derived type | Compatible | Breaks |
| Enum value or derived type removed | Breaks | Compatible |

A type that is used in both directions must follow both columns.

| Change of a method | Result |
| :--- | :--- |
| New method | Compatible |
| Method removed or renamed | Breaks |
| New parameter with a default value | Compatible |
| New parameter without one | Breaks |
| Parameter removed, renamed or moved | Breaks |
| New permission, or another one | Breaks, because the callers do not have it |
| Permission removed | Compatible |
| `[Idempotent]` added | Compatible |
| `[Idempotent]` removed | Breaks, because clients send the call again |
| `[Deadline]` added, changed or removed | Compatible |
| Between a call, a stream and `[OneWay]` | Breaks |
| `MaxAttachments` higher | Breaks when an answer of an existing method can now have more attachments than before, because an older client refuses it. This is so for a type with more of them than the old maximum, for a list of them, and for each stream with attachments. Otherwise compatible |
| `MaxAttachments` lower | Breaks |

The methods of an [object](contracts.md#objects) count as those of the contract. A new name of the object breaks clients, because all its methods have this name.

"Compatible" still needs a higher `Minor`. Changes of the documentation, or of the order of methods, members and enum values, need nothing. Neither does another C# type with the same JSON, such as `List<T>` or `ReadOnlyMemory<T>` instead of `T[]`. A new parameter must be the last one before the `CancellationToken`, otherwise it moves the others.

> [!NOTE]
> A new required member of an answer is compatible, but a *newer* client cannot read the answer of an *older* service that does not send it. Make it nullable when your clients are updated before your services.

### Settings

| Property of the project | Default | Meaning |
| :--- | :--- | :--- |
| `UpdateContracts` | `false` | Publishes contracts and schemas. Use it on the command line. |
| `JsonRpcContractsFolder` | `contracts` | The folder for published contracts and schemas. |

- The current files are in `obj/…/jsonrpc/`, even before publication.
- The build checks for removed contracts and schemas only when the folder is inside the project. Several projects may share an external folder.
- In a project with several target frameworks, a contract or schema only needs to exist in one of them. A build of a single framework skips the removal check.
- Published contracts and schemas are not copied to the output of web and worker projects. Set `CopyToOutputDirectory="Always"` on the `Content` items to change this, or use a folder in `wwwroot`.
- A project that references the library by its path, and not as a package, imports `buildTransitive/XenoAtom.JsonRpc.targets` itself, as [HelloRpc](../samples/HelloRpc/HelloRpc.csproj) does.

## In the program

```csharp
JsonRpcContractInfo info = JsonRpcContract<INotes>.Info;
Console.WriteLine($"{info.Name} {info.Version}.{info.Minor}"); // sample.notes 1.0
Console.WriteLine(info.Hash);                                  // sha256:…
Console.WriteLine(info.Description);                           // The document
```

Two sides with the same `Hash` have exactly the same contract. The text of the documentation does not count for it.

## The document

OpenRPC has no words for some things. They are in members that begin with `x-`:

| Member | Of | Meaning |
| :--- | :--- | :--- |
| `x-stream` | Method | A stream. The result is the schema of one value. |
| `x-one-way` | Method | A notification without an answer |
| `x-idempotent` | Method | `[Idempotent]` |
| `x-deadline-seconds` | Method | `[Deadline]` |
| `x-permission` | Method | The full `name` of the permission, and the other `arguments` of its attribute |
| `x-default` | Parameter | A default value that JSON cannot express, such as `NaN` |
| `x-max-attachments` | `info` | `MaxAttachments` |
| `x-attachment` | Schema | The value is an attachment |
| `x-object` | Schema or method | The name of an [object](messages.md#objects), such as `sample.library/book`. The value is this object, or the method is called on its connection. |
| `x-flags` | Schema | The names of an enum with `[Flags]` |
| `x-enum-descriptions` | Schema | The documentation of the values of an enum |
| `x-omitted` | Schema | The members that an answer leaves out for some values |

### Descriptions

Write a `<summary>` for each interface, method, type, property and enum value. Use `<param>` for method parameters other than the cancellation token and `<returns>` for a result. For a positional record, the generator looks for a property summary first, then a `<param>` on the record and finally one on the record that declares the property.

For types from another project or package, the build reads the XML file beside the assembly. Set this property in the project that defines the types:

```xml
<GenerateDocumentationFile>true</GenerateDocumentationFile>
```

`JRPC017` reports missing descriptions as information, not warnings: an IDE shows it, but `dotnet build` does not print it. It skips enums in `System` namespaces, such as `DayOfWeek`. To require descriptions, add this to the contract project:

```xml
<WarningsAsErrors>$(WarningsAsErrors);JRPC017</WarningsAsErrors>
```

## rpc.discover

Each connection that serves a contract also answers the method `rpc.discover`. It needs no permission. Its optional parameter `contract` is what the methods have before the slash, for example `sample.door.v2`.

Without the parameter, a connection with several contracts returns one document with the methods of all. The names of the schemas then begin with their contract (`sample.notes-Note`), and `x-contracts` has the `info` of each contract.

> [!IMPORTANT]
> The answer must fit into one message. For a description over 64 KiB, set a higher `MaxMessageBytes` **on both sides**. When only the service has the low limit, the call fails with `Exhausted`. When only the client has it, its connection ends. With several contracts, ask for one at a time.

## Call without the interface

`JsonRpcDynamicClient` calls a contract that is only known by its description. Parameters and results are JSON. Here, `client` is the `JsonRpcConnection` of the client:

```csharp
var dynamicClient = new JsonRpcDynamicClient(client);

var add = new JsonRpcDynamicMethod("sample.notes/add");
JsonElement id = await dynamicClient.CallAsync(add, JsonElement.Parse("""{"text":"Buy milk"}"""), default);
Console.WriteLine(id.GetInt32()); // 1

var get = new JsonRpcDynamicMethod("sample.notes/get") { IsIdempotent = true };
JsonElement note = await dynamicClient.CallAsync(get, JsonElement.Parse("""{"id":1}"""), default);
Console.WriteLine(note.GetProperty("text")); // Buy milk

var watchCount = new JsonRpcDynamicMethod("sample.notes/watchCount") { IsIdempotent = true };
await foreach (JsonElement count in dynamicClient.StreamAsync(watchCount, null, default))
{
    Console.WriteLine(count); // 1
    break;
}
```

The description tells how to call a method:

| In the description | In C# |
| :--- | :--- |
| `x-stream` | `StreamAsync` |
| `x-one-way` | `SendOneWayAsync` |
| Neither | `CallAsync` |
| `x-idempotent` | `IsIdempotent = true` |
| `x-deadline-seconds` | `Deadline = TimeSpan.FromSeconds(…)` |

> [!WARNING]
> `CallAsync` on a method with `x-stream` returns only the first answer, such as `{"token":1,"values":[1]}`. The stream stays open on the service until the connection ends, and counts for its `MaxStreams`. Use `StreamAsync`.

The rules of [Connections](connections.md) are the same as for a generated client. Attachments and [objects](connections.md#objects) are not possible: a call whose answer has one fails with `InternalError`, and it is disposed.
