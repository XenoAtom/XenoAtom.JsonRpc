// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace XenoAtom.JsonRpc.Generators.Tests;

/// <summary>
/// Compiles sources together with the output of the generator and of the one of <c>System.Text.Json</c>, as a project of a user does.
/// </summary>
internal static partial class GeneratorHost
{
    public const string Usings = """
        global using System;
        global using System.Collections.Generic;
        global using System.Text.Json;
        global using System.Text.Json.Serialization;
        global using System.Threading;
        global using System.Threading.Tasks;
        global using XenoAtom.JsonRpc;
        """;

    public const string ContextOptions = "[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]";

    private static readonly string s_jsonGenerator = GetMetadata("JsonGenerator");
    private static readonly Type s_jsonGeneratorType = Assembly.LoadFrom(s_jsonGenerator).GetType("System.Text.Json.SourceGeneration.JsonSourceGenerator", throwOnError: true)!;
    private static readonly MetadataReference[] s_references = GetReferences();

    private static string GetMetadata(string key) => typeof(GeneratorHost).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(attribute => attribute.Key == key).Value!;

    // packs/Microsoft.NETCore.App.Ref/<version>/analyzers/dotnet/cs/System.Text.Json.SourceGeneration.dll
    private static MetadataReference[] GetReferences()
    {
        var pack = Path.GetFullPath(Path.Combine(s_jsonGenerator, "..", "..", "..", ".."));
        var assemblies = Directory.GetFiles(Path.Combine(pack, "ref", $"net{Environment.Version.Major}.0"), "*.dll");
        return [.. assemblies.Append(typeof(JsonRpcConnection).Assembly.Location).Select(static path => MetadataReference.CreateFromFile(path))];
    }

    public static CSharpCompilation Compile(params string[] sources) => Compile(sources, DocumentationMode.Parse);

