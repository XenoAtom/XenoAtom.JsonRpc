// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace XenoAtom.JsonRpc.Generators;

/// <summary>
/// Writes the client, the service side and the description of each interface with a <c>[JsonRpcContract]</c>.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class JsonRpcGenerator : IIncrementalGenerator
{
    internal const string ResultStep = "Result";
    internal const string ContractStep = "Contract";
    internal const string NameStep = "Name";
    internal const string DiagnosticStep = "Diagnostic";
    internal const string AttributeStep = "Attribute";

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

        var contracts = results
            .Where(static result => result.Contract is not null)
            .Select(static (result, _) => result.Contract!)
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
        context.RegisterSourceOutput(duplicates, static (output, value) =>
        {
            var ((code, name), compilation) = value;
            var symbol = DocumentationCommentId.GetFirstSymbolForDeclarationId("T:" + code.Replace("global::", "").Replace("@", ""), compilation);
            output.ReportDiagnostic(Diagnostic.Create(Diagnostics.DuplicateContract, symbol?.Locations.FirstOrDefault(), name));
        });

        // Two contracts can use the same type or the same context, and each error is reported once.
        var diagnostics = results
            .SelectMany(static (result, _) => result.Diagnostics)
            .Collect()
            .SelectMany(static (items, _) => items.Distinct())
            .WithTrackingName(DiagnosticStep);
        context.RegisterSourceOutput(diagnostics, static (output, diagnostic) => output.ReportDiagnostic(diagnostic.ToDiagnostic()));

        var attributeDiagnostics = context.SyntaxProvider
            .CreateSyntaxProvider(AttributeChecker.IsCandidate, AttributeChecker.Check)
            .SelectMany(static (items, _) => items)
            .WithTrackingName(AttributeStep);
        context.RegisterSourceOutput(attributeDiagnostics, static (output, diagnostic) => output.ReportDiagnostic(diagnostic.ToDiagnostic()));
    }

    /// <summary>Finds the items with a name that another one has too, without a difference between upper and lower case.</summary>
    private static IEnumerable<T> FindEqual<T>(IEnumerable<T> items, Func<T, string> getName) =>
        items.GroupBy(getName, StringComparer.OrdinalIgnoreCase).Where(static group => group.Skip(1).Any()).SelectMany(static group => group).OrderBy(getName, StringComparer.Ordinal);

    /// <param name="Files">The names of generated files that differ only in upper and lower case. The compiler refuses them, so they get a number.</param>
    /// <param name="Contracts">The interfaces that have the same contract name and version as another one, with this name. They are errors.</param>
    private sealed record NameConflicts(EquatableArray<string> Files, EquatableArray<(string Interface, string WireName)> Contracts);
}
