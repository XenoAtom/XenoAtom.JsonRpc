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
    internal const string FileNameStep = "FileName";
    internal const string DiagnosticStep = "Diagnostic";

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

        // The compiler refuses two files whose names differ only in upper and lower case, so these get a number. There are almost never any.
        var similarNames = contracts
            .Select(static (contract, _) => contract.FileName)
            .Collect()
            .Select(static (names, _) => names.GroupBy(static name => name, StringComparer.OrdinalIgnoreCase).Where(static group => group.Skip(1).Any()).SelectMany(static group => group).OrderBy(static name => name, StringComparer.Ordinal).ToEquatableArray())
            .WithTrackingName(FileNameStep);
        context.RegisterSourceOutput(contracts.Combine(similarNames), static (output, value) =>
        {
            var (contract, names) = value;
            var index = Array.IndexOf(names.ToArray(), contract.FileName);
            var name = index < 0 ? contract.FileName : $"{Literals.ToText(index + 1)}.{contract.FileName}";
            output.AddSource(name, SourceText.From(ContractWriter.Write(contract), Encoding.UTF8));
        });

        // Two contracts can use the same type or the same context, and each error is reported once.
        var diagnostics = results
            .SelectMany(static (result, _) => result.Diagnostics)
            .Collect()
            .SelectMany(static (items, _) => items.Distinct())
            .WithTrackingName(DiagnosticStep);
        context.RegisterSourceOutput(diagnostics, static (output, diagnostic) => output.ReportDiagnostic(diagnostic.ToDiagnostic()));
    }
}
