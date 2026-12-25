// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace XenoAtom.JsonRpc.Generators;

/// <summary>
/// Checks the types of a contract or of a schema, and describes them. All of them are written by one side and read by the other one, in C# or in another language,
/// so everything that would get lost on the way is an error.
/// </summary>
internal sealed class TypeChecker(Compilation compilation, string contract, int maxAttachments, DiagnosticBag diagnostics, CancellationToken cancellationToken)
{
    private const string JsonSerialization = "System.Text.Json.Serialization";
    private const string ReadOnlyMemory = "ReadOnlyMemory`1";

    // The values of JsonIgnoreCondition
    private const int IgnoreAlways = 1;
    private const int IgnoreWhenWritingDefault = 2;
    private const int IgnoreWhenWritingNull = 3;
    private const int IgnoreWhenWriting = 4;
    private const int IgnoreWhenReading = 5;

    private static readonly SymbolDisplayFormat s_code = SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <summary>Whether the generator of <c>System.Text.Json</c> sets each init property, also when its member is missing.</summary>
    private readonly bool _losesInitialValues = compilation.GetTypeByMetadataName("System.Text.Json.JsonSerializer")?.ContainingAssembly.Identity.Version.Major < 11;

    private readonly AttachmentTable _attachments = AttachmentTable.Get(compilation);
    private readonly Dictionary<string, TypeDefinition> _definitions = new(StringComparer.Ordinal);
    private readonly HashSet<ITypeSymbol> _known = new(SymbolEqualityComparer.Default);
    private readonly HashSet<ITypeSymbol> _open = new(SymbolEqualityComparer.Default);

    /// <summary>Gets whether the types are those of a schema, which has no attachments and no objects with a connection. <see cref="SchemaParser"/> checks what else a schema cannot have.</summary>
    public bool IsSchema { get; init; }

    /// <summary>Gets whether an enum needs a context that writes it as text.</summary>
    public bool HasEnumWithoutConverter { get; private set; }

