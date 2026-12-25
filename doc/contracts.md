# Contracts

A contract is a C# interface. The source generator writes its client, its service side and its [description](contract-files.md).

```csharp
/// <summary>Keeps notes.</summary>
[JsonRpcContract("sample.notes", 1, Json = typeof(NotesJson))]
public interface INotes
{
    /// <summary>Gets a note.</summary>
    /// <param name="id">The number of the note.</param>
    [Idempotent]
    Task<Note> GetAsync(int id, CancellationToken cancellationToken);

    /// <summary>Adds a note.</summary>
    /// <returns>Its number.</returns>
    [JsonRpcPermission("write")]
    Task<int> AddAsync(string text, Priority priority = Priority.Normal, CancellationToken cancellationToken = default);

    /// <summary>Adds many notes.</summary>
    [JsonRpcPermission("write"), Deadline(60)]
    Task ImportAsync(IReadOnlyList<Note> notes, CancellationToken cancellationToken);

    /// <summary>Tells that somebody has read a note.</summary>
    [OneWay]
    Task ReportReadAsync(int id, CancellationToken cancellationToken);

    /// <summary>Gets the number of notes, then each change of it.</summary>
    [Idempotent]
    IAsyncEnumerable<int> WatchCountAsync(CancellationToken cancellationToken);
}

/// <summary>A note.</summary>
public sealed record Note(int Id, string Text, Priority Priority, DateTimeOffset? Due = null);

public enum Priority
{
    Low,
    Normal,
    High,
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(Note))]
[JsonSerializable(typeof(Priority))]
[JsonSerializable(typeof(IReadOnlyList<Note>))]
public sealed partial class NotesJson : JsonSerializerContext;
```

## Projects and the generator

**Reference the package `XenoAtom.JsonRpc` in each project that contains a contract.** A project that only uses the contracts of another project needs no generator, because the generated code is in the assembly of the contract.

> [!WARNING]
> Do not rely on another project to bring the generator. NuGet treats generators as private to the project that references the package, unless that project says `PrivateAssets="none"`:
>
> ```xml
> <PackageReference Include="XenoAtom.JsonRpc" Version="…" PrivateAssets="none" />
> ```
>
> The SDKs of .NET 10 and 11 pass the generator on without this setting too, but NuGet does not promise it. Where the generator is missing, the project compiles, and the first use of its contract throws an `InvalidOperationException` that says that the interface has no generated code.

## The interface

