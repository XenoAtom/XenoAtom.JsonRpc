// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Collections;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace XenoAtom.JsonRpc.Generators.Tests;

/// <summary>
/// The compiler runs the generator after each edit. Nothing may be written again when the contract has not changed.
/// </summary>
[TestClass]
public sealed class IncrementalTests
{
    private const string Contract = """
        [assembly: JsonRpcAttachment(typeof(Fd), typeof(FdConverter))]
        public static class Before
        {
            public static int Method() => 1;
        }

        /// <summary>A clock.</summary>
        [JsonRpcContract("sample.clock", 1, Json = typeof(ClockJson), MaxAttachments = 2)]
        public interface IClock
        {
            /// <summary>Gets the state.</summary>
            /// <param name="kind">The kind.</param>
            /// <returns>The state.</returns>
            Task<ClockState> GetStateAsync(Kind kind = Kind.Two, CancellationToken cancellationToken = default);
            /// <summary>Sets it.</summary>
            /// <param name="states">The states.</param>
            /// <param name="file">The file.</param>
            /// <param name="shape">The shape.</param>
            /// <param name="bytes">The bytes.</param>
            /// <param name="kinds">The kinds.</param>
            [JsonRpcPermission("set"), Deadline(2.5)]
            Task SetAsync(List<ClockState?> states, Fd file, Shape shape, ReadOnlyMemory<byte> bytes, ReadOnlyMemory<Kind> kinds, CancellationToken cancellationToken);
            /// <summary>Opens the alarm.</summary>
            /// <returns>The alarm.</returns>
            Task<IAlarm?> OpenAlarmAsync(CancellationToken cancellationToken);
        }
        """;

    private const string Types = """
        /// <summary>The state.</summary>
        /// <param name="Now">The time.</param>
        /// <param name="Size">The size.</param>
        /// <param name="Numbers">The numbers.</param>
        public sealed record ClockState(DateTimeOffset Now, int Size = 5, ReadOnlyMemory<int>? Numbers = null)
        {
            /// <summary>The text.</summary>
            public string Text { get; set; } = Create();
            private static string Create()
            {
                return "a";
            }
        }
        /// <summary>The kind.</summary>
        public enum Kind { /** <summary>1.</summary> */ One, /** <summary>2.</summary> */ Two }
        /// <summary>A shape.</summary>
        [JsonDerivedType(typeof(Circle), "circle")] public abstract record Shape;
        /// <summary>A circle.</summary>
        /// <param name="Radius">The radius.</param>
        /// <param name="Size">The name of the radius after an edit.</param>
        public sealed record Circle(double Radius) : Shape;
        /// <summary>An alarm.</summary>
        [JsonRpcObject] public interface IAlarm : IAsyncDisposable
        {
            /// <summary>Rings.</summary>
            /// <param name="seconds">How long.</param>
            /// <param name="minutes">The name of the time after an edit.</param>
            [OneWay] Task RingAsync(int seconds, CancellationToken cancellationToken);
        }
        /// <summary>A file.</summary>
        public sealed class Fd : IDisposable { public void Dispose() { } }
        public sealed class FdConverter : JsonConverter<Fd>
        {
            public override Fd? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => null;
            public override void Write(Utf8JsonWriter writer, Fd value, JsonSerializerOptions options) { }
        }
        """;

    private const string Context = """
        [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
        [JsonSerializable(typeof(ClockState)), JsonSerializable(typeof(Kind)), JsonSerializable(typeof(List<ClockState>)), JsonSerializable(typeof(Shape)), JsonSerializable(typeof(ReadOnlyMemory<Kind>))]
        public sealed partial class ClockJson : JsonSerializerContext;
        """;

    /// <summary>Attributes with an error for each kind of constructor and for a property.</summary>
    private const string OwnAttributes = """
        public class AcmeContractAttribute(string name, int version) : JsonRpcContractAttribute("acme." + name, (version));
        public class TeamContractAttribute : AcmeContractAttribute { public TeamContractAttribute(string name, int version) : base(name: name, 1) { this.Minor = 1; } }
        """;

