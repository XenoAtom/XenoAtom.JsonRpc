# Schemas of records

Use `[JsonRpcSchema]` to describe a JSON file that people edit by hand. The generator produces a [JSON Schema](https://json-schema.org/draft-07) (draft 7) from a C# record. Once you publish the schema, the build checks changes to the record against that schema.

You do not need a JSON-RPC contract. This example uses `System.ComponentModel.DataAnnotations`, `System.Text.Json.Serialization` and `XenoAtom.JsonRpc`.

```csharp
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
[JsonSerializable(typeof(ClockSettings))]
public sealed partial class ClockJson : JsonSerializerContext;
```

See the [generated schema](../samples/HelloRpc/contracts/sample.clock.settings.schema.json) in HelloRpc. It describes each type in place, without `$ref`. It rejects unknown properties on records. A dictionary accepts arbitrary keys and describes the record at each key with `additionalProperties`.

> [!WARNING]
> Generating a schema does not change how `System.Text.Json` reads a file. For example, the default context can ignore unknown members and does not enforce the limits below. Validate the JSON against the schema or check the values in your program.

## The record

- Use a public or internal class or record. It can be nested, but neither it nor its enclosing types can be generic or file-local.
- Choose a [name](contracts.md#names) that is unique in the project, ignoring case. Omit the `.schema.json` extension.
- Set `Json` to a [JSON context](contracts.md#the-json-context) that includes the record. Use camel case for property names. Set `UseStringEnumConverter = true` if you use enums.
- Declare the record, its base classes, its enums and any nested records in the same project. The generator needs their source code.
- Add a `<summary>` to each record, each JSON property and each enum member. Use `<param>` on a positional record to describe its parameters.
- Use public auto-properties with a public `set` or `init`. A positional record can declare properties through its parameters. The generator cannot evaluate accessor bodies, constructor bodies or arguments to base constructors.
- The root record must accept `{}`. Only records stored in a dictionary can have [required members](contracts.md#members-that-can-be-left-out).

### Types

| Member type | Rules |
| :--- | :--- |
| `bool`, `string`, `byte`, `sbyte`, `short`, `ushort`, `int`, `uint`, `long`, `ulong`, `float`, `double`, `decimal` | Each can be nullable. Numbers must be finite. |
| A class or struct with `[JsonRpcSchemaString]` | Its [converter](#types-that-use-a-json-string) must read and write a JSON string. |
| Enum | It can be nullable. It must have at least one member and no aliases or `[Flags]`. Use a list for multiple choices. |
| One-dimensional array, `List<T>`, `IReadOnlyList<T>`, `IEnumerable<T>`, `ReadOnlyMemory<T>` | Elements must be booleans, numbers, strings (including types with `[JsonRpcSchemaString]`) or enum values. The binary types `byte[]` and `ReadOnlyMemory<byte>` are not supported. |
| `Dictionary<string, T>`, `IReadOnlyDictionary<string, T>` | Each value must be a record or class. A nested record is allowed only as a dictionary value. |

Collections and their elements cannot be null. Use an empty collection instead. A dictionary key identifies its record even when other entries are added or removed.

A schema can contain at most six levels. The root counts as one level. Each dictionary, record and list adds one level. The UTF-8 document must fit in 32 KiB.

The schema records the numeric type in `format`. Not all validators enforce numeric formats or preserve the precision of large integers. Check that the values fit the .NET type before using them.

### Types that use a JSON string

If a class or struct has a `[JsonConverter]` that reads and writes a JSON string, mark the type with `[JsonRpcSchemaString]`. For example, a password can have its own type:

```csharp
[JsonRpcSchemaString(IsWriteOnly = true), JsonConverter(typeof(SecretConverter))]
public sealed class Secret
{
    // …
}
```

The type can come from another project. Use a `JsonConverter<T>` for that type or a `JsonConverterFactory`, with a public parameterless constructor. The generator checks the declaration but does not run the converter or verify the JSON it produces. This attribute does not enable custom converters in JSON-RPC contracts.

- Use a nullable property such as `public Secret? Password { get; init; }`. Its only allowed default is `null`. In a record stored in a dictionary, you can instead require the property, for example `public required Secret Password { get; init; }`.
- Use `[StringLength]` and [custom keywords](#keywords-of-your-own) as you would for a string. The generator copies keywords from the type to each property of that type. For a list, it puts them on `items`. Two attributes cannot supply the same keyword on the same value.

> [!IMPORTANT]
> `IsWriteOnly = true` adds `"writeOnly": true` to the schema. It tells consumers not to return the value. It does not hide the value or change serialization. Your converter and application must protect the password.

### Default values

The default describes the value the program uses when a member is missing. It does not insert a value into the JSON.

- Use a constant, `null` for a nullable type, or `[]` for an empty list or dictionary. For a positional record, use a parameter default.
- Without an initializer, a number is zero, a boolean is `false`, a nullable property is `null`, and `ReadOnlyMemory<T>` is empty. A non-nullable reference needs an initializer.
- An enum default must name a declared value. If you rely on the implicit default, the enum must have a member with value zero.
- Defaults must satisfy the limits. Required members have no default in the schema.

> [!NOTE]
> On .NET 10, an `init` property loses its initial value when its member is missing. The generator reports `JRPC014` for schemas. Use `set` or a positional parameter with a default value.

### Limits

| Attribute | Applies to | Schema keywords |
| :--- | :--- | :--- |
| `[Range(1, 24)]` | A number or each number in a list | `minimum`, `maximum` |
| `[StringLength(40, MinimumLength = 1)]` | A string or each string in a list | `minLength`, `maxLength` |
| `[MaxCount(4)]` | A list or dictionary | `maxItems`, `maxProperties` |

`[Range]` and `[StringLength]` come from `System.ComponentModel.DataAnnotations`. Put a limit on the property or its positional parameter, not both. Other validation attributes are errors. Overrides inherit limits and keywords unless the attribute disables inheritance or the override replaces it.

Use the two-number constructor of `[Range]`. Both limits are inclusive. Use `double.NegativeInfinity` or `double.PositiveInfinity` to leave one end unrestricted by the attribute. Finite limits must fit the member type. For integer types, a limit passed as a `double` must be a whole number between -9007199254740992 and 9007199254740992.

JSON Schema counts Unicode code points. For example, `"😀"` has length one in the schema but two UTF-16 code units in C#.

`[MaxCount]` requires a positive count. Unlike `[MaxLength]`, it does not cause a trimming warning.

## Keywords of your own

An application can attach metadata such as units to a schema. Mark a constructor parameter or property of your attribute with `[JsonRpcSchemaKeyword]`:

```csharp
[AttributeUsage(AttributeTargets.Property)]
public sealed class UnitAttribute([JsonRpcSchemaKeyword("x-unit")] string unit) : Attribute
{
    public string Unit { get; } = unit;
}
```

On a property, `[Unit("s")]` adds `"x-unit": "s"` to its schema.

- Start the keyword with `x-`. Follow it with 1 to 126 lowercase ASCII letters, digits or hyphens. The generator reserves `x-enum-descriptions` for enum documentation, `x-jsonrpc-schema` to identify its files and `x-replaced-by` for [replaced members](#replace-a-member).
- The generator reads arguments where you use the attribute. It does not run constructors. Do not initialize a keyword property or set it in the constructor.
- The generator omits `null`, `false` and properties not set at the point of use. It writes enum values by name.
- Adding, changing or removing a keyword on a published member is a [breaking change](#which-changes-are-compatible).
- The default target, `JsonRpcSchemaTarget.Value`, describes the record or property. Use `Text` for a string or each string in a list. Use `Keys` for dictionary keys. A key keyword appears on the dictionary, beside `additionalProperties`.

To attach a keyword to the record itself, you can derive from `JsonRpcSchemaAttribute`. Call the schema name parameter `name` and pass it unchanged to the base constructor.

```csharp
public sealed class SettingsAttribute(string name) : JsonRpcSchemaAttribute(name)
{
    [JsonRpcSchemaKeyword("x-needs-restart")]
    public bool NeedsRestart { get; set; }
}
```

### Refer to another property

Use `IsPropertyName = true` when a keyword on a property names a property of the same record. Pass the C# name as a string, or pass an array of names. The generator writes the corresponding JSON names in the same order. It uses `[JsonPropertyName]` when present and camel case otherwise. The named properties must be public and part of the schema. They can be inherited or positional, but cannot be excluded by `[JsonIgnore]`.

```csharp
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter)]
public sealed class BelongsToAttribute(
    [JsonRpcSchemaKeyword("x-belongs-to", IsPropertyName = true)] string name) : Attribute
{
    public string Name { get; } = name;
}
```

For example, if `Ssid` has `[JsonPropertyName("network-id")]`, then `[BelongsTo(nameof(Ssid))]` on `Password` adds `"x-belongs-to": "network-id"` to the schema of `Password`.

## Publish a schema

Every build writes the current schema to `obj/…/jsonrpc/<name>.schema.json`. To start checking compatibility, run:

```sh
dotnet build -p:UpdateContracts=true
```

This also publishes the project's contracts. For the example above, **commit `contracts/sample.clock.settings.schema.json`**. Each subsequent build compares the generated schema with that file. The build ignores schemas from other generators. It will not overwrite a different file at the same path.

A schema has no version. A compatible change still needs an explicit update so that you can review its effect on existing files.

| Code | Problem | What to do |
| :--- | :--- | :--- |
| `JRPC101` | A change could invalidate existing JSON or change its meaning. Removing a published schema also causes this error. | Undo the change, or [replace the member](#replace-a-member). If nobody uses the old schema, delete its file before publishing again. |
| `JRPC102` | A compatible change has not been published. | Review the changes, build with `-p:UpdateContracts=true` and commit the file. |
| `JRPC103` | The published file is unreadable or is not the expected schema. | Restore it or move it out of the way before publishing. |

An update never overwrites a file with `JRPC101` or `JRPC103`. The [contract file settings](contract-files.md#settings) also apply to schemas, including how the build checks for removals across target frameworks.

### Which changes are compatible

| Change | Result |
| :--- | :--- |
| Add a member with a default, or make a required member optional. | Compatible |
| Add a required member, or make an optional member required. | Breaking |
| Remove a member. | Breaking, unless the last published schema marks that root member as [replaced](#replace-a-member). |
| Mark a member as replaced, name another replacement or remove the mark. | Compatible |
| Change a type, even to a wider numeric type, or add or remove `"writeOnly": true`. | Breaking |
| Allow null, add an enum value or relax a limit. | Compatible |
| Forbid null, remove or rename an enum value, or tighten a limit. | Breaking |
| Change a default. | Compatible, but affects every file that omits that member. |
| Add, change or remove an application keyword on a member, its elements or its keys. | Breaking |
| Add, change or remove an application keyword on a record, including a dictionary value. | Compatible |

Renaming a JSON member counts as removing the old member and adding a new one. Changing descriptions or reordering members or enum values does not require an update.

### Replace a member

A published member keeps its name and its type. When you need another name or another type, add a new member beside the old one. Mark the old one with `[ReplacedBy]`:

```csharp
/// <summary>The cities whose time is shown below the dial. The small clocks replace them.</summary>
[ReplacedBy(nameof(SmallClocks)), MaxCount(4), StringLength(40, MinimumLength = 1)]
public IReadOnlyList<string> Cities { get; init; } = [];

/// <summary>The clocks below the dial, each with a name that you choose.</summary>
[MaxCount(4)]
public Dictionary<string, SmallClock> SmallClocks { get; init; } = [];
```

Here, `SmallClock` is another record. The mark adds `"deprecated": true` and `"x-replaced-by": "smallClocks"` to the schema of `cities`. These keywords inform editors and programs about the replacement. Neither keyword changes which values are valid in draft 7. The old member keeps its type and limits.

> [!IMPORTANT]
> The library does not convert values. Your program reads the old member and decides what its value means for the new one.

- Put `[ReplacedBy]` on the old property or on its positional parameter, not both.
- Pass the C# name of a different public property of the root record. It can be inherited or positional. It must appear in the JSON. The schema uses its JSON name.
- Several properties can name the same replacement.
- An override inherits the mark unless it supplies its own.
- The replacement cannot be marked itself. When you replace it later, change the older marks so that they name the newest property.
- A property of a record in a dictionary cannot have the mark.

The build checks `x-replaced-by` in the last published schema. `deprecated` alone does not permit removal. If you publish a schema without the mark, removing the member causes `JRPC101`.

1. Publish the schema with the mark and commit it.
2. In a later version, remove the old property when no file needs it anymore. The build reports `JRPC102`.
3. Publish the schema again.

> [!WARNING]
> After removal, the schema rejects files that still contain the old member. **Never reuse its JSON name.** Once you publish the removal, the build has no record of the old name. It cannot tell that values in older files may have a different type or meaning.

## Errors of the build

| Code | Problem | What to do |
| :--- | :--- | :--- |
| `JRPC012` | The root type is not supported or the schema is too large. | Check [the record](#the-record) and the [size limit](#types). |
| `JRPC013` | A record, property or enum member has no description. | Add a `<summary>` or a positional `<param>`. |
| `JRPC014` | A type, member or constructor cannot be represented. | Check the [allowed types](#types) and the reason in the message. |
| `JRPC015` | A default is missing, unsupported or outside the limits. | Check [default values](#default-values). |
| `JRPC016` | A limit, a keyword or a replacement is invalid or does not apply to the member. | Check [limits](#limits), [keywords](#keywords-of-your-own) and [replaced members](#replace-a-member). |

See [contract diagnostics](contracts.md#errors-of-the-build) for errors in names, attributes, duplicate JSON names and the JSON context.