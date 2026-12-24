// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace XenoAtom.JsonRpc.Generators;

/// <summary>
/// Checks the <c>JsonSerializerContext</c> of a contract or of a schema. Its code comes from the generator of <c>System.Text.Json</c>, which this one cannot see, so only its attributes count.
/// </summary>
/// <param name="compilation">The project.</param>
/// <param name="kind">What has the context, for the messages: <c>contract</c> or <c>schema</c>.</param>
/// <param name="name">Its name.</param>
/// <param name="attribute">Its attribute, with the property <c>Json</c>.</param>
/// <param name="diagnostics">Gets the errors.</param>
internal sealed class ContextChecker(Compilation compilation, string kind, string name, AttributeData attribute, DiagnosticBag diagnostics)
{
    private const string JsonSerialization = "System.Text.Json.Serialization";

    private readonly string _owner = $"{kind} '{name}'";

    /// <param name="types">The types that need the context.</param>
    /// <param name="hasEnum">Whether they contain an enum that needs a context that writes it as text.</param>
    /// <returns>The context in C#, or null when there is none or it is not valid.</returns>
    public string? Check(List<ITypeSymbol> types, bool hasEnum)
    {
        var location = Attributes.GetLocation(attribute);
        if (Attributes.GetProperty(attribute, "Json") is not INamedTypeSymbol context)
        {
            diagnostics.Report(Diagnostics.MissingContext, location, _owner, string.Join(" ", types.Select(type => GetLine(type, null))));
            return null;
        }

        if (!Attributes.IsOrDerivesFrom(context.BaseType, JsonSerialization, "JsonSerializerContext") || context.IsGenericType || !compilation.IsSymbolAccessibleWithin(context, compilation.Assembly))
        {
            diagnostics.Report(Diagnostics.InvalidContext, location, context.ToDisplayString(), kind);
            return null;
        }

        // The context of another project has no place in this one, also when an IDE has it open and gives its source
        var contextLocation = context.Locations.FirstOrDefault(item => item.SourceTree is { } tree && compilation.ContainsSyntaxTree(tree)) ?? location;
        var lines = context.GetAttributes().Where(static attribute => Attributes.Is(attribute.AttributeClass, JsonSerialization, "JsonSerializableAttribute")).ToArray();
        var known = new HashSet<ITypeSymbol>(lines.Select(static line => Attributes.GetArgument(line, 0)).OfType<ITypeSymbol>(), SymbolEqualityComparer.Default);
        foreach (var type in types.Where(type => !known.Contains(type)))
            diagnostics.Report(Diagnostics.MissingSerializable, contextLocation, _owner, type.ToDisplayString(), GetLine(type, context), context.ToDisplayString());

        foreach (var problem in GetOptionProblems(context, lines, hasEnum)) diagnostics.Report(Diagnostics.ContextOptions, contextLocation, context.ToDisplayString(), kind, problem);
        return TypeChecker.GetCode(context);
    }

    /// <summary>Gets the line to add, with the type as it is written at the place of the context.</summary>
    private string GetLine(ITypeSymbol type, INamedTypeSymbol? context)
    {
        // Without the '?' of reference types: it makes no difference there, and is a warning in a project without nullable annotations.
        const SymbolDisplayMiscellaneousOptions nullable = SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier;
        var name = context?.DeclaringSyntaxReferences.FirstOrDefault() is { } reference && compilation.ContainsSyntaxTree(reference.SyntaxTree)
            ? type.ToMinimalDisplayString(compilation.GetSemanticModel(reference.SyntaxTree), reference.Span.Start, SymbolDisplayFormat.MinimallyQualifiedFormat.RemoveMiscellaneousOptions(nullable))
            : type.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat.RemoveMiscellaneousOptions(nullable));
        return $"[JsonSerializable(typeof({name}))]";
    }

    // An option of a later version of .NET that is not here is an error, and does not change a contract unnoticed.
    private static readonly HashSet<string> s_knownOptions = new(StringComparer.Ordinal)
    {
        // Checked below
        "PropertyNamingPolicy", "UseStringEnumConverter", "GenerationMode",
        // JsonRpcTypes sets them itself, whatever the context says
        "AllowDuplicateProperties", "AllowOutOfOrderMetadataProperties", "NumberHandling", "PropertyNameCaseInsensitive", "RespectNullableAnnotations", "RespectRequiredConstructorParameters", "UnmappedMemberHandling",
        // The reader and the writer of a message have their own settings
        "AllowTrailingCommas", "DefaultBufferSize", "IndentCharacter", "IndentSize", "NewLine", "ReadCommentHandling", "WriteIndented",
        // Only for object, which no contract can have
        "UnknownTypeHandling",
    };

    /// <summary>Gets whether a value is 0, false, null or an empty array, which are the default values of all options that are not known here.</summary>
    private static bool IsDefault(TypedConstant value) =>
        value.IsNull || (value.Kind == TypedConstantKind.Array ? value.Values.IsEmpty : value.Value is false or 0);

    private IEnumerable<string> GetOptionProblems(INamedTypeSymbol context, AttributeData[] lines, bool hasEnum)
    {
        const int camelCase = 1;     // JsonKnownNamingPolicy.CamelCase
        const int web = 1;           // JsonSerializerDefaults.Web, which also uses camelCase
        const int serialization = 2; // JsonSourceGenerationMode.Serialization

        var options = Attributes.FindJson(context, "JsonSourceGenerationOptionsAttribute");
        var naming = Attributes.GetProperty(options, "PropertyNamingPolicy") ?? (Attributes.GetArgument(options, 0) is web ? camelCase : null);
        if (naming is not camelCase) yield return "[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]";
        if (hasEnum && Attributes.GetProperty(options, "UseStringEnumConverter") is not true) yield return $"[JsonSourceGenerationOptions(UseStringEnumConverter = true)], because the {kind} has enums";
        foreach (var option in options?.NamedArguments ?? [])
        {
            if (!s_knownOptions.Contains(option.Key) && !IsDefault(option.Value))
                yield return $"'{option.Key}' is not possible, because it changes the JSON in a way that the description of the {kind} does not say{(option.Key == "DefaultIgnoreCondition" ? ". Use [JsonIgnore] on a property" : "")}";
        }

        if (Attributes.GetProperty(options, "GenerationMode") is serialization || lines.Any(static line => Attributes.GetProperty(line, "GenerationMode") is serialization))
            yield return "'GenerationMode' cannot be only 'Serialization', because the types are also read";
    }
}