    private const string Settings = """
        /// <summary>The settings.</summary>
        [Settings("sample.clock.settings", Risk.Reboots, Json = typeof(SettingsJson))]
        public sealed record Settings
        {
            /// <summary>The size.</summary>
            [System.ComponentModel.DataAnnotations.Range(1, 9)] public int Size { get; init; } = Default;
            public const int Default = 5;
            /// <summary>The old size.</summary>
            [ReplacedBy(nameof(Size))] public int Length { get; init; }
            /// <summary>The names.</summary>
            [MaxCount(4), TextFormat(TextFormat.Address), System.ComponentModel.DataAnnotations.StringLength(9, MinimumLength = 1)] public string[] Names { get; init; } = [];
            /// <summary>The password.</summary>
            [BelongsTo(nameof(Names))] public Secret? Password { get; init; } = null;
            /// <summary>The alarms.</summary>
            public Dictionary<string, Alarm> Alarms { get; init; } = [];
        }
        /// <summary>An alarm.</summary>
        /// <param name="Time">The time.</param>
        public sealed record Alarm(string Time) { /** <summary>The tone.</summary> */ public Tone? Tone { get; init; } }
        public enum Tone { /** <summary>Low.</summary> */ Low, /** <summary>High.</summary> */ High }
        """;

    private static readonly string s_settingsContext = SchemaTests.Attributes + SchemaTests.Secrets + SchemaTests.Context();

    private const string Other = "public class Other { public int Method() { return 1; } }";

    private static readonly string[] s_steps = [JsonRpcGenerator.ResultStep, JsonRpcGenerator.DescriptionSourceStep, JsonRpcGenerator.DescriptionStep, JsonRpcGenerator.ContractStep, JsonRpcGenerator.NameStep, JsonRpcGenerator.DiagnosticStep, JsonRpcGenerator.AttributeStep, JsonRpcGenerator.SchemaResultStep, JsonRpcGenerator.SchemaStep, JsonRpcGenerator.SchemaNameStep];

    /// <summary>Runs the generator before and after an edit in the file with a text.</summary>
    private static (GeneratorRunResult Before, GeneratorRunResult After) Edit(string[] sources, string text, string replacement) => Edit(GeneratorHost.Compile(sources), [], text, replacement);

    private static (GeneratorRunResult Before, GeneratorRunResult After) Edit(CSharpCompilation compilation, DocumentationFile[] files, string text, string replacement)
    {
        var driver = GeneratorHost.CreateDriver(files).RunGenerators(compilation);
        var tree = compilation.SyntaxTrees.Single(tree => tree.ToString().Contains(text, StringComparison.Ordinal));
        var edited = compilation.ReplaceSyntaxTree(tree, GeneratorHost.Parse(tree.ToString().Replace(text, replacement), tree.FilePath));
        return (driver.GetRunResult().Results[0], driver.RunGenerators(edited).GetRunResult().Results[0]);
    }

    private static IEnumerable<IncrementalStepRunReason> GetReasons(GeneratorRunResult result, string step) =>
        result.TrackedSteps.TryGetValue(step, out var runs) ? runs.SelectMany(static run => run.Outputs).Select(static output => output.Reason) : [];

    private static void AssertNothingChanged(GeneratorRunResult before, GeneratorRunResult after)
    {
        foreach (var step in s_steps)
        {
            var reasons = GetReasons(after, step).ToArray();
            Assert.IsTrue(reasons.All(static reason => reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged), $"{step}: {string.Join(", ", reasons)}");
            Assert.HasCount(GetReasons(before, step).Count(), reasons);
        }

        AssertNothingWritten(before, after);
    }

    private static void AssertNothingWritten(GeneratorRunResult before, GeneratorRunResult after)
    {
        // Cached: not even the function that writes the file has run
        var outputs = after.TrackedOutputSteps.SelectMany(static step => step.Value).SelectMany(static run => run.Outputs).Select(static output => output.Reason).ToArray();
        Assert.IsNotEmpty(outputs);
        Assert.IsTrue(outputs.All(static reason => reason == IncrementalStepRunReason.Cached), string.Join(", ", outputs));
        Assert.HasCount(before.GeneratedSources.Length, after.GeneratedSources);
        for (var i = 0; i < after.GeneratedSources.Length; i++) Assert.AreSame(before.GeneratedSources[i].SourceText, after.GeneratedSources[i].SourceText);
    }

