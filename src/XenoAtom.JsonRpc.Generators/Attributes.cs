// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using Microsoft.CodeAnalysis;

namespace XenoAtom.JsonRpc.Generators;

/// <summary>
/// Finds types and attributes, and reads their arguments. Code that is half typed can have any of them missing.
/// </summary>
internal static class Attributes
{
    /// <summary>The namespace of the attributes of this library.</summary>
    public const string Library = "XenoAtom.JsonRpc";
    private const string JsonSerialization = "System.Text.Json.Serialization";

    /// <summary>Checks the name of a type that is not nested.</summary>
    public static bool Is(ITypeSymbol? type, string containingNamespace, string metadataName) =>
        type is INamedTypeSymbol { ContainingType: null } named && named.MetadataName == metadataName && named.ContainingNamespace?.ToDisplayString() == containingNamespace;

    /// <summary>Checks whether a type is another one, or derives from it.</summary>
    public static bool IsOrDerivesFrom(ITypeSymbol? type, string containingNamespace, string metadataName)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (Is(current, containingNamespace, metadataName)) return true;
        }

        return false;
    }

    /// <summary>Checks whether a type is one of <c>System.Text.Json.Serialization</c>, or derives from one.</summary>
    public static bool IsOrDerivesFromJson(ITypeSymbol? type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.ContainingNamespace?.ToDisplayString() == JsonSerialization) return true;
        }

        return false;
    }

    /// <summary>Gets the attributes of this library, and those that derive from them.</summary>
    public static IEnumerable<AttributeData> FindAll(ISymbol symbol, string name) =>
        symbol.GetAttributes().Where(attribute => IsOrDerivesFrom(attribute.AttributeClass, Library, name));

    /// <summary>Gets an attribute of this library from which no other one derives, or null.</summary>
    public static AttributeData? Find(ISymbol symbol, string name) => symbol.GetAttributes().FirstOrDefault(attribute => Is(attribute.AttributeClass, Library, name));

    /// <summary>
    /// Gets the attributes of a type that this declaration of it has to read: a partial type has several declarations, and only the one with the first attribute counts.
    /// </summary>
    /// <returns>All such attributes of the type, or none when another declaration reads them, or when the compiler reports the first one, for example while its arguments are typed.</returns>
    public static AttributeData[] FindAt(SyntaxNode declaration, ISymbol symbol, string name)
    {
        var attributes = FindAll(symbol, name).ToArray();
        return attributes.Length > 0 && attributes[0] is { AttributeConstructor: not null, ApplicationSyntaxReference: { } reference } && reference.SyntaxTree == declaration.SyntaxTree && declaration.Span.Contains(reference.Span) ? attributes : [];
    }

    /// <summary>Gets an attribute of <c>System.Text.Json.Serialization</c>.</summary>
    public static AttributeData? FindJson(ISymbol symbol, string name) =>
        symbol.GetAttributes().FirstOrDefault(attribute => Is(attribute.AttributeClass, JsonSerialization, name));

    /// <summary>Gets whether a symbol has an attribute of <c>System.Text.Json.Serialization</c>.</summary>
    public static bool HasJson(ISymbol symbol, string name) => FindJson(symbol, name) is not null;

    /// <summary>Gets the value of an argument. An array and code with an error have none.</summary>
    public static object? GetValue(TypedConstant constant) => constant.Kind is TypedConstantKind.Array or TypedConstantKind.Error ? null : constant.Value;

    /// <summary>Gets the value of an argument of the constructor by its position.</summary>
    public static object? GetArgument(AttributeData? attribute, int index) =>
        attribute is not null && index < attribute.ConstructorArguments.Length ? GetValue(attribute.ConstructorArguments[index]) : null;

    /// <summary>Gets the value of an argument of the constructor by the name of its parameter.</summary>
    /// <returns>Whether the constructor has the parameter.</returns>
    public static bool TryGetArgument(AttributeData attribute, string parameter, out object? value)
    {
        var parameters = attribute.AttributeConstructor?.Parameters ?? [];
        for (var i = 0; i < parameters.Length; i++)
        {
            if (parameters[i].Name != parameter) continue;
            value = GetArgument(attribute, i);
            return true;
        }

        value = null;
        return false;
    }

    /// <summary>Gets the value of a property that an attribute sets, or null.</summary>
    public static object? GetProperty(AttributeData? attribute, string name)
    {
        if (attribute is null) return null;
        foreach (var argument in attribute.NamedArguments)
        {
            if (argument.Key == name) return GetValue(argument.Value);
        }

        return null;
    }

    /// <summary>Gets the name of an enum value in JSON.</summary>
    public static string GetEnumJsonName(IFieldSymbol field) => GetArgument(FindJson(field, "JsonStringEnumMemberNameAttribute"), 0) as string ?? field.Name;

    /// <summary>Gets the name of a property in JSON. The context of a contract always uses camelCase.</summary>
    public static string GetJsonName(IPropertySymbol property) => GetArgument(FindJson(property, "JsonPropertyNameAttribute"), 0) as string ?? Names.ToCamelCase(property.Name);

    /// <summary>Gets the place of an attribute in the project, or null.</summary>
    public static Location? GetLocation(AttributeData attribute) =>
        attribute.ApplicationSyntaxReference is { } reference ? Location.Create(reference.SyntaxTree, reference.Span) : null;
}
