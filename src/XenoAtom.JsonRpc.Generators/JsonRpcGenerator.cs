// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace XenoAtom.JsonRpc.Generators;

/// <summary>
/// Writes the client, the service side and the description of each interface with a <c>[JsonRpcContract]</c>, and the schema of each class with a <c>[JsonRpcSchema]</c>.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class JsonRpcGenerator : IIncrementalGenerator
{
    internal const string ResultStep = "Result";
    internal const string DescriptionSourceStep = "DescriptionSource";
    internal const string DescriptionStep = "Description";
    internal const string ContractStep = "Contract";
    internal const string NameStep = "Name";
    internal const string DiagnosticStep = "Diagnostic";
    internal const string AttributeStep = "Attribute";
    internal const string SchemaResultStep = "SchemaResult";
    internal const string SchemaStep = "Schema";
    internal const string SchemaNameStep = "SchemaName";

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        // Not ForAttributeWithMetadataName, because the attribute can derive from [JsonRpcContract].
        // A contract depends on types in other files, so the second function runs after each edit. Its result compares by value, and nothing after it runs when it is equal.
        var results = context.SyntaxProvider
            .CreateSyntaxProvider(static (node, _) => node is InterfaceDeclarationSyntax { AttributeLists.Count: > 0 }, ContractParser.Parse)
            .Where(static result => result is not null)
            .Select(static (result, _) => result!)
            .WithTrackingName(ResultStep);

        // The function above cannot see additional files. So the models say which descriptions are only in the documentation files of references, and they are added here.
        var parsedContracts = results
            .Where(static result => result.Contract is not null)
            .Select(static (result, _) => result.Contract!);

        var descriptionSources = parsedContracts
            .SelectMany(static (contract, _) => contract.GetDescriptionSources())
            .Collect()
            .Select(static (sources, _) => sources.Distinct().ToEquatableArray())
            .WithTrackingName(DescriptionSourceStep);

        var descriptions = context.AdditionalTextsProvider
            .Combine(context.AnalyzerConfigOptionsProvider)
            .Select(static (value, _) => (File: value.Left, Assembly: ReferenceDocumentation.GetAssembly(value.Left, value.Right)))
            .Where(static value => value.Assembly.Length > 0)
            .Combine(descriptionSources)
            .Select(static (value, _) => (value.Left.File, Sources: ReferenceDocumentation.ForAssembly(value.Right, value.Left.Assembly)))
            .SelectMany(static (value, cancellationToken) => ReferenceDocumentation.Read(value.File, value.Sources, cancellationToken))
            .Collect()
            .Select(static (descriptions, _) => descriptions.ToEquatableArray())
            .WithTrackingName(DescriptionStep)
            .Select(static (items, _) => ReferenceDocumentation.Index(items));

        var contracts = parsedContracts
            .Combine(descriptions)
            .Select(static (value, _) => value.Left.FillDescriptions(value.Right))
            .WithTrackingName(ContractStep);

        var conflicts = contracts
            .Select(static (contract, _) => (contract.FileName, contract.WireName, contract.Interface))
            .Collect()
            .Select(static (names, _) => new NameConflicts(
                FindEqual(names, static name => name.FileName).Select(static name => name.FileName).ToEquatableArray(),
                FindEqual(names, static name => name.WireName).Select(static name => (name.Interface, name.WireName)).ToEquatableArray()))
            .WithTrackingName(NameStep);
        context.RegisterSourceOutput(contracts.Combine(conflicts), static (output, value) =>
        {
            var (contract, conflicts) = value;
            if (conflicts.Contracts.Contains((contract.Interface, contract.WireName))) return;
            var index = Array.IndexOf(conflicts.Files.ToArray(), contract.FileName);
            var name = index < 0 ? contract.FileName : $"{Literals.ToText(index + 1)}.{contract.FileName}";
            output.AddSource(name, SourceText.From(ContractWriter.Write(contract), Encoding.UTF8));
        });

        // The place of a contract is not in its model, because each edit before it would change the model. So it is only looked up when there is a conflict.
        var duplicates = conflicts.SelectMany(static (conflicts, _) => conflicts.Contracts).Combine(context.CompilationProvider);
        context.RegisterSourceOutput(duplicates, static (output, value) => ReportDuplicate(output, Diagnostics.DuplicateContract, value.Left.Interface, value.Left.WireName, value.Right));

        var schemaResults = context.SyntaxProvider
            .CreateSyntaxProvider(static (node, _) => node is ClassDeclarationSyntax { AttributeLists.Count: > 0 } or RecordDeclarationSyntax { AttributeLists.Count: > 0 }, SchemaParser.Parse)
            .Where(static result => result is not null)
            .Select(static (result, _) => result!)
            .WithTrackingName(SchemaResultStep);

        var schemas = schemaResults
            .Where(static result => result.Schema is not null)
            .Select(static (result, _) => result.Schema!)
            .WithTrackingName(SchemaStep);

        var equalSchemas = schemas
            .Select(static (schema, _) => (schema.Type, schema.Name))
            .Collect()
            .Select(static (names, _) => FindEqual(names, static name => name.Name).ToEquatableArray())
            .WithTrackingName(SchemaNameStep);
        context.RegisterSourceOutput(schemas.Combine(equalSchemas), static (output, value) =>
        {
            var (schema, equalSchemas) = value;
            // A contract's hint name is a qualified C# identifier. A hyphen keeps the two sets disjoint.
            if (!equalSchemas.Contains((schema.Type, schema.Name))) output.AddSource(schema.Name + ".schema-json.g.cs", SourceText.From(WriteSchema(schema), Encoding.UTF8));
        });

        var duplicateSchemas = equalSchemas.SelectMany(static (names, _) => names).Combine(context.CompilationProvider);
        context.RegisterSourceOutput(duplicateSchemas, static (output, value) => ReportDuplicate(output, Diagnostics.DuplicateSchema, value.Left.Type, value.Left.Name, value.Right));

        var missingDescriptions = results
            .SelectMany(static (result, _) => result.MissingDescriptions)
            .Combine(descriptions)
            .Where(static value => !value.Left.Sources.Any(value.Right.ContainsKey))
            .Select(static (value, _) => value.Left.Diagnostic);

        // Two contracts or schemas can use the same type or the same context, and each error is reported once.
        var diagnostics = results
            .SelectMany(static (result, _) => result.Diagnostics)
            .Collect()
            .Combine(schemaResults.SelectMany(static (result, _) => result.Diagnostics).Collect())
            .Combine(missingDescriptions.Collect())
            .SelectMany(static (items, _) => items.Left.Left.Concat(items.Left.Right).Concat(items.Right).Distinct())
            .WithTrackingName(DiagnosticStep);
        context.RegisterSourceOutput(diagnostics, static (output, diagnostic) => output.ReportDiagnostic(diagnostic.ToDiagnostic()));

        var attributeDiagnostics = context.SyntaxProvider
            .CreateSyntaxProvider(AttributeChecker.IsCandidate, AttributeChecker.Check)
            .SelectMany(static (items, _) => items)
            .WithTrackingName(AttributeStep);
        context.RegisterSourceOutput(attributeDiagnostics, static (output, diagnostic) => output.ReportDiagnostic(diagnostic.ToDiagnostic()));
    }

    private static void ReportDuplicate(SourceProductionContext output, DiagnosticDescriptor descriptor, string code, string name, Compilation compilation)
    {
        var symbol = DocumentationCommentId.GetFirstSymbolForDeclarationId("T:" + code.Replace("global::", "").Replace("@", ""), compilation);
        var location = symbol?.Locations.FirstOrDefault();
        if (symbol is { Locations.Length: > 1 })
        {
            // The first part of a partial type need not be the one that declares the name.
            var attribute = descriptor == Diagnostics.DuplicateSchema ? "JsonRpcSchemaAttribute" : "JsonRpcContractAttribute";
            var reference = Attributes.FindAll(symbol, attribute).FirstOrDefault()?.ApplicationSyntaxReference;
            location = reference?.GetSyntax(output.CancellationToken).FirstAncestorOrSelf<TypeDeclarationSyntax>()?.Identifier.GetLocation() ?? location;
        }

        output.ReportDiagnostic(Diagnostic.Create(descriptor, location, name));
    }

    /// <summary>Writes the file of a schema. It has no code: the build finds the document in the assembly.</summary>
    private static string WriteSchema(SchemaModel schema) =>
        // JSON never has three quotes one after the other, and the last line break is not part of the text
        $"// <auto-generated/>\n[assembly: global::XenoAtom.JsonRpc.Generated.JsonRpcGeneratedFile({Literals.ToCode(schema.Name + ".schema.json")}, \"\"\"\n{schema.Json}\n\"\"\")]\n";

    /// <summary>Finds the items with a name that another one has too, without a difference between upper and lower case.</summary>
    private static IEnumerable<T> FindEqual<T>(IEnumerable<T> items, Func<T, string> getName) =>
        items.GroupBy(getName, StringComparer.OrdinalIgnoreCase).Where(static group => group.Skip(1).Any()).SelectMany(static group => group).OrderBy(getName, StringComparer.Ordinal);

    /// <param name="Files">The names of generated files that differ only in upper and lower case. The compiler refuses them, so they get a number.</param>
    /// <param name="Contracts">The interfaces that have the same contract name and version as another one, with this name. They are errors.</param>
    private sealed record NameConflicts(EquatableArray<string> Files, EquatableArray<(string Interface, string WireName)> Contracts);
}