    [TestMethod]
    [DataRow("return 1;", "return 2;", DisplayName = "Method body in an unrelated file")]
    [DataRow("public class Other {", "public class Other { public int New; [Obsolete] public interface INew { }", DisplayName = "New members in an unrelated file")]
    [DataRow("return \"a\";", "var text = \"b\"; return text;", DisplayName = "Method body in a type of the contract")]
    [DataRow("Method() => 1;", "Method() => 1 + 1 + 1; // Moves the contract", DisplayName = "Method body before the contract in its file")]
    [DataRow("public interface IClock", "\n\n\npublic interface IClock", DisplayName = "White space in the contract")]
    [DataRow("public interface IAlarm", "\n\n\npublic interface IAlarm", DisplayName = "White space in an object of the contract")]
    [DataRow("public sealed record Settings", "\n\n\npublic sealed record Settings", DisplayName = "White space in a schema")]
    public void EditThatChangesNoContract(string text, string replacement)
    {
        var (before, after) = Edit([Contract, Types, Context, Settings, s_settingsContext, Other], text, replacement);

        Assert.HasCount(2, before.GeneratedSources);
        Assert.IsEmpty(before.Diagnostics);
        AssertNothingChanged(before, after);
    }

    /// <summary>A contract with types of a library, whose descriptions are in the documentation file of the library.</summary>
    private const string FarContract = """
        public static class FarBefore
        {
            public static int Method() => 1;
        }

        /// <summary>A contract.</summary>
        [JsonRpcContract("far", 1, Json = typeof(FarJson))]
        public interface IFar
        {
            /// <summary>Gets it.</summary>
            /// <returns>What it is.</returns>
            Task<FarState> GetAsync(CancellationToken cancellationToken);
        }
        [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
        [JsonSerializable(typeof(FarState))]
        public sealed partial class FarJson : JsonSerializerContext;
        """;

    private const string FarDocumentation = """
        <doc><members>
        <member name="T:FarState"><summary>The state.</summary><remarks>A remark.</remarks></member>
        <member name="P:FarState.Size"><summary>The size.</summary></member>
        <member name="T:Unused"><summary>Another type.</summary></member>
        </members></doc>
        """;

    private static readonly MetadataReference s_far = GeneratorHost.CompileLibrary("public sealed record FarState(int Size); public sealed class Unused;");

    [TestMethod]
    [DataRow("return 1;", "return 2;", true, DisplayName = "In an unrelated file")]
    [DataRow("Method() => 1;", "Method() => 1 + 1; // Moves the contract", false, DisplayName = "Before the contract in its file")]
    public void EditDoesNotReadTheDocumentationAgain(string text, string replacement, bool isUnrelated)
    {
        var file = new DocumentationFile("Library", FarDocumentation);

        var (before, after) = Edit(GeneratorHost.Compile(FarContract, Other).AddReferences(s_far), [file], text, replacement);

        Assert.IsEmpty(before.Diagnostics);
        Assert.Contains("The size.", before.GeneratedSources.Single().SourceText.ToString());
        // A build says where a type without a description is used, and this place can move. The contract stays the same.
        if (isUnrelated) AssertNothingChanged(before, after);
        else AssertNothingWritten(before, after);
        Assert.AreEqual(IncrementalStepRunReason.Cached, GetReasons(after, JsonRpcGenerator.DescriptionSourceStep).Single());
        Assert.AreEqual(IncrementalStepRunReason.Cached, GetReasons(after, JsonRpcGenerator.DescriptionStep).Single());
        Assert.AreEqual(1, file.Reads);
    }

    [TestMethod]
    public void UsingAnotherReferenceDoesNotReadTheFirstOneAgain()
    {
        var file = new DocumentationFile("Library", FarDocumentation);
        var source = FarContract.Replace("[JsonSerializable(typeof(FarState))]", "[JsonSerializable(typeof(FarState)), JsonSerializable(typeof(JsonRpcFraming))]");
        var (before, after) = Edit(GeneratorHost.Compile(source).AddReferences(s_far), [file], "GetAsync(CancellationToken", "GetAsync(JsonRpcFraming framing, CancellationToken");

        Assert.Contains("The size.", before.GeneratedSources.Single().SourceText.ToString());
        Assert.Contains("JsonRpcFraming", after.GeneratedSources.Single().SourceText.ToString());
        Assert.AreEqual(IncrementalStepRunReason.Modified, GetReasons(after, JsonRpcGenerator.DescriptionSourceStep).Single());
        Assert.AreEqual(1, file.Reads);
    }