- It is `public` or `internal`, as are the types around it. It is not generic and has no base interface.
- It has only methods. A property or an event is an error.
- A method returns `Task`, `Task<T>`, `ValueTask`, `ValueTask<T>`, or `IAsyncEnumerable<T>` for a [stream](connections.md#streams). The result can be data, or an [object](#objects) that stays in the service.
- The last parameter is a `CancellationToken`. Before it, there are at most 32 others, without `ref`, `out` or `in`.
- A parameter with a default value is optional. C# then asks for a default value of the `CancellationToken` too, as in `AddAsync` above.
- Two methods cannot have the same name, also with other parameters.

## Attributes

| Attribute | On | Meaning |
| :--- | :--- | :--- |
| `[JsonRpcContract(name, version)]` | Interface | Makes it a contract |
| `[JsonRpcPermission(name)]` | Method | The caller needs this [permission](connections.md#permissions) |
| `[Deadline(seconds)]` | Method | How long a call can take, instead of the [default of the connection](connections.md#deadlines-and-cancellation) |
| `[OneWay]` | Method | A notification. There is no answer, so the caller never learns of an error. The task ends when the message is sent. The method returns `Task` or `ValueTask`. |
| `[Idempotent]` | Method | Calling it twice does the same as calling it once. So the call can be [sent again](connections.md#when-a-connection-ends) when its connection has ended. |
| `[JsonRpcObject]` | Interface | A method can return it as an [object](#objects) with a connection of its own |
| `[JsonRpcAttachment(type, converter)]` | Assembly | Makes a type an [attachment](#attachments) |

`[JsonRpcContract]` has these properties:

| Property | Default | Meaning |
| :--- | :--- | :--- |
| `Json` | none | The `JsonSerializerContext` with the types of the contract |
| `Minor` | 0 | The minor version, see [Contract files](contract-files.md) |
| `MaxAttachments` | 0 | How many attachments one call or one answer can carry |

### Names

The name of a contract, a method or a permission has 1 to 128 of the characters `a-z`, `A-Z`, `0-9`, `_`, `-` and `.`, and does not begin with `.` or `-`.

The other side sees the method without `Async`, in camelCase, after the name of the contract: `AddAsync` is `sample.notes/add`. Parameters keep their C# names, and members of objects are written in camelCase.

### Attributes of your own

You can derive from `[JsonRpcContract]`, `[JsonRpcPermission]` and `[JsonRpcObject]`:

```csharp
[AttributeUsage(AttributeTargets.Interface)]
public sealed class AcmeContractAttribute(string name, int version) : JsonRpcContractAttribute(name, version);

[AttributeUsage(AttributeTargets.Method)]
public sealed class AcmePermissionAttribute(string name, string reason) : JsonRpcPermissionAttribute(name)
{
    public string Reason { get; } = reason;
}
```

The generator does not run your constructor. It takes the arguments of the parameters that are called `name` and `version`. So these names are needed, and each constructor passes both on unchanged: `"acme." + name` is an error. A constructor cannot set `Json`, `Minor` or `MaxAttachments` either. The other arguments of a permission are copied into the description of the contract.

## Types

| Allowed | Notes |
| :--- | :--- |
| `bool`, `string`, `Guid`, `DateTime`, `DateTimeOffset`, `TimeSpan`, `byte[]`, `ReadOnlyMemory<byte>` | |
| `byte`, `sbyte`, `short`, `ushort`, `int`, `uint`, `long`, `ulong`, `float`, `double`, `decimal` | `NaN` and infinity cannot be sent |
| Enums, also with `[Flags]` | Sent as text. Only values that the enum has can be sent. |
| Arrays with one dimension, `ReadOnlyMemory<T>`, `List<T>`, `IReadOnlyList<T>`, `IEnumerable<T>` | See [Slices of arrays](#slices-of-arrays) |
| `Dictionary<string, T>`, `IReadOnlyDictionary<string, T>` | The key is always `string` |
| Classes, records and structs of your own | Not generic, and not a collection |
| Abstract classes and interfaces with `[JsonDerivedType]` | See [Derived types](#derived-types) |
| `T?` of all of these | |
| [Attachments](#attachments) | Only with `MaxAttachments` |
| [Objects](#objects) | Only as the result of a method, and with `MaxAttachments` |

Not possible are `object`, tuples, unions, other types of .NET, other generic types, and a type that contains itself. Use `ReadOnlyMemory<T>` instead of `Memory<T>`, `Span<T>` and `ReadOnlySpan<T>`. [Messages](messages.md#values) shows the JSON of each type.

### The JSON context

The types in the first two rows need no context. A contract that uses only these leaves `Json` out.

For all others, the context needs a `[JsonSerializable]` for each type that is a parameter, a result or a value of a stream. The types inside of them are found by themselves. When a line is missing, the build says which one:

```text
error JRPC007: The contract 'sample.clock' uses the type 'ClockState': add [JsonSerializable(typeof(ClockState))] to 'ClockJson'
```

The context uses `JsonKnownNamingPolicy.CamelCase`, and `UseStringEnumConverter = true` when there are enums. Other settings that change the JSON are the error `JRPC008`.

### Classes and records

- A property needs a public getter, and a public `set` or `init`, or a parameter of the constructor with the same name and type.
- The type needs a public constructor without parameters, only one public constructor, or one with `[JsonConstructor]`.
- Fields and properties that are not public are not sent.
- `[JsonPropertyName]`, `[JsonIgnore]`, `[JsonRequired]`, `[JsonPropertyOrder]`, `[JsonConstructor]` and `[JsonStringEnumMemberName]` are possible. Other attributes that change the JSON are the error `JRPC005`, because the description of the contract would not show the change.

### Members that can be left out

A member is required when it is `required`, has a `[JsonRequired]`, or is a parameter of the constructor without a default value. All others can be missing in a message. This matters when the other side is older, or written in another language.

```csharp
public enum Color
{
    Red = 1,
    Green = 2,
}

public sealed class Pen
{
    public Color Color { get; set; }                 // Missing: (Color)0, which is no color

    public Color? Border { get; set; }               // Missing: null

    public required Color Fill { get; set; }         // Missing: the call fails with InvalidParams
}
```

> [!WARNING]
> A missing enum gets the value 0, even when the enum has no value 0. Use `required` or a nullable type to avoid this.

> [!WARNING]
> On .NET 10, an `init` property loses its initial value when its member is missing: `int Size { get; init; } = 10;` is 0. The generator reports this as `JRPC005` for the types of your project. It cannot see it in a type of an assembly that is already compiled, and that includes the other projects of your solution. Use `set`, or a constructor parameter with a default value. .NET 11 keeps the initial value.

### Null

A null for a parameter, a member or a result whose type does not allow it is an error.

> [!WARNING]
> A null *inside* of a list or a dictionary is accepted for each reference type, also when the element type does not allow it. A `List<string>` from the other side can contain null. Check the elements when this matters.

### Slices of arrays

A `ReadOnlyMemory<T>` is a part of an array. With it, a caller can send data from a rented array without a copy:

```csharp
[JsonRpcContract("sample.disk", 1)]
public interface IDisk
{
    Task WriteAsync(long position, ReadOnlyMemory<byte> data, CancellationToken cancellationToken);

    IAsyncEnumerable<ReadOnlyMemory<byte>> ReadAsync(long position, CancellationToken cancellationToken);
}
```

```csharp
public static async Task CopyAsync(Stream source, IDisk disk, CancellationToken cancellationToken)
{
    var buffer = ArrayPool<byte>.Shared.Rent(4096);
    Task writing;
    try
    {
        var length = await source.ReadAsync(buffer, cancellationToken);
        writing = disk.WriteAsync(0, buffer.AsMemory(0, length), cancellationToken);
    }
    finally
    {
        ArrayPool<byte>.Shared.Return(buffer); // The message is written, so the call does not need it anymore
    }

    await writing;
}
```

Its JSON and its description are those of `T[]`. So a contract can change from one to the other without a new version, and the two sides can use different ones. `default` is an empty array, not null.

How long an array must stay unchanged:

| `ReadOnlyMemory<T>` | The array under it |
| :--- | :--- |
| Passed to a client | Until the method has returned its task or its stream. This is also true in a [group](connections.md#groups), on an object, for a call that waits for a connection or is sent again, and for a stream that is read later. |
| Received: a parameter in the service, a result or a value of a stream in the client | Belongs to the receiver alone. It can keep it. |
| Returned by a service as a result | Must never change. The library reads it after the method has ended, and the service does not learn when. |
| Returned by a service as a value of a stream | Until the library asks for the next value, or disposes the enumerator |

> [!WARNING]
> A service must not give the array of a result back to a pool: another user of the pool could overwrite it before it is sent. Return a new array, or a stream.

> [!NOTE]
> Only the clients of this library promise the first row. Another implementation of the interface, such as a fake in a test, can read the array until its task ends.

An iterator can use one array for all its values, because the code after a `yield return` runs when the value is written:

```csharp
public async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadAsync(long position, [EnumeratorCancellation] CancellationToken cancellationToken)
{
    await using var file = File.OpenRead(_path);
    file.Position = position;
    var buffer = ArrayPool<byte>.Shared.Rent(4096);
    try
    {
        int length;
        while ((length = await file.ReadAsync(buffer, cancellationToken)) > 0) yield return buffer.AsMemory(0, length);
    }
    finally
    {
        ArrayPool<byte>.Shared.Return(buffer);
    }
}
```

### Derived types

```csharp
[JsonDerivedType(typeof(Circle), "circle")]
[JsonDerivedType(typeof(Rectangle), "rectangle")]
public abstract record Shape;

public sealed record Circle(double Radius) : Shape;

public sealed record Rectangle(double Width, double Height) : Shape;
```

The base type is abstract or an interface. Each derived type must be concrete and registered once, with a unique text or number that identifies it. In JSON it is the member `$type`: `{"$type":"circle","radius":2}`. `[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]` gives it another name.

## Attachments

An attachment is an object that cannot be JSON, such as a file descriptor. It travels beside the message when the [transport](transports.md) can carry it. In the JSON there is only its position.

Declare the type once, in the library that owns it. Its converter uses `JsonRpcAttachments`:

```csharp
[assembly: JsonRpcAttachment(typeof(Contracts.SharedFile), typeof(Contracts.SharedFileConverter))]
```

```csharp
public sealed class SharedFile(FileStream stream) : IDisposable
{
    public FileStream Stream { get; } = stream;

    public void Dispose() => Stream.Dispose();
}

public sealed class SharedFileConverter : JsonConverter<SharedFile>
{
    public override void Write(Utf8JsonWriter writer, SharedFile value, JsonSerializerOptions options)
    {
        if (value.Stream.SafeFileHandle.IsClosed) throw new ObjectDisposedException(nameof(SharedFile));
        writer.WriteNumberValue(JsonRpcAttachments.Add(value));
    }

    public override SharedFile Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => JsonRpcAttachments.Take<SharedFile>(reader.GetInt32());
}

[JsonRpcContract("sample.files", 1, MaxAttachments = 1)]
public interface IFiles
{
    Task<SharedFile> OpenAsync(string name, CancellationToken cancellationToken);

    Task<long> GetLengthAsync(SharedFile file, CancellationToken cancellationToken);
}
```

The converter throws when the object cannot be sent, for example because it is disposed. Then only this call fails. When the transport finds this later, the whole connection ends.

| Attachment | Who disposes it |
| :--- | :--- |
| In a parameter, at the caller | The caller, after the task of the call or the enumeration of the stream has ended. Until then the call can be sent again. |
| In a result or a value of a stream, at the service | The connection, after it was sent, and also when it cannot be sent |
| Received | The code that gets it. The connection disposes those that nobody gets. |

> [!IMPORTANT]
> `MaxAttachments` of a contract counts for each call and each answer. A [group](connections.md#groups) puts the attachments of all its calls into one message, so a transport that carries groups must allow more. Otherwise the calls that do not fit fail with `Exhausted`.

## Objects

A method can return an object that stays in the service, such as an open book. The caller gets a client for this one instance. The type is an interface with a `[JsonRpcObject]`:

```csharp
[JsonRpcContract("sample.library", 1, MaxAttachments = 1)]
public interface ILibrary
{
    /// <summary>Opens a book.</summary>
    Task<IBook> OpenAsync(string title, CancellationToken cancellationToken);
}

/// <summary>An open book.</summary>
[JsonRpcObject]
public interface IBook : IAsyncDisposable
{
    Task<string> ReadPageAsync(int number, CancellationToken cancellationToken);

    [OneWay]
    Task SetBookmarkAsync(int page, CancellationToken cancellationToken);
}
```

```csharp
await using IBook book = await library.OpenAsync("Momo", default);
await book.SetBookmarkAsync(5, default);
Console.WriteLine(await book.ReadPageAsync(5, default));
```

Each object has a connection of its own, so a busy one does not hold back the others. [Connections](connections.md#objects) shows the service, the settings of both sides, and when an object ends.

- **The interface** is `public` or `internal` and not generic. Its only base is `IAsyncDisposable`.
- **Its methods** follow the rules of a contract and can have the same attributes. They can return further objects.
- **It belongs to the contract that returns it,** and shares its JSON context, version and `MaxAttachments`. Also a permission is one of the contract: `[JsonRpcPermission("write")]` in `IBook` means `sample.library/write`.
- **`MaxAttachments` is at least 1,** because the connection arrives as an attachment.
- **Only a method can return it,** as `Task<T>` or `ValueTask<T>`, also with `T?`. It cannot be a parameter, a value of a stream, or a part of another type.

The other side sees `ReadPageAsync` as `sample.library/book.readPage`. The name of the object is that of the interface without its `I`, in camelCase.

## Versions

A new major version is another contract. Both can be in a project, and one connection can serve both:

```csharp
[JsonRpcContract("sample.door", 1)]
public interface IDoor
{
    [JsonRpcPermission("open")]
    Task OpenAsync(CancellationToken cancellationToken);
}

[JsonRpcContract("sample.door", 2)]
public interface IDoor2
{
    [JsonRpcPermission("open")]
    Task OpenAsync(double percent, CancellationToken cancellationToken);
}
```

From version 2 on, the version is in the name of the methods: `sample.door/open` and `sample.door.v2/open`.

The permission belongs to the contract and not to its version. It is `sample.door/open` in both, without `.v2`. So who had it before still has it.

[Contract files](contract-files.md) tells which changes need a new version.

## Errors of the build

| Code | Problem | What to do |
| :--- | :--- | :--- |
| `JRPC001` | A name or a version is not valid, or the generator cannot read an attribute of your own | See [Names](#names) and [Attributes of your own](#attributes-of-your-own). The major version begins with 1, the minor version with 0. |
| `JRPC002` | Two methods of a contract, two contracts of a project with the same version, or two schemas, have the same name. For contracts and schemas, upper and lower case make no difference. | Rename one |
| `JRPC003` | Something is not possible in a contract, for example a property, a generic method or another return type | See [The interface](#the-interface) |
| `JRPC004` | The last parameter is not a `CancellationToken`, or there are two | Add one at the end |
| `JRPC005` | A type or one of its members is not allowed. The message says why. | See [Types](#types) |
| `JRPC006` | Two members of a type, or two values of an enum, have the same name in JSON | Rename one, or use `[JsonPropertyName]` |
| `JRPC007` | The `JsonSerializerContext` is missing or not valid, or has no line for a type | Add the line that the message shows |
| `JRPC008` | The context has settings that a contract cannot have | See [The JSON context](#the-json-context) |
| `JRPC009` | An attachment in a contract with `MaxAttachments = 0`, or a converter that is not valid | Set `MaxAttachments` |
| `JRPC010` | A `[OneWay]` method has a result | Return `Task` or `ValueTask` |
| `JRPC011` | An interface with `[JsonRpcObject]` is not valid, or is used where it cannot be. The message says why. | See [Objects](#objects) |
| `JRPC017` | Something in a contract has no description. This is only a message and no error. | See [Descriptions](contract-files.md#descriptions) |

The codes `JRPC012` to `JRPC016` are about [schemas of records](schemas.md#errors-of-the-build), and those from `JRPC101` on about [published contracts](contract-files.md#errors-of-the-build).