    public static CSharpCompilation Compile(string[] sources, DocumentationMode documentation, NullableContextOptions nullable = NullableContextOptions.Enable) =>
        CSharpCompilation.Create(
            "Test",
            sources.Prepend(Usings).Select((source, i) => Parse(source, $"File{i}.cs", documentation)),
            s_references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: nullable, allowUnsafe: true));

    /// <summary>Makes a project that uses a <c>System.Text.Json</c> before .NET 11. The library does not compile with it, but the generator sees the same as in a project for .NET 10.</summary>
    public static CSharpCompilation CompileWithOldJson(string source)
    {
        var compilation = Compile(source);
        var json = compilation.References.Single(static reference => Path.GetFileName(reference.Display) == "System.Text.Json.dll");
        return compilation.ReplaceReference(json, MetadataReference.CreateFromFile(GetMetadata("OldJson")));
    }

    public static SyntaxTree Parse(string source, string path, DocumentationMode documentation = DocumentationMode.Parse) =>
        CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.CSharp14, documentation), path);

    /// <summary>Makes a library, with the generated code, that another compilation can reference.</summary>
    public static MetadataReference CompileLibrary(string source) => CompileLibrary(source, out _);

    /// <param name="source">The source.</param>
    /// <param name="documentation">The documentation file that the compiler writes beside the library.</param>
    public static MetadataReference CompileLibrary(string source, out string documentation)
    {
        var compilation = Generate(Compile(source).WithAssemblyName("Library")).Output;
        using var stream = new MemoryStream();
        using var documentationStream = new MemoryStream();
        var result = compilation.Emit(stream, xmlDocumentationStream: documentationStream);
        Assert.IsTrue(result.Success, string.Join("\n", result.Diagnostics));
        documentation = Encoding.UTF8.GetString(documentationStream.ToArray());
        return MetadataReference.CreateFromImage(stream.ToArray());
    }

    public static GeneratorDriver CreateDriver(params DocumentationFile[] files) => CSharpGeneratorDriver.Create(
        [new JsonRpcGenerator().AsSourceGenerator()],
        files,
        new CSharpParseOptions(LanguageVersion.CSharp14),
        DocumentationFile.Options,
        new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));

    /// <summary>Runs both generators.</summary>
    /// <returns>The new compilation, the errors of our generator, and its files.</returns>
    public static (Compilation Output, Diagnostic[] Diagnostics, Dictionary<string, string> Files) Generate(CSharpCompilation compilation, params DocumentationFile[] documentation)
    {
        var json = (IIncrementalGenerator)Activator.CreateInstance(s_jsonGeneratorType)!;
        var driver = CSharpGeneratorDriver.Create([new JsonRpcGenerator().AsSourceGenerator(), json.AsSourceGenerator()], documentation, (CSharpParseOptions)compilation.SyntaxTrees[0].Options, DocumentationFile.Options)
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        var result = driver.GetRunResult().Results[0];
        Assert.IsNull(result.Exception, result.Exception?.ToString());
        return (output, [.. result.Diagnostics.Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning)], result.GeneratedSources.ToDictionary(static source => source.HintName, static source => source.SourceText.ToString().Replace("\r\n", "\n")));
    }

    /// <summary>Gets what our generator reports without an error, each with the text of its place.</summary>
    public static string[] GetMessages(CSharpCompilation compilation, params DocumentationFile[] documentation)
    {
        var result = CreateDriver(documentation).RunGenerators(compilation).GetRunResult().Results[0];
        Assert.IsNull(result.Exception, result.Exception?.ToString());
        Assert.IsNotEmpty(result.GeneratedSources);
        return [.. result.Diagnostics.Select(diagnostic =>
        {
            Assert.AreEqual(DiagnosticSeverity.Info, diagnostic.Severity, diagnostic.ToString());
            var source = compilation.SyntaxTrees.Single(tree => tree.FilePath == diagnostic.Location.GetLineSpan().Path).ToString();
            return $"{source.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length)}: {diagnostic.GetMessage()}";
        })];
    }

    /// <summary>Expects that the project compiles without an error and without a warning.</summary>
    /// <returns>The generated files.</returns>
    public static Dictionary<string, string> GenerateValid(CSharpCompilation compilation, params DocumentationFile[] documentation) => GenerateValid(compilation, out _, documentation);

    public static Dictionary<string, string> GenerateValid(CSharpCompilation compilation, out Compilation output, params DocumentationFile[] documentation)
    {
        (output, var diagnostics, var files) = Generate(compilation, documentation);
        Assert.IsEmpty(diagnostics, string.Join("\n", diagnostics.Select(static diagnostic => diagnostic.ToString())));

        // Emit, because it finds more than GetDiagnostics
        var problems = output.Emit(Stream.Null).Diagnostics.Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning).ToArray();
        Assert.IsEmpty(problems, string.Join("\n", problems.Select(static diagnostic => diagnostic.ToString())) + "\n" + string.Join("\n", files.Values));
        return files;
    }

    /// <summary>Expects exactly the errors that are marked in the sources, for example <c>{|JRPC005:object|}</c>, and no generated file.</summary>
    /// <returns>The messages of the errors, in the order of the marks.</returns>
    public static string[] ExpectErrors(params string[] sources) => ExpectErrors([], sources);

    public static string[] ExpectErrors(MetadataReference[] references, params string[] sources) => ExpectErrors(references, [], sources);

    public static string[] ExpectErrors(MetadataReference[] references, DocumentationFile[] documentation, params string[] sources)
    {
        var expected = new List<string>();
        var clean = new string[sources.Length];
        for (var i = 0; i < sources.Length; i++)
        {
            foreach (Match match in Mark.Matches(sources[i])) expected.Add($"{match.Groups["id"].Value} File{i + 1}.cs '{match.Groups["text"].Value}'");
            clean[i] = Mark.Replace(sources[i], "${text}");
        }

        var (_, diagnostics, files) = Generate(Compile(clean).AddReferences(references), documentation);
        var actual = diagnostics.OrderBy(static diagnostic => diagnostic.Location.GetLineSpan().Path, StringComparer.Ordinal).ThenBy(static diagnostic => diagnostic.Location.SourceSpan.Start).ThenBy(static diagnostic => diagnostic.GetMessage(), StringComparer.Ordinal).ToArray();
        CollectionAssert.AreEqual(expected, actual.Select(diagnostic => Describe(diagnostic, clean)).ToArray(), string.Join("\n", diagnostics.Select(static diagnostic => diagnostic.ToString())));
        Assert.IsEmpty(files);
        return [.. actual.Select(static diagnostic => diagnostic.GetMessage())];
    }

    private static string Describe(Diagnostic diagnostic, string[] sources)
    {
        var path = diagnostic.Location.GetLineSpan().Path;
        var source = path.Length == 0 ? "" : sources[int.Parse(Path.GetFileNameWithoutExtension(path)["File".Length..]) - 1];
        return $"{diagnostic.Id} {path} '{(source.Length == 0 ? "" : source.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length))}'";
    }

    [GeneratedRegex(@"\{\|(?<id>\w+):(?<text>.*?)\|\}", RegexOptions.Singleline)]
    private static partial Regex Mark { get; }
}

/// <summary>
/// The documentation file of a reference, as the targets of the package give it to the compiler.
/// </summary>
/// <param name="assembly">The name of the assembly.</param>
/// <param name="text">The content, or null for a file that nobody can read.</param>
internal sealed class DocumentationFile(string assembly, string? text) : AdditionalText
{
    /// <summary>Gets the settings of the files, which name their assemblies.</summary>
    public static AnalyzerConfigOptionsProvider Options { get; } = new Provider();

    /// <summary>Gets how often the generator has asked for the content.</summary>
    public int Reads { get; private set; }

    public override string Path => $"/obj/jsonrpc.references/{assembly}.xmldoc";

    public override SourceText? GetText(CancellationToken cancellationToken = default)
    {
        Reads++;
        return text is null ? null : SourceText.From(text, Encoding.UTF8);
    }

    private sealed class Provider : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new Values("");

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => GlobalOptions;

        public override AnalyzerConfigOptions GetOptions(AdditionalText file) => new Values(System.IO.Path.GetFileNameWithoutExtension(file.Path));
    }

    private sealed class Values(string assembly) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value)
        {
            // MSBuild writes the metadata for each additional file of the project, and an empty text for those that are not ours
            value = assembly;
            return key == "build_metadata.AdditionalFiles.JsonRpcReference";
        }
    }
}
