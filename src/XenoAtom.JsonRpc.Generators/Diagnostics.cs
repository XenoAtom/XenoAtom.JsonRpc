// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace XenoAtom.JsonRpc.Generators;

/// <summary>
/// The errors and messages of the generator.
/// </summary>
internal static class Diagnostics
{
    public static readonly DiagnosticDescriptor InvalidName = Error("JRPC001", "Invalid name", "'{0}' is not a valid name for a {1}: it has 1 to 128 of the characters a-z, A-Z, 0-9, '_', '-' and '.', and does not start with '.' or '-'");
    public static readonly DiagnosticDescriptor InvalidVersion = Error("JRPC001", "Invalid version", "The version {0}.{1} of the contract '{2}' is not valid: the major version starts with 1, the minor version with 0");
    public static readonly DiagnosticDescriptor UnreadableAttribute = Error("JRPC001", "Unreadable attribute", "The constructor of '{0}' needs a parameter '{1}': the generator cannot find the value otherwise");
    public static readonly DiagnosticDescriptor ChangedArgument = Error("JRPC001", "Unreadable attribute", "The constructor of '{0}' must pass its parameter '{1}' unchanged to the parameter '{1}' of its base: the generator reads the value where the attribute is used, and does not run the constructor");
    public static readonly DiagnosticDescriptor PropertySetInConstructor = Error("JRPC001", "Unreadable attribute", "The constructor of '{0}' cannot set '{1}', because the generator does not run it: set '{1}' where the attribute is used");
    public static readonly DiagnosticDescriptor KeywordWithInitialValue = Error("JRPC001", "Unreadable attribute", "'{1}.{0}' cannot have an initializer. Set the keyword where you use the attribute");
    public static readonly DiagnosticDescriptor DuplicateMethod = Error("JRPC002", "Two methods with the same name", "The contract has more than one method with the name '{0}'");
    public static readonly DiagnosticDescriptor DuplicateContract = Error("JRPC002", "Two contracts with the same name", "The project has more than one contract with the name '{0}' and this version. Upper and lower case make no difference, because each contract has a file with its description");
    public static readonly DiagnosticDescriptor InvalidContract = Error("JRPC003", "Interface that cannot be a contract", "'{0}' cannot be a contract: {1}");
    public static readonly DiagnosticDescriptor UnsupportedMember = Error("JRPC003", "Not possible in a contract", "'{0}' is not possible in a contract: {1}");
    public static readonly DiagnosticDescriptor CancellationToken = Error("JRPC004", "CancellationToken expected", "The last parameter of '{0}' must be a CancellationToken, and no other one can be");
    public static readonly DiagnosticDescriptor UnsupportedType = Error("JRPC005", "Type not allowed in a contract", "The type '{0}' is not allowed in a contract: {1}");
    public static readonly DiagnosticDescriptor DuplicateJsonName = Error("JRPC006", "Two members with the same JSON name", "'{0}' has more than one member with the JSON name '{1}'");
    public static readonly DiagnosticDescriptor MissingSerializable = Error("JRPC007", "Missing [JsonSerializable]", "The {0} uses the type '{1}': add {2} to '{3}'");
    public static readonly DiagnosticDescriptor MissingContext = Error("JRPC007", "Missing JsonSerializerContext", "The {0} needs a JsonSerializerContext: set Json = typeof(...) in its attribute to one with {1}");
    public static readonly DiagnosticDescriptor InvalidContext = Error("JRPC007", "Invalid JsonSerializerContext", "'{0}' cannot be the Json of a {1}: it must derive from JsonSerializerContext, be public or internal, and not be generic");
    public static readonly DiagnosticDescriptor ContextOptions = Error("JRPC008", "JsonSerializerContext with other settings", "The context '{0}' of a {1} needs other settings: {2}");
    public static readonly DiagnosticDescriptor AttachmentNotAllowed = Error("JRPC009", "Attachment in a contract without attachments", "'{0}' is an attachment, so the contract '{1}' needs a MaxAttachments above 0");
    public static readonly DiagnosticDescriptor InvalidConverter = Error("JRPC009", "Invalid converter of an attachment", "'{0}' cannot be the converter of the attachment '{1}': it must derive from JsonConverter<{1}>, not be abstract, and have a public constructor without parameters");
    public static readonly DiagnosticDescriptor OneWayWithResult = Error("JRPC010", "[OneWay] with a result", "'{0}' has a [OneWay], so it gets no answer and must return Task or ValueTask");
    public static readonly DiagnosticDescriptor InvalidObject = Error("JRPC011", "Object with a connection of its own that is not possible", "'{0}' is an object with a connection of its own: {1}");
    public static readonly DiagnosticDescriptor DuplicateSchema = Error("JRPC002", "Two schemas with the same name", "The project has more than one schema named '{0}'. Schema file names must be unique even on a case-insensitive file system");
    public static readonly DiagnosticDescriptor InvalidSchema = Error("JRPC012", "Class that cannot have a schema", "'{0}' cannot have a schema: {1}");
    public static readonly DiagnosticDescriptor MissingDescription = Error("JRPC013", "Missing description", "'{0}' needs a <summary> for the schema '{1}'. For a positional parameter, use <param> on the record");
    public static readonly DiagnosticDescriptor UnsupportedSchemaType = Error("JRPC014", "Type not allowed in a schema", "The type '{0}' is not allowed in a schema: {1}");
    public static readonly DiagnosticDescriptor InvalidDefault = Error("JRPC015", "Invalid default value", "The default value of '{0}' is invalid: {1}");
    public static readonly DiagnosticDescriptor InvalidLimit = Error("JRPC016", "Invalid limit, keyword or replacement", "[{0}] is invalid on '{1}': {2}");