    /// <summary>The build of a referenced project writes its documentation file again.</summary>
    [TestMethod]
    [DataRow("Another type.", "A type.", false, DisplayName = "A type that the contract does not have")]
    [DataRow("A remark.", "Remark.", false, DisplayName = "Something that is not in the document")]
    [DataRow("The size.", "The new size.", true, DisplayName = "A type of the contract")]
    public void ChangeOfADocumentationFile(string text, string replacement, bool isUsed)
    {
        var file = new DocumentationFile("Library", FarDocumentation);
        var driver = GeneratorHost.CreateDriver(file).RunGenerators(GeneratorHost.Compile(FarContract).AddReferences(s_far));
        var before = driver.GetRunResult().Results[0];

        driver = driver.ReplaceAdditionalText(file, new DocumentationFile("Library", FarDocumentation.Replace(text, replacement))).RunGenerators(GeneratorHost.Compile(FarContract).AddReferences(s_far));

        var after = driver.GetRunResult().Results[0];
        Assert.AreEqual(isUsed, GetReasons(after, JsonRpcGenerator.ContractStep).Single() == IncrementalStepRunReason.Modified);
        if (isUsed) Assert.Contains(replacement, after.GeneratedSources.Single().SourceText.ToString());
        else Assert.AreSame(before.GeneratedSources.Single().SourceText, after.GeneratedSources.Single().SourceText);
    }

    /// <summary>The message about a missing description moves with its contract. Its place is no part of the contract.</summary>
    [TestMethod]
    public void MissingDescriptionMovesWithItsText()
    {
        var sources = new[] { Contract.Replace("/// <summary>Sets it.</summary>", ""), Types, Context, Other };
        var (before, after) = Edit(sources, "Method() => 1;", "Method() =>\n1;");

        Assert.AreEqual("JRPC017", before.Diagnostics.Single().Id);
        Assert.AreEqual(GetLine(before) + 1, GetLine(after));
        Assert.AreSame(before.GeneratedSources.Single().SourceText, after.GeneratedSources.Single().SourceText);

        (before, after) = Edit(sources, "return 1;", "return 2;");
        AssertNothingChanged(before, after);

        static int GetLine(GeneratorRunResult result) => result.Diagnostics.Single().Location.GetLineSpan().StartLinePosition.Line;
    }

    [TestMethod]
    public void EditElsewhereKeepsTheErrors()
    {
        var (before, after) = Edit([Contract, Types, Context.Replace("typeof(Shape)", "typeof(int)"), Other], "return 1;", "return 2;");

        Assert.HasCount(1, before.Diagnostics);
        Assert.HasCount(1, after.Diagnostics);
        AssertNothingChanged(before, after);
    }

    [TestMethod]
    public void EditElsewhereKeepsTheErrorsOfAttributes()
    {
        var (before, after) = Edit([Contract, Types, Context, OwnAttributes, Other], "return 1;", "return 2;");
        Assert.HasCount(3, before.Diagnostics);
        Assert.HasCount(3, after.Diagnostics);
        AssertNothingChanged(before, after);

        (before, after) = Edit([Contract, Types, Context, OwnAttributes, Other], "\"acme.\" + name", "name");
        Assert.HasCount(2, after.Diagnostics);
        Assert.AreSame(before.GeneratedSources.Single().SourceText, after.GeneratedSources.Single().SourceText);
    }

    /// <summary>The error of a contract with the name of another one, which appears and goes with the other one.</summary>
    [TestMethod]
    public void SecondContractWithTheSameName()
    {
        const string second = "/** <summary>A.</summary> */ [JsonRpcContract(\"sample.clock\", 1)] public interface ISecond { }";
        var (before, after) = Edit([Contract, Types, Context, second], "public interface ISecond", "\n\npublic interface ISecond");
        Assert.IsEmpty(before.GeneratedSources);
        Assert.IsEmpty(after.GeneratedSources);
        CollectionAssert.AreEqual(new[] { "JRPC002", "JRPC002" }, before.Diagnostics.Select(static diagnostic => diagnostic.Id).ToArray());
        CollectionAssert.AreEquivalent(new[] { 8, 2 }, after.Diagnostics.Select(static diagnostic => diagnostic.Location.GetLineSpan().StartLinePosition.Line).ToArray());

        (before, after) = Edit([Contract, Types, Context, second], "\"sample.clock\", 1)] public", "\"sample.clock\", 2)] public");
        Assert.HasCount(2, before.Diagnostics);
        Assert.IsEmpty(after.Diagnostics);
        Assert.HasCount(2, after.GeneratedSources);
    }

