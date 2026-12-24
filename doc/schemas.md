# Schemas of records

Some JSON is not a message: the settings of a program, for example. It is in a file, people write it by hand, and a newer version of the program must still read it. The generator describes such a record with a [JSON Schema](https://json-schema.org/draft-07) (draft 7), and the build finds the changes that would break the files of your users.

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

The schema has everything that somebody needs to write the JSON: the descriptions, the default values, the limits and the values of the enums. [HelloRpc](../samples/HelloRpc/contracts/sample.clock.settings.schema.json) has the one of this record.

The record needs no contract. It can be in a project that only uses the package for its schemas.

> [!WARNING]
> The schema only describes the limits. `System.Text.Json` does not check `[Range]`, `[StringLength]` or `[MaxCount]` when it reads the JSON. Check the values in your program, or use a library that validates JSON with a schema.

## The record

- It is a class or a record, `public` or `internal`, and not generic.
- It has a value without any JSON. So the record itself has no required member.
- It has no constructor with a body, because the generator would not see what this constructor sets. A positional record is possible.
- The record, its base classes, its enums and the records inside of it are in the same project. Their comments and initial values are only in the source.
- **Each part has a `<summary>`:** the record, its properties, and the values of its enums. For a positional record, `<param>` describes a property.
- `Json` is the `JsonSerializerContext` with the record. The rules of [the JSON context](contracts.md#the-json-context) and of [classes and records](contracts.md#classes-and-records) are the same as in a contract.

### Types

Only types that a person can write as text are possible.

| Allowed | Notes |
| :--- | :--- |
| `bool`, `string` and all number types | Also with `?` |
| Enums | Also with `?`, but not with `[Flags]`. Use a list of the enum instead. |
| Arrays, `List<T>`, `IReadOnlyList<T>` and the other lists of a contract | The values are one of the types above, and cannot be null. The list cannot be null either. |
| `Dictionary<string, T>`, `IReadOnlyDictionary<string, T>` | The values are records. The dictionary cannot be null. |

A record inside of another one is only possible in a dictionary. There it has a key that keeps its meaning when others are added or removed. Its members can be required, because it only exists when somebody writes it.

At most 6 objects, dictionaries and lists can be inside of each other, and the schema has at most 32 KiB.

### Default values

The initial value of a property is its default value in the schema. It must be a constant, `null` where the type allows it, or `[]` for a list or a dictionary. A property without an initial value has the default value of its type: 0, `false` or `null`. For an enum, 0 must be one of its values.

> [!NOTE]
> On .NET 10, an `init` property loses its initial value when its member is missing. The generator reports this as `JRPC005`. Use `set` there, or a positional record.

### Limits

| Attribute | On | In the schema |
| :--- | :--- | :--- |
| `[Range(1, 24)]` | A number, or a list of numbers | `minimum` and `maximum`. An infinite `double` means that there is no limit. |
| `[StringLength(40, MinimumLength = 1)]` | A text, or a list of texts | `maxLength` and `minLength` |
| `[MaxCount(4)]` | A list or a dictionary | `maxItems` or `maxProperties` |

`[Range]` and `[StringLength]` are those of `System.ComponentModel.DataAnnotations`. On a list, they count for each of its values. The other attributes for validation are errors, because the schema would not show them.

JSON Schema counts the Unicode characters of a text. The `Length` of a `string` counts an emoji as two.

## Keywords of your own

A program can have more to say about its records, such as the unit of a number. An attribute of your own writes it into the schema with `[JsonRpcSchemaKeyword]`:

```csharp
[AttributeUsage(AttributeTargets.Property)]
public sealed class UnitAttribute([JsonRpcSchemaKeyword("x-unit")] string unit) : Attribute
{
    public string Unit { get; } = unit;
}
```

A property with a `[Unit("s")]` has `"x-unit": "s"` in the schema.

- The keyword begins with `x-`, followed by `a-z`, `0-9` and `-`.
- It is on a parameter of the constructor, or on a property without an initial value. The generator reads the value where the attribute is used, and does not run the constructor.
- `null` and `false` are left out. The value of an enum is written by its name.
- `Target` says what the keyword describes: with `JsonRpcSchemaTarget.Text` each text of a list, with `JsonRpcSchemaTarget.Keys` the keys of a dictionary. Otherwise it describes the property or the record.

You can also derive from `[JsonRpcSchema]`, to give the record itself a keyword. As for [a contract](contracts.md#attributes-of-your-own), the parameter with the name of the schema must be called `name`, and is passed on unchanged:

```csharp
public sealed class SettingsAttribute(string name) : JsonRpcSchemaAttribute(name)
{
    [JsonRpcSchemaKeyword("x-needs-restart")]
    public bool NeedsRestart { get; set; }
}
```

## Publish a schema

It is the same command as for a [contract](contract-files.md#publish-a-contract):

```sh
dotnet build -p:UpdateContracts=true
```

This writes `contracts/sample.clock.settings.schema.json` into the project. **Commit this file.** From then on, each build compares the record with it. Before that, nothing is compared, and you can change everything.

A schema has no version, because the files of your users have none either. JSON that somebody has written must stay valid and keep its meaning, so there are two kinds of changes:

| Code | Problem | What to do |
| :--- | :--- | :--- |
| `JRPC101` | Existing JSON could be refused, or mean something else. Or the project has no such schema any more. | Undo it, and give a new meaning a new name. When nobody has such JSON yet, delete the file and publish again. |
| `JRPC102` | The change is compatible, but not published | Look at the changes in the message, then build with `-p:UpdateContracts=true` and commit the file |
| `JRPC103` | The file is not this schema | Restore it, or delete it and publish again |

An update never writes over a file with a `JRPC101` or a `JRPC103`.

### Which changes are compatible

| Change | Result |
| :--- | :--- |
| New member with a default value | Compatible |
| New member that is required | Breaks |
| Member removed or renamed | Breaks |
| Member becomes required | Breaks |
| Member is no longer required | Compatible |
| Another type, also a larger number (`int` to `long`) | Breaks |
| Can be null now | Compatible |
| Cannot be null any more | Breaks |
| New enum value | Compatible |
| Enum value removed or renamed | Breaks |
| Limit wider, or removed | Compatible |
| Limit narrower, or new | Breaks |
| Another default value | Compatible, but it changes the programs of all users who have not set the member |
| Keyword of your own on a member: new, changed or removed | Breaks, because it can say what the value means |
| Keyword of your own on the record | Compatible |

Changes of the descriptions, or of the order of the members, need nothing.

The [settings](contract-files.md#settings) of the published contracts count for schemas too. Several target frameworks and removed schemas are also treated in the same way.

## Errors of the build

| Code | Problem | What to do |
| :--- | :--- | :--- |
| `JRPC012` | The class cannot have a schema, for example because it is generic or its schema is too large | See [The record](#the-record) |
| `JRPC013` | The record, a property or a value of an enum has no description | Add a `<summary>` |
| `JRPC014` | A type is not allowed in a schema. The message says why. | See [Types](#types) |
| `JRPC015` | A property has no default value that the schema can show, or it is outside of its limits | See [Default values](#default-values) |
| `JRPC016` | A limit or a keyword is not valid, or is on a property that cannot have it | See [Limits](#limits) and [Keywords of your own](#keywords-of-your-own) |

The codes up to `JRPC008` are those of [contracts](contracts.md#errors-of-the-build), and count for the types, the names and the JSON context of a schema too.
