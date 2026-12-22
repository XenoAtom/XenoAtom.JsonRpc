// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace XenoAtom.JsonRpc.Generators;

/// <summary>
/// Checks the <c>JsonSerializerContext</c> of a contract. Its code comes from the generator of <c>System.Text.Json</c>, which this one cannot see, so only its attributes count.
/// </summary>
internal sealed class ContextChecker(Compilation compilation, string contract, AttributeData contractAttribute, DiagnosticBag diagnostics)
{
    private const string JsonSerialization = "System.Text.Json.Serialization";

    /// <param name="types">The types that need the context.</param>
    /// <param name="hasEnum">Whether they contain an enum that needs a context that writes it as text.</param>
    /// <returns>The context in C#, or null when there is none or it is not valid.</returns>
    public string? Check(List<ITypeSymbol> types, bool hasEnum)
    {
        var location = Attributes.GetLocation(contractAttribute);
        if (Attributes.GetProperty(contractAttribute, "Json") is not INamedTypeSymbol context)
        {
            diagnostics.Report(Diagnostics.MissingContext, location, contract, string.Join(" ", types.Select(type => GetLine(type, null))));
            return null;
        }

        if (!Attributes.IsOrDerivesFrom(context.BaseType, JsonSerialization, "JsonSerializerContext") || context.IsGenericType || !compilation.IsSymbolAccessibleWithin(context, compilation.Assembly))
        {
            diagnostics.Report(Diagnostics.InvalidContext, location, context.ToDisplayString());
            return null;
        }

        // The context of another assembly has no place in the project
        var contextLocation = context.Locations.FirstOrDefault(static item => item.IsInSource) ?? location;
        var lines = context.GetAttributes().Where(static attribute => Attributes.Is(attribute.AttributeClass, JsonSerialization, "JsonSerializableAttribute")).ToArray();
        var known = new HashSet<ITypeSymbol>(lines.Select(static line => Attributes.GetArgument(line, 0)).OfType<ITypeSymbol>(), SymbolEqualityComparer.Default);
        foreach (var type in types.Where(type => !known.Contains(type)))
            diagnostics.Report(Diagnostics.MissingSerializable, contextLocation, contract, type.ToDisplayString(), GetLine(type, context), context.ToDisplayString());

        foreach (var problem in GetOptionProblems(context, lines, hasEnum)) diagnostics.Report(Diagnostics.ContextOptions, contextLocation, context.ToDisplayString(), problem);
        return TypeChecker.GetCode(context);
    }

    /// <summary>Gets the line to add, with the type as it is written at the place of the context.</summary>
    private string GetLine(ITypeSymbol type, INamedTypeSymbol? context)
    {
        // Without the '?' of reference types: it makes no difference there, and is a warning in a project without nullable annotations.
        const SymbolDisplayMiscellaneousOptions nullable = SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier;
        var name = context?.DeclaringSyntaxReferences.FirstOrDefault() is { } reference
            ? type.ToMinimalDisplayString(compilation.GetSemanticModel(reference.SyntaxTree), reference.Span.Start, SymbolDisplayFormat.MinimallyQualifiedFormat.RemoveMiscellaneousOptions(nullable))
            : type.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat.RemoveMiscellaneousOptions(nullable));
        return $"[JsonSerializable(typeof({name}))]";
    }

    private static IEnumerable<string> GetOptionProblems(INamedTypeSymbol context, AttributeData[] lines, bool hasEnum)
    {
        const int camelCase = 1;     // JsonKnownNamingPolicy.CamelCase
        const int web = 1;           // JsonSerializerDefaults.Web, which also uses camelCase
        const int serialization = 2; // JsonSourceGenerationMode.Serialization

        var options = Attributes.FindJson(context, "JsonSourceGenerationOptionsAttribute");
        var naming = Attributes.GetProperty(options, "PropertyNamingPolicy") ?? (Attributes.GetArgument(options, 0) is web ? camelCase : null);
        if (naming is not camelCase) yield return "[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]";
        if (hasEnum && Attributes.GetProperty(options, "UseStringEnumConverter") is not true) yield return "[JsonSourceGenerationOptions(UseStringEnumConverter = true)], because the contract has enums";
        foreach (var name in new[] { "IncludeFields", "IgnoreReadOnlyFields", "IgnoreReadOnlyProperties" })
        {
            if (Attributes.GetProperty(options, name) is true) yield return $"'{name}' is not possible";
        }

        if (Attributes.GetProperty(options, "DefaultIgnoreCondition") is not (null or 0)) yield return "'DefaultIgnoreCondition' is not possible, use [JsonIgnore] on a property";
        if (Attributes.GetProperty(options, "GenerationMode") is serialization || lines.Any(static line => Attributes.GetProperty(line, "GenerationMode") is serialization))
            yield return "'GenerationMode' cannot be only 'Serialization', because the types are also read";
    }
}