    [TestMethod]
    [DataRow("int Size = 5", "int Size = 6")]
    [DataRow("public string Text", "public string? Text")]
    [DataRow("<summary>The state.</summary>", "<summary>The state of a clock.</summary>")]
    [DataRow("Two }", "Two, /** <summary>3.</summary> */ Three }")]
    [DataRow("Circle(double Radius)", "Circle(double Size)")]
    [DataRow("typeof(Circle), \"circle\"", "typeof(Circle), \"round\"")]
    [DataRow("FdConverter", "OtherConverter")]
    [DataRow("double Radius", "float Radius")]
    [DataRow("ReadOnlyMemory<int>? Numbers", "ReadOnlyMemory<long>? Numbers")]
    [DataRow("ReadOnlyMemory<int>? Numbers", "int[]? Numbers")]
    [DataRow("RingAsync(int seconds", "RingAsync(int minutes")]
    [DataRow("[OneWay] Task", "Task")]
    public void EditOfATypeInAnotherFileUpdatesTheContract(string text, string replacement)
    {
        string[] sources = text == "FdConverter" ? [Contract + Types, Context] : [Contract, Types, Context];
        var (before, after) = Edit(sources, text, replacement);

        Assert.IsEmpty(after.Diagnostics);
        CollectionAssert.AreEqual(new[] { IncrementalStepRunReason.Modified }, GetReasons(after, JsonRpcGenerator.ContractStep).ToArray());
        Assert.HasCount(1, before.GeneratedSources);
        Assert.HasCount(1, after.GeneratedSources);
    }

    [TestMethod]
    [DataRow("<summary>The tone.</summary>", "<summary>The tone of it.</summary>")]
    [DataRow("<summary>Low.</summary>", "<summary>Deep.</summary>")]
    [DataRow("Default = 5", "Default = 6")]
    [DataRow("Range(1, 9)", "Range(1, 8)")]
    [DataRow("nameof(Size)", "nameof(Names)")]
    [DataRow("Risk.Reboots", "Risk.None")]
    [DataRow("IsWriteOnly = true", "IsWriteOnly = false")]
    [DataRow("IsPropertyName = true", "IsPropertyName = false")]
    [DataRow("\"x-risk\"", "\"x-danger\"")]
    [DataRow("string Time", "string Time = \"\"")]
    public void EditOfARecordUpdatesOnlyItsSchema(string text, string replacement)
    {
        var (before, after) = Edit([Contract, Types, Context, Settings, s_settingsContext], text, replacement);

        Assert.IsEmpty(after.Diagnostics);
        CollectionAssert.AreEqual(new[] { IncrementalStepRunReason.Modified }, GetReasons(after, JsonRpcGenerator.SchemaStep).ToArray());
        Assert.HasCount(2, after.GeneratedSources);
        Assert.AreNotSame(GetFile(before, "schema"), GetFile(after, "schema"));
        Assert.AreSame(GetFile(before, "IClock"), GetFile(after, "IClock"));

        static object GetFile(GeneratorRunResult result, string name) => result.GeneratedSources.Single(source => source.HintName.Contains(name, StringComparison.Ordinal)).SourceText;
    }

    [TestMethod]
    public void MistakeInAnotherFileRemovesTheContractAndItsCorrectionAddsItAgain()
    {
        var compilation = GeneratorHost.Compile(Contract, Types, Context);
        var driver = GeneratorHost.CreateDriver().RunGenerators(compilation);
        var tree = compilation.SyntaxTrees[2];
        var broken = compilation.ReplaceSyntaxTree(tree, GeneratorHost.Parse(Types.Replace("public string Text", "public object Text"), tree.FilePath));
        driver = driver.RunGenerators(broken);
        var result = driver.GetRunResult().Results[0];
        Assert.AreEqual("JRPC005", result.Diagnostics.Single().Id);
        Assert.IsEmpty(result.GeneratedSources);

        result = driver.RunGenerators(compilation).GetRunResult().Results[0];
        Assert.IsEmpty(result.Diagnostics);
        Assert.HasCount(1, result.GeneratedSources);
    }

