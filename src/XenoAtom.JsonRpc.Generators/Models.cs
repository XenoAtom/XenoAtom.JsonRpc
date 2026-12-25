// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc.Generators;

// What the generator knows of a contract. The models hold only strings, numbers and arrays that compare by value, never symbols or syntax:
// the compiler makes them again after each edit, and writes a file again only when they differ.

/// <summary>
/// A contract without errors.
/// </summary>
internal sealed record ContractModel
{
    /// <summary>The interface in C#, with <c>global::</c>.</summary>
    public string Interface { get; init; } = "";

    /// <summary>The name of the interface alone, for example <c>IClock</c>.</summary>
    public string InterfaceName { get; init; } = "";

    /// <summary>The name of the generated file.</summary>
    public string FileName { get; init; } = "";

    /// <summary>The name of the contract, for example <c>sample.clock</c>.</summary>
    public string Name { get; init; } = "";

    /// <summary>The first part of the names of its methods, with the version from 2 on: <c>sample.clock.v2</c>.</summary>
    public string WireName { get; init; } = "";

    public int Version { get; init; }

    public int Minor { get; init; }

    public int MaxAttachments { get; init; }

    /// <summary>The <c>JsonSerializerContext</c> in C#, with <c>global::</c>, or null when no type needs one.</summary>
    public string? JsonContext { get; init; }

    /// <summary>The text of its <c>summary</c>.</summary>
    public Description Documentation { get; init; } = "";

    /// <summary>The methods, in the order of the interface.</summary>
    public EquatableArray<MethodModel> Methods { get; init; }

    /// <summary>The objects with a connection of their own, in the order in which methods return them.</summary>
    public EquatableArray<ObjectModel> Objects { get; init; }

    /// <summary>The enums, objects and attachments that all methods use, also inside of other types, sorted by <see cref="TypeDefinition.Code"/>.</summary>
    public EquatableArray<TypeDefinition> Types { get; init; }

    /// <summary>Gets the places in documentation files of references that this contract needs.</summary>
    public EquatableArray<DescriptionSource> GetDescriptionSources()
    {
        var sources = new List<DescriptionSource>();
        ReplaceDescriptions(description =>
        {
            sources.AddRange(description.Sources);
            return description;
        });
        return sources.ToEquatableArray();
    }

    /// <summary>Takes the descriptions that are only in documentation files of references.</summary>
    public ContractModel FillDescriptions(EquatableArray<(DescriptionSource Source, string Text)> descriptions)
    {
        if (descriptions.Count == 0) return this;
        var texts = new Dictionary<DescriptionSource, string>();
        foreach (var (source, text) in descriptions)
        {
            // Two references can have the same name. The first one wins.
            if (!texts.ContainsKey(source)) texts.Add(source, text);
        }

        return ReplaceDescriptions(description => description.Fill(texts));
    }

    private ContractModel ReplaceDescriptions(Func<Description, Description> replace)
    {
        return this with
        {
            Documentation = replace(Documentation),
            Methods = ReplaceMethods(Methods),
            Objects = Objects.Select(item => item with { Methods = ReplaceMethods(item.Methods) }).ToEquatableArray(),
            Types = Types.Select(type => type with
            {
                Documentation = replace(type.Documentation),
                Properties = type.Properties.Select(property => property with { Documentation = replace(property.Documentation) }).ToEquatableArray(),
                Values = type.Values.Select(value => value with { Documentation = replace(value.Documentation) }).ToEquatableArray(),
            }).ToEquatableArray(),
        };

        EquatableArray<MethodModel> ReplaceMethods(EquatableArray<MethodModel> methods) => methods.Select(method => method with
        {
            Documentation = replace(method.Documentation),
            ResultDocumentation = replace(method.ResultDocumentation),
            Parameters = method.Parameters.Select(parameter => parameter with { Documentation = replace(parameter.Documentation) }).ToEquatableArray(),
        }).ToEquatableArray();
    }
}

/// <summary>
/// An interface with a <c>[JsonRpcObject]</c>, which a method of the contract returns.
/// </summary>
/// <param name="Interface">The interface in C#, with <c>global::</c>.</param>
/// <param name="Name">The name inside of the contract, for example <c>surface</c> for <c>ISurface</c>.</param>
/// <param name="WireName">The full name, for example <c>melody.display/surface</c>. The names of its methods begin with it and a point.</param>
/// <param name="Methods">The methods, in the order of the interface.</param>
internal sealed record ObjectModel(string Interface, string Name, string WireName, EquatableArray<MethodModel> Methods);