    /// <summary>Not a warning: a build that treats warnings as errors must not fail with a new version of this library. A project can make it one.</summary>
    public static readonly DiagnosticDescriptor MissingContractDescription = new("JRPC017", "Missing description in a contract", "'{0}' needs a {1} for the description of the contract{2}", Category, DiagnosticSeverity.Info, isEnabledByDefault: true);

    private const string Category = "XenoAtom.JsonRpc";

    private static DiagnosticDescriptor Error(string id, string title, string message) => new(id, title, message, Category, DiagnosticSeverity.Error, isEnabledByDefault: true);
}

/// <summary>
/// An error or a message that compares by value.
/// </summary>
internal sealed record DiagnosticModel(DiagnosticDescriptor Descriptor, LocationModel? Location, EquatableArray<string> Arguments)
{
    public Diagnostic ToDiagnostic() => Diagnostic.Create(Descriptor, Location?.ToLocation(), Arguments.ToArray<object>());
}

/// <summary>
/// A place in a file. A <see cref="Microsoft.CodeAnalysis.Location"/> would keep the whole syntax tree.
/// </summary>
internal sealed record LocationModel(string Path, TextSpan Span, LinePositionSpan Lines)
{
    public Location ToLocation() => Location.Create(Path, Span, Lines);

    public static LocationModel? From(Location? location) =>
        location?.SourceTree is { } tree ? new LocationModel(tree.FilePath, location.SourceSpan, location.GetLineSpan().Span) : null;
}

/// <summary>
/// Collects the errors and the missing descriptions of one contract or schema.
/// </summary>
internal sealed class DiagnosticBag
{
    private readonly List<DiagnosticModel> _items = [];
    private readonly List<MissingDescription> _missingDescriptions = [];

    public int Count => _items.Count;

    /// <summary>Gets or sets the place for errors that have none in the project: the current method.</summary>
    public Location? Fallback { get; set; }

    public void Report(DiagnosticDescriptor descriptor, ISymbol? symbol, params string[] arguments) =>
        Report(descriptor, symbol?.Locations.FirstOrDefault(static location => location.IsInSource), arguments);

    public void Report(DiagnosticDescriptor descriptor, Location? location, params string[] arguments) => _items.Add(Create(descriptor, location, arguments));

    private DiagnosticModel Create(DiagnosticDescriptor descriptor, Location? location, params string[] arguments) =>
        new(descriptor, LocationModel.From(location ?? Fallback), new EquatableArray<string>(arguments));

    /// <summary>Remembers that something has no description in the source. This is no error.</summary>
    /// <param name="description">Its description.</param>
    /// <param name="symbol">What it describes.</param>
    /// <param name="name">The name of the symbol that needs the element.</param>
    /// <param name="element">The element that is missing.</param>
    /// <returns>The same description.</returns>
    public Description CheckDescription(Description description, ISymbol symbol, string name, string element)
    {
        if (description.Text.Length > 0) return description;
        var location = symbol.Locations.FirstOrDefault(static location => location.IsInSource);
        var place = location is null ? $": it is in '{symbol.ContainingAssembly?.Name}', whose project must also set GenerateDocumentationFile" : "";
        _missingDescriptions.Add(new MissingDescription(Create(Diagnostics.MissingContractDescription, location, name, element, place), description.Sources));
        return description;
    }

    /// <summary>Reads an argument of the constructor by the name of its parameter. It is an error when the constructor does not have the parameter.</summary>
    public object? ReadArgument(AttributeData attribute, string parameter, ISymbol owner)
    {
        if (!Attributes.TryGetArgument(attribute, parameter, out var value)) Report(Diagnostics.UnreadableAttribute, Attributes.GetLocation(attribute) ?? owner.Locations.FirstOrDefault(), attribute.AttributeClass?.Name ?? "", parameter);
        return value;
    }

    public EquatableArray<DiagnosticModel> ToArray() => _items.ToEquatableArray();

    public EquatableArray<MissingDescription> GetMissingDescriptions() => _missingDescriptions.ToEquatableArray();
}