    /// <summary>Gets whether the generated file can use a type.</summary>
    public static bool IsVisible(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.ContainingType)
        {
            if (current.IsFileLocal || current.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal)) return false;
        }

        return true;
    }

    /// <summary>Gets a type in C#, with <c>global::</c>.</summary>
    public static string GetCode(ITypeSymbol type) => type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(s_code);

    /// <summary>
    /// Gets the enums, objects and attachments that were found, sorted by name.
    /// </summary>
    /// <param name="requests">The types of all parameters.</param>
    /// <param name="answers">The types of all results.</param>
    public EquatableArray<TypeDefinition> GetDefinitions(IEnumerable<TypeReference> requests, IEnumerable<TypeReference> answers)
    {
        foreach (var type in requests) AddUsage(type, TypeUsage.Request);
        foreach (var type in answers) AddUsage(type, TypeUsage.Answer);
        return _definitions.Values.OrderBy(static definition => definition.Code, StringComparer.Ordinal).ToEquatableArray();
    }

    /// <summary>Gets an enum or an object that was found, or null when it has an error itself.</summary>
    public TypeDefinition? Find(ITypeSymbol type) => _definitions.TryGetValue(GetCode(type), out var definition) ? definition : null;

    private void AddUsage(TypeReference type, TypeUsage usage)
    {
        while (type.Element is { } element) type = element;
        AddUsage(type.Code, usage);
    }

    private void AddUsage(string code, TypeUsage usage)
    {
        if (!_definitions.TryGetValue(code, out var definition) || (definition.Usage & usage) != 0) return;
        _definitions[code] = definition with { Usage = definition.Usage | usage };
        foreach (var property in definition.Properties) AddUsage(property.Type, usage);
        foreach (var derived in definition.DerivedTypes) AddUsage(derived.Code, usage);
    }

    /// <summary>Gets whether a type is an object with a connection of its own.</summary>
    public static bool IsConnectedObject(ITypeSymbol type) => type.TypeKind == TypeKind.Interface && Attributes.FindAll(type, "JsonRpcObjectAttribute").Any();

    /// <summary>Remembers an object with a connection of its own.</summary>
    public void AddConnectedObject(INamedTypeSymbol type, string wireName)
    {
        var code = GetCode(type);
        _definitions[code] = new TypeDefinition { Code = code, Name = type.Name, Shape = TypeShape.ConnectedObject, Documentation = Describe(GetSummary(type), type), WireName = wireName };
    }

    /// <summary>
    /// Checks a type and all types inside of it.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <param name="owner">What uses it: a method, a parameter or a property.</param>
    /// <returns>The type, or null when it is not allowed itself. Errors inside of it are only reported.</returns>
    public TypeReference? Check(ITypeSymbol type, ISymbol owner)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
            return Check(nullable.TypeArguments[0], owner) is { } value ? value with { CanBeNull = true } : null;

        // Without nullable annotations, System.Text.Json accepts null too.
        var canBeNull = type.IsReferenceType && type.NullableAnnotation != NullableAnnotation.NotAnnotated;
        if (IsSchema && (_attachments.TryGet(type, out _) || IsConnectedObject(type))) return Fail("only a contract can have attachments and objects with a connection of their own");
        if (_attachments.TryGet(type, out var attachment)) return CheckAttachment(type, attachment, owner) ? Create(TypeShape.Attachment) : null;
        if (IsConnectedObject(type))
        {
            diagnostics.Report(Diagnostics.InvalidObject, owner, type.ToDisplayString(), "only a method can return it, as Task<T> or ValueTask<T>");
            return null;
        }

        // The type can come from another project: a schema needs nothing from its source.
        if (IsSchema && Attributes.Find(type, "JsonRpcSchemaStringAttribute") is not null)
        {
            var converter = Attributes.GetArgument(Attributes.FindJson(type, "JsonConverterAttribute"), 0) as INamedTypeSymbol;
            if (converter is null || !IsConverterFor(converter, type, allowFactory: true))
                return Fail("a type with [JsonRpcSchemaString] needs a [JsonConverter] that reads and writes a string");
            return Create(TypeShape.String);
        }

        if (GetSimpleShape(type) is { } simple) return Create(simple);
        if (type is IArrayTypeSymbol array)
        {
            if (array.Rank != 1) return Fail("an array can only have one dimension");
            return Check(array.ElementType, owner) is { } element ? Create(TypeShape.List, element) : null;
        }

        if (type.TypeKind == TypeKind.Error) return Fail("it does not exist, or another source generator writes it, and a generator cannot see the types of another one");
        if (IsMemoryType(type, "Memory`1") || IsMemoryType(type, "Span`1") || IsMemoryType(type, "ReadOnlySpan`1")) return Fail("use ReadOnlyMemory<T>");
        if (type.SpecialType is SpecialType.System_Object or SpecialType.System_IntPtr or SpecialType.System_UIntPtr || type.IsRefLikeType || type is not INamedTypeSymbol named)
            return Fail("object, dynamic, pointers, native integers, ref structs and type parameters have no fixed JSON");
        if (IsUnion(named)) return Fail("a union is not possible, use an abstract record with a [JsonDerivedType] for each type that it can be");
        if (named.IsGenericType && named.TypeKind != TypeKind.Enum) return CheckCollection(named);
        if (IsSchema)
        {
            // Do not inspect members from another project. Their errors would point outside this compilation.
            for (var current = named; current is { SpecialType: not (SpecialType.System_Object or SpecialType.System_ValueType or SpecialType.System_Enum) }; current = current.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(current.ContainingAssembly, compilation.Assembly)) continue;
                Report(owner, current, "it must be in this project so the generator can read its comments and initial values");
                return null;
            }
        }

        if (named.TypeKind == TypeKind.Enum)
        {
            if (_known.Add(named)) AddEnum(named);
            return Create(TypeShape.Enum);
        }

        if (IsFromSystem(named)) return Fail(IsSchema ? "of the types of .NET, only bool, numbers, string, enums, arrays, lists and Dictionary are possible" : "of the types of .NET, only bool, numbers, string, Guid, DateTime, DateTimeOffset, TimeSpan, enums, arrays, ReadOnlyMemory, List, IReadOnlyList, IEnumerable, Dictionary and IReadOnlyDictionary are possible");
        var hasDerivedTypes = Attributes.HasJson(named, "JsonDerivedTypeAttribute") || Attributes.HasJson(named, "JsonPolymorphicAttribute");
        if (named.TypeKind is not (TypeKind.Class or TypeKind.Struct) && !(named.TypeKind == TypeKind.Interface && hasDerivedTypes))
            return Fail("only classes, records, structs, interfaces with [JsonDerivedType], and as the result of a method interfaces with [JsonRpcObject] are possible");
        if (named.AllInterfaces.Any(static item => item.SpecialType == SpecialType.System_Collections_IEnumerable)) return Fail("a class that is a collection is not possible, use an array, List or Dictionary");
        if (_open.Contains(named)) return Fail("it contains itself");
        if (_known.Add(named))
        {
            _open.Add(named);
            AddObject(named, hasDerivedTypes);
            _open.Remove(named);
        }

        return Create(TypeShape.Object);

        TypeReference Create(TypeShape shape, TypeReference? element = null) => new(shape, GetCode(type), type.IsValueType, canBeNull, element);

        TypeReference? Fail(string reason)
        {
            Report(owner, type, reason);
            return null;
        }

        TypeReference? CheckCollection(INamedTypeSymbol collection)
        {
            switch (collection.OriginalDefinition.MetadataName)
            {
                case "List`1" or "IReadOnlyList`1" or "IEnumerable`1" when IsGenericCollection(collection):
                case ReadOnlyMemory when IsMemoryType(collection, ReadOnlyMemory):
                    return Check(collection.TypeArguments[0], owner) is { } element ? Create(TypeShape.List, element) : null;
                case "Dictionary`2" or "IReadOnlyDictionary`2" when IsGenericCollection(collection):
                    if (collection.TypeArguments[0].SpecialType != SpecialType.System_String) return Fail("the keys of a dictionary must be string");
                    return Check(collection.TypeArguments[1], owner) is { } value ? Create(TypeShape.Dictionary, value) : null;
                default:
                    return Fail("of the generic types, only ReadOnlyMemory, List, IReadOnlyList, IEnumerable, Dictionary, IReadOnlyDictionary and Nullable are possible");
            }
        }
    }

    private void Report(ISymbol owner, ITypeSymbol type, string reason) => diagnostics.Report(IsSchema ? Diagnostics.UnsupportedSchemaType : Diagnostics.UnsupportedType, owner, type.ToDisplayString(), reason);

    private static bool IsGenericCollection(INamedTypeSymbol type) => type.ContainingType is null && type.ContainingNamespace.ToDisplayString() == "System.Collections.Generic";

    private static bool IsMemoryType(ITypeSymbol type, string metadataName) => Attributes.Is(type, "System", metadataName);

    private static bool IsFromSystem(INamedTypeSymbol type)
    {
        var current = type.ContainingNamespace;
        while (current is { IsGlobalNamespace: false, ContainingNamespace.IsGlobalNamespace: false }) current = current.ContainingNamespace;
        return current is { IsGlobalNamespace: false, Name: "System" };
    }

    /// <summary>Gets whether a type is a union of C# 15, or one written by hand. The compiler gives it both, and a property <c>Value</c> that nobody wrote.</summary>
    private static bool IsUnion(INamedTypeSymbol type) =>
        type.GetAttributes().Any(static attribute => Attributes.Is(attribute.AttributeClass, "System.Runtime.CompilerServices", "UnionAttribute")) ||
        type.AllInterfaces.Any(static item => Attributes.Is(item, "System.Runtime.CompilerServices", "IUnion"));

    private static TypeShape? GetSimpleShape(ITypeSymbol type) => type.SpecialType switch
    {
        SpecialType.System_Boolean => TypeShape.Boolean,
        SpecialType.System_Byte => TypeShape.Byte,
        SpecialType.System_SByte => TypeShape.SByte,
        SpecialType.System_Int16 => TypeShape.Int16,
        SpecialType.System_UInt16 => TypeShape.UInt16,
        SpecialType.System_Int32 => TypeShape.Int32,
        SpecialType.System_UInt32 => TypeShape.UInt32,
        SpecialType.System_Int64 => TypeShape.Int64,
        SpecialType.System_UInt64 => TypeShape.UInt64,
        SpecialType.System_Single => TypeShape.Single,
        SpecialType.System_Double => TypeShape.Double,
        SpecialType.System_Decimal => TypeShape.Decimal,
        SpecialType.System_String => TypeShape.String,
        SpecialType.System_DateTime => TypeShape.DateTime,
        _ when type is IArrayTypeSymbol { Rank: 1, ElementType.SpecialType: SpecialType.System_Byte } => TypeShape.Bytes,
        _ when IsMemoryType(type, ReadOnlyMemory) && ((INamedTypeSymbol)type).TypeArguments[0].SpecialType == SpecialType.System_Byte => TypeShape.ByteMemory,
        _ when Attributes.Is(type, "System", "Guid") => TypeShape.Guid,
        _ when Attributes.Is(type, "System", "DateTimeOffset") => TypeShape.DateTimeOffset,
        _ when Attributes.Is(type, "System", "TimeSpan") => TypeShape.TimeSpan,
        _ => null,
    };

    private static bool IsConverterFor(INamedTypeSymbol converter, ITypeSymbol type, bool allowFactory)
    {
        if (converter.IsAbstract || converter.IsUnboundGenericType ||
            !converter.InstanceConstructors.Any(static constructor => constructor.Parameters.IsEmpty && constructor.DeclaredAccessibility == Accessibility.Public)) return false;

        for (var current = converter; current is not null; current = current.BaseType)
        {
            if (Attributes.Is(current.OriginalDefinition, JsonSerialization, "JsonConverter`1")) return SymbolEqualityComparer.Default.Equals(current.TypeArguments[0], type);
            if (allowFactory && Attributes.Is(current, JsonSerialization, "JsonConverterFactory")) return true;
        }

        return false;
    }

    private bool CheckAttachment(ITypeSymbol type, AttributeData attribute, ISymbol owner)
    {
        if (maxAttachments <= 0)
        {
            diagnostics.Report(Diagnostics.AttachmentNotAllowed, owner, type.ToDisplayString(), contract);
            return false;
        }

        if (!_known.Add(type)) return true;
        var converter = Attributes.GetArgument(attribute, 1) as INamedTypeSymbol;
        if (converter is null || !IsConverterFor(converter, type, allowFactory: false) || !compilation.IsSymbolAccessibleWithin(converter, compilation.Assembly))
        {
            diagnostics.Report(Diagnostics.InvalidConverter, Attributes.GetLocation(attribute) ?? owner.Locations.FirstOrDefault(static location => location.IsInSource), converter?.ToDisplayString() ?? "null", type.ToDisplayString());
            return true;
        }

        var code = GetCode(type);
        _definitions[code] = new TypeDefinition { Code = code, Name = type.Name, Shape = TypeShape.Attachment, Documentation = Describe(GetSummary(type), type), Converter = GetCode(converter) };
        return true;
    }

    private void AddEnum(INamedTypeSymbol type)
    {
        CheckJsonAttributes(type, type, type);
        if (!Attributes.HasJson(type, "JsonConverterAttribute")) HasEnumWithoutConverter = true;
        var names = new HashSet<string>(StringComparer.Ordinal);
        var values = new List<EnumValueModel>();
        var numbers = IsSchema ? new HashSet<ulong>() : null;
        foreach (var field in type.GetMembers().OfType<IFieldSymbol>().Where(static field => field.HasConstantValue))
        {
            CheckJsonAttributes(field, type, type);
            var name = Attributes.GetEnumJsonName(field);
            if (numbers is not null && field.ConstantValue is { } number && !numbers.Add(Literals.ToBits(number)))
                Report(field, type, "each enum member needs a distinct value so the JSON name is unambiguous");
            if (!names.Add(name)) diagnostics.Report(Diagnostics.DuplicateJsonName, field, type.ToDisplayString(), name);
            if (name.Trim().Length != name.Length || name.Length == 0 || name.Contains(',')) Report(field, type, $"the JSON name '{name}' of a value cannot be empty, contain a comma, or begin or end with white space");
            values.Add(new EnumValueModel(field.Name, name, Describe(GetSummary(field), field)));
        }

        if (IsSchema && values.Count == 0) Report(type, type, "the enum must have at least one value");
        var code = GetCode(type);
        _definitions[code] = new TypeDefinition
        {
            Code = code,
            Name = type.Name,
            Shape = TypeShape.Enum,
            Documentation = Describe(GetSummary(type), type),
            Values = values.ToEquatableArray(),
            HasZero = type.GetMembers().OfType<IFieldSymbol>().Any(static field => field.HasConstantValue && Literals.ToBits(field.ConstantValue!) == 0),
            IsFlags = type.GetAttributes().Any(static attribute => Attributes.Is(attribute.AttributeClass, "System", "FlagsAttribute")),
        };
    }

    private void AddObject(INamedTypeSymbol type, bool hasDerivedTypes)
    {
        // The properties of its base classes are part of it
        for (var current = type; current is not null; current = current.BaseType) CheckJsonAttributes(current, current.WithNullableAnnotation(NullableAnnotation.NotAnnotated), current);
        foreach (var item in type.InstanceConstructors) CheckJsonAttributes(item, type, type);
        var documentation = Documentation.Of(type, cancellationToken);
        var isAbstract = type.IsAbstract || type.TypeKind == TypeKind.Interface;
        string? discriminator = null;
        var derivedTypes = new List<DerivedTypeModel>();
        if (hasDerivedTypes)
        {
            discriminator = Attributes.GetProperty(Attributes.FindJson(type, "JsonPolymorphicAttribute"), "TypeDiscriminatorPropertyName") as string ?? "$type";
            AddDerivedTypes(type, isAbstract, discriminator, derivedTypes);
        }
        else if (isAbstract)
        {
            Report(type, type, "an abstract type needs a [JsonDerivedType] for each type that it can be");
        }

        var allProperties = GetAllProperties(type);
        CheckHiddenMembers(type, allProperties);
        var properties = GetProperties(allProperties);
        var constructor = isAbstract ? null : GetConstructor(type, properties);
        var names = new HashSet<string>(StringComparer.Ordinal);
        var models = new List<PropertyModel>();
        foreach (var property in properties)
        {
            var parameter = constructor?.Parameters.FirstOrDefault(parameter => string.Equals(parameter.Name, property.Name, StringComparison.OrdinalIgnoreCase));
            var name = Attributes.GetJsonName(property);
            if (!names.Add(name)) diagnostics.Report(Diagnostics.DuplicateJsonName, property, type.ToDisplayString(), name);
            if (CheckProperty(property, parameter, constructor) is not { } model) continue;
            var summary = GetSummary(property);
            if (summary.Text.Length == 0) summary = summary.Or(documentation.GetParameter(property.Name));
            if (summary.Text.Length == 0 && !SymbolEqualityComparer.Default.Equals(type, property.ContainingType))
                summary = summary.Or(Documentation.Of(property.ContainingType, cancellationToken).GetParameter(property.Name));
            models.Add(model with { Name = property.Name, JsonName = name, Documentation = Describe(summary, property) });
        }

        var code = GetCode(type);
        _definitions[code] = new TypeDefinition
        {
            Code = code,
            Name = type.Name,
            Shape = TypeShape.Object,
            Documentation = Describe(documentation.Summary, type),
            Properties = models.ToEquatableArray(),
            Discriminator = discriminator,
            DerivedTypes = derivedTypes.ToEquatableArray(),
        };
    }

    private void AddDerivedTypes(INamedTypeSymbol type, bool isAbstract, string discriminator, List<DerivedTypeModel> result)
    {
        if (!isAbstract) Report(type, type, "a type with [JsonDerivedType] must be abstract or an interface");
        var values = new HashSet<string>(StringComparer.Ordinal);
        var types = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var attribute in type.GetAttributes().Where(static attribute => Attributes.Is(attribute.AttributeClass, JsonSerialization, "JsonDerivedTypeAttribute")))
        {
            if (Attributes.GetArgument(attribute, 0) is not INamedTypeSymbol derived) continue;
            if (derived.IsAbstract || derived.TypeKind == TypeKind.Interface) Report(type, derived, "a derived type cannot be abstract or an interface");
            if (!types.Add(derived)) Report(type, derived, "a derived type cannot be registered more than once");
            var value = attribute.ConstructorArguments.Length > 1 ? Literals.ToJson(attribute.ConstructorArguments[1]) : "null";
            if (value == "null") Report(type, derived, "its [JsonDerivedType] needs the text or the number that identifies it");
            else if (!values.Add(value)) Report(type, derived, $"another [JsonDerivedType] also has the value {value}");
            if (!compilation.HasImplicitConversion(derived, type)) Report(type, derived, $"it does not derive from '{type.ToDisplayString()}'");
            if (Check(derived, type) is not { } reference) continue;
            foreach (var property in GetProperties(GetAllProperties(derived)).Where(property => Attributes.GetJsonName(property) == discriminator))
                diagnostics.Report(Diagnostics.DuplicateJsonName, property, derived.ToDisplayString(), discriminator);
            result.Add(new DerivedTypeModel(reference.Code, value));
        }

        if (result.Count == 0) Report(type, type, "it needs a [JsonDerivedType] for each type that it can be");
    }

    private PropertyModel? CheckProperty(IPropertySymbol property, IParameterSymbol? parameter, IMethodSymbol? constructor)
    {
        if (property.IsIndexer)
        {
            Report(property, property.Type, "an indexer has no JSON");
            return null;
        }

        CheckJsonAttributes(property, property.Type, property.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : property.Type);
        var hasRequired = property.IsRequired && !(constructor?.GetAttributes().Any(static attribute => Attributes.Is(attribute.AttributeClass, "System.Diagnostics.CodeAnalysis", "SetsRequiredMembersAttribute")) ?? false);
        var isRequired = hasRequired || Attributes.HasJson(property, "JsonRequiredAttribute") || parameter is { HasExplicitDefaultValue: false };
        var condition = GetIgnoreCondition(property);
        if (condition is IgnoreWhenWriting or IgnoreWhenReading) Report(property, property.Type, "a member that is only read or only written gets lost");
        if (condition == IgnoreWhenWritingNull && property.Type.IsValueType && property.Type.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T) Report(property, property.Type, "WhenWritingNull is not possible for a type that cannot be null");
        var canBeOmitted = condition is IgnoreWhenWritingDefault or IgnoreWhenWritingNull;
        if (isRequired && canBeOmitted) Report(property, property.Type, "a required member cannot be left out with [JsonIgnore]");
        if (property.GetMethod?.DeclaredAccessibility != Accessibility.Public) Report(property, property.Type, $"the property '{property.Name}' needs a public getter, or a [JsonIgnore]");
        if (constructor is not null && parameter is null && property.SetMethod?.DeclaredAccessibility != Accessibility.Public)
            Report(property, property.Type, $"the property '{property.Name}' has no public setter and is not a parameter of the constructor, so its value gets lost: add one of them, or a [JsonIgnore]");
        if (_losesInitialValues && constructor is not null && parameter is null && !isRequired && property.SetMethod is { IsInitOnly: true } && HasInitialValue(property))
            Report(property, property.Type, $"System.Text.Json before .NET 11 ignores the initial value of the init property '{property.Name}' when the member is missing: use set, or a constructor parameter with a default value");
        if (Check(property.Type, property) is not { } type) return null;
        // SchemaParser reads the parameter together with its limits and checks the default there.
        var defaultValue = !IsSchema && parameter is { HasExplicitDefaultValue: true } ? Literals.GetDefault(parameter, type) : null;
        if (type.Shape == TypeShape.Enum && defaultValue is { Json: null }) Report(property, property.Type, $"the enum does not have the default value of '{property.Name}', so JSON has no text for it");
        return new PropertyModel
        {
            Type = type,
            IsRequired = isRequired,
            CanBeOmitted = canBeOmitted,
            DefaultJson = defaultValue?.Json,
        };
    }

    /// <summary>Gets whether a property has an initial value in the source. One of a compiled assembly does not show it.</summary>
    private bool HasInitialValue(IPropertySymbol property)
    {
        foreach (var reference in property.DeclaringSyntaxReferences)
        {
            var value = reference.GetSyntax(cancellationToken) switch
            {
                PropertyDeclarationSyntax declaration => declaration.Initializer?.Value,
                // On an inherited positional property the base parameter sets the initial value.
                ParameterSyntax parameter when IsSchema => parameter.Default?.Value,
                _ => null,
            };
            if (value is null) continue;

            // "= null!" and "= default!" only calm the compiler: a missing member gives the same value
            while (value is PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression } suppression) value = suppression.Operand;
            return value.Kind() is not (SyntaxKind.NullLiteralExpression or SyntaxKind.DefaultLiteralExpression);
        }

        return false;
    }

    /// <summary>
    /// Reports each attribute of <c>System.Text.Json</c> that is not known here, because it can change the JSON to something that the description of the contract does not say.
    /// So an attribute that a later version of .NET adds is an error, and does not change a contract unnoticed.
    /// </summary>
    /// <param name="symbol">What has the attributes: a type, a property, a constructor or a value of an enum.</param>
    /// <param name="type">The type for the message.</param>
    /// <param name="valueType">The type of the value: an enum can have a converter that writes it as text.</param>
    private void CheckJsonAttributes(ISymbol symbol, ITypeSymbol type, ITypeSymbol valueType)
    {
        foreach (var attribute in symbol.GetAttributes())
        {
            if (Attributes.IsOrDerivesFromJson(attribute.AttributeClass) && !IsKnown(attribute, symbol, valueType))
                Report(symbol, type, $"[{attribute.AttributeClass!.Name.Replace("Attribute", "")}] changes the JSON in a way that the description of the {(IsSchema ? "schema" : "contract")} does not say");
        }
    }

    /// <summary>Gets whether the checks and the models handle an attribute. One that derives from it can do anything, whatever its arguments are.</summary>
    private static bool IsKnown(AttributeData attribute, ISymbol symbol, ITypeSymbol valueType)
    {
        if (!Attributes.Is(attribute.AttributeClass, JsonSerialization, attribute.AttributeClass!.MetadataName)) return false;
        switch (attribute.AttributeClass.MetadataName)
        {
            case "JsonPropertyNameAttribute" or "JsonRequiredAttribute" or "JsonIncludeAttribute" or "JsonPropertyOrderAttribute" or "JsonConstructorAttribute" or "JsonDerivedTypeAttribute" or "JsonStringEnumMemberNameAttribute":
                return true;
            case "JsonIgnoreAttribute":
                return symbol is IPropertySymbol;
            case "JsonPolymorphicAttribute":
                return attribute.NamedArguments.All(static argument => argument.Key == "TypeDiscriminatorPropertyName");
            case "JsonConverterAttribute":
                var converter = (Attributes.GetArgument(attribute, 0) as INamedTypeSymbol)?.OriginalDefinition;
                return valueType.TypeKind == TypeKind.Enum && (Attributes.Is(converter, JsonSerialization, "JsonStringEnumConverter") || Attributes.Is(converter, JsonSerialization, "JsonStringEnumConverter`1"));
            default:
                return false;
        }
    }

    /// <summary>Gets the constructor that <c>System.Text.Json</c> uses.</summary>
    private IMethodSymbol? GetConstructor(INamedTypeSymbol type, List<IPropertySymbol> properties)
    {
        var attributed = type.InstanceConstructors.Where(static constructor => Attributes.HasJson(constructor, "JsonConstructorAttribute")).ToArray();
        if (attributed.Length > 1 || attributed.Any(static constructor => constructor.DeclaredAccessibility != Accessibility.Public))
        {
            Report(type, type, "it can only have one [JsonConstructor], which must be public");
            return null;
        }

        var constructors = type.InstanceConstructors.Where(static constructor => constructor.DeclaredAccessibility == Accessibility.Public).ToArray();
        var result = attributed.FirstOrDefault() ?? constructors.FirstOrDefault(static constructor => constructor.Parameters.IsEmpty) ?? (constructors.Length == 1 ? constructors[0] : null);
        if (result is null)
        {
            Report(type, type, "it needs a public constructor without parameters, only one public constructor, or a public [JsonConstructor]");
            return null;
        }

        foreach (var parameter in result.Parameters)
        {
            var property = properties.FirstOrDefault(property => string.Equals(property.Name, parameter.Name, StringComparison.OrdinalIgnoreCase));
            if (property is null || !SymbolEqualityComparer.Default.Equals(property.Type, parameter.Type)) Report(parameter, parameter.Type, $"the constructor parameter '{parameter.Name}' needs a property with the same name and type");
            else if (IsSchema && parameter.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken) is ParameterSyntax { Parent.Parent: TypeDeclarationSyntax } &&
                !property.Locations.Any(location => parameter.Locations.Contains(location)))
                Report(parameter, parameter.Type, "a positional parameter must declare its own property so the generator can see which value it sets");
        }

        return result;
    }

    private void CheckHiddenMembers(INamedTypeSymbol type, List<IPropertySymbol> properties)
    {
        foreach (var group in properties.GroupBy(static property => property.Name, StringComparer.Ordinal))
        {
            if (group.Select(GetFirstDeclaration).Distinct(SymbolEqualityComparer.Default).Skip(1).Any()) Report(group.First(), type, $"the property '{group.Key}' hides one of a base class");
        }

        foreach (var property in properties)
        {
            if (Attributes.HasJson(property, "JsonIncludeAttribute") && (property.DeclaredAccessibility != Accessibility.Public || property.GetMethod?.DeclaredAccessibility != Accessibility.Public))
                Report(property, property.Type, "[JsonInclude] is only possible for a public property");
        }

        for (var current = type; current is not null; current = current.BaseType)
        {
            foreach (var field in current.GetMembers().OfType<IFieldSymbol>().Where(static field => !field.IsStatic && Attributes.HasJson(field, "JsonIncludeAttribute")))
                Report(field, field.Type, "[JsonInclude] is not possible for a field, use a public property");
        }
    }

    private static IPropertySymbol GetFirstDeclaration(IPropertySymbol property)
    {
        while (property.OverriddenProperty is { } overridden) property = overridden;
        return property;
    }

    /// <summary>Gets the public properties, without those that another one overrides or hides.</summary>
    public static List<IPropertySymbol> GetProperties(List<IPropertySymbol> properties) =>
        properties.Where(static property => property.DeclaredAccessibility == Accessibility.Public).GroupBy(static property => property.Name, StringComparer.Ordinal).Select(static group => group.First()).ToList();

    /// <summary>Gets the properties that <c>System.Text.Json</c> sees, those of the type before those of its base classes.</summary>
    public static List<IPropertySymbol> GetAllProperties(INamedTypeSymbol type)
    {
        var result = new List<IPropertySymbol>();
        var ignoredVirtuals = new Dictionary<string, ITypeSymbol>(StringComparer.Ordinal);
        for (var current = type; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
        {
            foreach (var property in current.GetMembers().OfType<IPropertySymbol>())
            {
                if (property.IsStatic || (property.DeclaredAccessibility != Accessibility.Public && !Attributes.HasJson(property, "JsonIncludeAttribute"))) continue;

                // System.Text.Json matches virtual properties by C# name and type, even if the derived property uses new instead of override.
                var isVirtual = property.IsVirtual || property.IsOverride || property.IsAbstract;
                if (GetIgnoreCondition(property) == IgnoreAlways)
                {
                    if (isVirtual) ignoredVirtuals[property.Name] = property.Type;
                    continue;
                }

                if (isVirtual && ignoredVirtuals.TryGetValue(property.Name, out var ignoredType) && SymbolEqualityComparer.Default.Equals(ignoredType, property.Type)) continue;
                result.Add(property);
            }
        }

        return result;
    }

    private static int? GetIgnoreCondition(IPropertySymbol property) =>
        Attributes.FindJson(property, "JsonIgnoreAttribute") is { } attribute ? Attributes.GetProperty(attribute, "Condition") as int? ?? IgnoreAlways : null;

    private Description GetSummary(ISymbol symbol) => Documentation.Of(symbol, cancellationToken).Summary;

    /// <summary>Remembers a type or a member without a description. For a schema this is an error of <see cref="SchemaParser"/>, and nobody can describe an enum of .NET.</summary>
    private Description Describe(Description description, ISymbol symbol)
    {
        var type = symbol as ITypeSymbol ?? symbol.ContainingType;
        if (IsSchema || type is INamedTypeSymbol named && IsFromSystem(named)) return description;
        var isPositional = symbol.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken) is ParameterSyntax;
        var name = isPositional || symbol is ITypeSymbol ? type.Name : $"{type.Name}.{symbol.Name}";
        return diagnostics.CheckDescription(description, symbol, name, isPositional ? $"<param name=\"{symbol.Name}\">" : "<summary>");
    }
}