internal enum ReturnKind
{
    Task,
    ValueTask,
    TaskWithResult,
    ValueTaskWithResult,
    Stream,
}

internal sealed record MethodModel
{
    /// <summary>The name in C#, for example <c>SetTimeAsync</c>.</summary>
    public string Name { get; init; } = "";

    /// <summary>The name inside of the contract or the object, for example <c>setTime</c>.</summary>
    public string ShortWireName { get; init; } = "";

    /// <summary>The full name on the wire, for example <c>sample.clock/setTime</c>.</summary>
    public string WireName { get; init; } = "";

    public ReturnKind Return { get; init; }

    /// <summary>The type of the result, or of a value of the stream.</summary>
    public TypeReference? Result { get; init; }

    /// <summary>The parameters without the cancellation token.</summary>
    public EquatableArray<ParameterModel> Parameters { get; init; }

    public PermissionModel? Permission { get; init; }

    public bool IsOneWay { get; init; }

    public bool IsIdempotent { get; init; }

    /// <summary>The time in seconds, or null for the one of the connection.</summary>
    public double? Deadline { get; init; }

    public Description Documentation { get; init; } = "";

    /// <summary>The text of <c>returns</c>.</summary>
    public Description ResultDocumentation { get; init; } = "";
}

/// <param name="Name">The full name, for example <c>sample.clock/set</c>.</param>
/// <param name="Arguments">The other arguments of an attribute that derives from <c>[JsonRpcPermission]</c>.</param>
internal sealed record PermissionModel(string Name, EquatableArray<ArgumentModel> Arguments);

/// <param name="Name">The name of the constructor parameter in camelCase, or of the property.</param>
/// <param name="Json">The value in JSON.</param>
internal sealed record ArgumentModel(string Name, string Json);

/// <param name="Name">The name in C#, without <c>@</c>, which is also the one on the wire.</param>
/// <param name="Type">The type.</param>
/// <param name="Default">The default value, which makes the parameter optional.</param>
/// <param name="Documentation">The text of its <c>param</c>.</param>
internal sealed record ParameterModel(string Name, TypeReference Type, DefaultValue? Default, Description Documentation);

/// <param name="Code">The value in C#.</param>
/// <param name="Json">The value in JSON, or null for NaN and infinity, which JSON does not have.</param>
internal sealed record DefaultValue(string Code, string? Json);

/// <summary>
/// How a type looks in JSON. The names of the simple ones are also those of the members of <c>JsonRpcTypes</c>.
/// </summary>
internal enum TypeShape
{
    Boolean,
    Byte,
    SByte,
    Int16,
    UInt16,
    Int32,
    UInt32,
    Int64,
    UInt64,
    Single,
    Double,
    Decimal,
    String,
    Guid,
    DateTime,
    DateTimeOffset,
    TimeSpan,
    Bytes,

    /// <summary><c>ReadOnlyMemory&lt;byte&gt;</c>, with the same JSON as <see cref="Bytes"/>. It is the last simple shape: the others need a <c>JsonSerializerContext</c>, or a converter.</summary>
    ByteMemory,

    /// <summary>An array, a list or a <c>ReadOnlyMemory&lt;T&gt;</c>, which is the only one that is a value type.</summary>
    List,
    Dictionary,
    Enum,
    Object,
    Attachment,

    /// <summary>An object with a connection of its own, see <see cref="ObjectModel"/>. Only a method can return it.</summary>
    ConnectedObject,
}

/// <summary>
/// The use of a type.
/// </summary>
/// <param name="Shape">How it looks in JSON.</param>
/// <param name="Code">The type in C#, with <c>global::</c> and without <c>?</c> at its end. For an enum, an object, an attachment and a connected object it is the <see cref="TypeDefinition.Code"/> of its definition.</param>
/// <param name="IsValueType">Whether it is a struct in C#.</param>
/// <param name="CanBeNull">Whether it can be null.</param>
/// <param name="Element">The type of the values of a list or of a dictionary, whose keys are always text.</param>
internal sealed record TypeReference(TypeShape Shape, string Code, bool IsValueType, bool CanBeNull, TypeReference? Element)
{
    public bool IsSimple => Shape <= TypeShape.ByteMemory;