    [TestMethod]
    public void ErrorMovesWithItsText()
    {
        var (_, after) = Edit([Contract, Types.Replace("double Radius", "object Radius"), Context], "/// <summary>The state.</summary>", "\n\n/// <summary>The state.</summary>");

        var location = after.Diagnostics.Single().Location;
        Assert.AreEqual(LocationKind.ExternalFile, location.Kind);
        Assert.AreEqual(Types.ReplaceLineEndings("\n").Split('\n').Index().Single(static line => line.Item.Contains("double Radius", StringComparison.Ordinal)).Index + 2, location.GetLineSpan().StartLinePosition.Line);
    }

    [TestMethod]
    public void ModelsHoldNothingOfTheCompiler()
    {
        var compilation = GeneratorHost.Compile(Contract, Types, Context + "[JsonRpcContract(\"\", 1)] public interface IBroken { }", OwnAttributes, Settings, s_settingsContext, "[JsonRpcSchema(\"\")] public sealed record Broken;", FarContract.Replace("<returns>What it is.</returns>", "")).AddReferences(s_far);
        var result = GeneratorHost.CreateDriver(new DocumentationFile("Library", FarDocumentation)).RunGenerators(compilation).GetRunResult().Results[0];
        Assert.Contains("JRPC017", result.Diagnostics.Select(static diagnostic => diagnostic.Id));

        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var step in s_steps)
        {
            Assert.IsNotEmpty(result.TrackedSteps[step]);
            foreach (var (value, _) in result.TrackedSteps[step].SelectMany(static run => run.Outputs)) Visit(value, visited);
        }

        // A contract, its methods, parameters, types, ...
        Assert.IsGreaterThan(50, visited.Count);
    }

    private static void Visit(object? value, HashSet<object> visited)
    {
        // The descriptor of an error is a static object with its texts
        if (value is null or string or DiagnosticDescriptor || value.GetType() is { IsPrimitive: true } or { IsEnum: true } || !visited.Add(value)) return;
        Assert.IsFalse(value is ISymbol or SyntaxNode or SyntaxTree or Compilation or SemanticModel or Location or AttributeData, $"A model holds a {value.GetType()}");
        if (value is Array array)
        {
            foreach (var item in (IEnumerable)array) Visit(item, visited);
            return;
        }

        for (var type = value.GetType(); type is not null; type = type.BaseType)
        {
            foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)) Visit(field.GetValue(value), visited);
        }
    }

    [TestMethod]
    [DataRow(false, DisplayName = "Contract")]
    [DataRow(true, DisplayName = "Schema")]
    public void HalfTypedCodeNeverThrows(bool isSchema)
    {
        var source = isSchema ? Settings + "\n" + s_settingsContext : Contract + "\n" + OwnAttributes + "\n" + Types + "\n" + Context;
        var tokens = GeneratorHost.Parse(source, "Source.cs").GetRoot().DescendantTokens().Where(static token => token.Span.Length > 0).Select(static token => token.Span).ToArray();
        var original = GeneratorHost.Compile(source);
        Assert.IsGreaterThan(250, tokens.Length);
        Parallel.ForEach(tokens, token =>
        {
            // The file ends after the token, the token is missing, and the token is there twice
            foreach (var text in new[] { source[..token.End], source.Remove(token.Start, token.Length), source.Insert(token.End, " " + source.Substring(token.Start, token.Length)) })
            {
                var compilation = original.ReplaceSyntaxTree(original.SyntaxTrees[1], GeneratorHost.Parse(text, "File1.cs"));
                var result = GeneratorHost.CreateDriver().RunGenerators(compilation).GetRunResult().Results[0];
                Assert.IsNull(result.Exception, $"{result.Exception}\n\n{text}");
            }
        });
    }

    [TestMethod]
    [DataRow("IClock")]
    [DataRow("ICLOCK")]
    [DataRow("Iclock")]
    public void CopyOfAContractNeverThrows(string name)
    {
        var source = $$"""
            [JsonRpcContract("one", 1)] public interface IClock { Task SetAsync(CancellationToken cancellationToken); }
            [JsonRpcContract("two", 1)] public interface {{name}} { Task SetAsync(CancellationToken cancellationToken); }
            """;
        var (_, diagnostics, files) = GeneratorHost.Generate(GeneratorHost.Compile(source));

        // The compiler makes one interface of two with the same name
        CollectionAssert.AreEqual(name == "IClock" ? new[] { "JRPC002", "JRPC003" } : [], diagnostics.Select(static diagnostic => diagnostic.Id).Order().ToArray());
        Assert.HasCount(name == "IClock" ? 0 : 2, files);
    }
}