    /// <summary>The type in C#, with <c>?</c> when it can be null.</summary>
    public string NullableCode => CanBeNull ? Code + "?" : Code;
}

/// <summary>
/// Where a type is used.
/// </summary>
[Flags]
internal enum TypeUsage
{
    None = 0,
    Request = 1,
    Answer = 2,
}

/// <summary>
/// An enum, an object, an attachment or a connected object.
/// </summary>
internal sealed record TypeDefinition
{
    /// <summary>The type in C#, with <c>global::</c>.</summary>
    public string Code { get; init; } = "";

    /// <summary>The name of the type alone. Two types of a contract can have the same one, in different namespaces.</summary>
    public string Name { get; init; } = "";

    public TypeShape Shape { get; init; }

    /// <summary>Whether parameters contain the type, results, or both.</summary>
    public TypeUsage Usage { get; init; }

    public Description Documentation { get; init; } = "";

    /// <summary>The members of an object, those of its base classes too.</summary>
    public EquatableArray<PropertyModel> Properties { get; init; }

    public EquatableArray<EnumValueModel> Values { get; init; }

    /// <summary>Whether an enum has <c>[Flags]</c>. Its JSON can then be a list of names with <c>, </c> between them.</summary>
    public bool IsFlags { get; init; }

    /// <summary>Whether a value of an enum is 0. Without it, the JSON of an enum with <c>[Flags]</c> can be the number 0.</summary>
    public bool HasZero { get; init; }

    /// <summary>The JSON name of the member that says which one of <see cref="DerivedTypes"/> an object is, or null.</summary>
    public string? Discriminator { get; init; }

    public EquatableArray<DerivedTypeModel> DerivedTypes { get; init; }

    /// <summary>The converter of an attachment in C#, with <c>global::</c>.</summary>
    public string? Converter { get; init; }

    /// <summary>The <see cref="ObjectModel.WireName"/> of a connected object.</summary>
    public string? WireName { get; init; }
}

/// <summary>
/// A member of an object.
/// </summary>
internal sealed record PropertyModel
{
    public string Name { get; init; } = "";

    public string JsonName { get; init; } = "";

    public TypeReference Type { get; init; } = null!;

    /// <summary>Whether the JSON is refused without this member.</summary>
    public bool IsRequired { get; init; }

    /// <summary>Whether this library leaves the member out for some values, because of a <c>[JsonIgnore(Condition = …)]</c>.</summary>
    public bool CanBeOmitted { get; init; }

    /// <summary>The default value of its constructor parameter in JSON, or null when it has none or JSON has no text for it.</summary>
    public string? DefaultJson { get; init; }

    public Description Documentation { get; init; } = "";
}

internal sealed record EnumValueModel(string Name, string JsonName, Description Documentation);

/// <param name="Code">The <see cref="TypeDefinition.Code"/> of the type.</param>
/// <param name="DiscriminatorJson">The value of the discriminator in JSON: a text or a number.</param>
internal sealed record DerivedTypeModel(string Code, string DiscriminatorJson);

/// <summary>
/// What the generator found in an interface: a contract, or errors.
/// </summary>
/// <param name="Contract">The contract, or null when it has errors.</param>
/// <param name="Diagnostics">The errors.</param>
/// <param name="MissingDescriptions">What has no description in the source of the project.</param>
internal sealed record ContractResult(ContractModel? Contract, EquatableArray<DiagnosticModel> Diagnostics, EquatableArray<MissingDescription> MissingDescriptions = default);

/// <summary>
/// The schema of a class with a <c>[JsonRpcSchema]</c>. It holds the finished document, because its size is checked before.
/// </summary>
/// <param name="Type">The class in C#, with <c>global::</c>.</param>
/// <param name="Name">The name of the schema, for example <c>sample.clock.settings</c>.</param>
/// <param name="Json">The document.</param>
internal sealed record SchemaModel(string Type, string Name, string Json);

/// <summary>
/// What the generator found in a class: a schema, or errors.
/// </summary>
internal sealed record SchemaResult(SchemaModel? Schema, EquatableArray<DiagnosticModel> Diagnostics);
