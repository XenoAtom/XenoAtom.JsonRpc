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
            Task<ClockState> GetStateAsync(Kind kind = Kind.Two, CancellationToken cancellationToken = default);
            [JsonRpcPermission("set"), Deadline(2.5)]
            Task SetAsync(List<ClockState?> states, Fd file, Shape shape, ReadOnlyMemory<byte> bytes, ReadOnlyMemory<Kind> kinds, CancellationToken cancellationToken);
            Task<IAlarm?> OpenAlarmAsync(CancellationToken cancellationToken);
        }
        """;

    private const string Types = """
        /// <summary>The state.</summary>
        public sealed record ClockState(DateTimeOffset Now, int Size = 5, ReadOnlyMemory<int>? Numbers = null)
        {
            public string Text { get; set; } = Create();
            private static string Create()
            {
                return "a";
            }
        }
        public enum Kind { One, Two }
        [JsonDerivedType(typeof(Circle), "circle")] public abstract record Shape;
        public sealed record Circle(double Radius) : Shape;
        [JsonRpcObject] public interface IAlarm : IAsyncDisposable { [OneWay] Task RingAsync(int seconds, CancellationToken cancellationToken); }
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

    private static readonly string[] s_steps = [JsonRpcGenerator.ResultStep, JsonRpcGenerator.ContractStep, JsonRpcGenerator.NameStep, JsonRpcGenerator.DiagnosticStep, JsonRpcGenerator.AttributeStep, JsonRpcGenerator.SchemaResultStep, JsonRpcGenerator.SchemaStep, JsonRpcGenerator.SchemaNameStep];

    /// <summary>Runs the generator before and after an edit in the file with a text.</summary>
    private static (GeneratorRunResult Before, GeneratorRunResult After) Edit(string[] sources, string text, string replacement)
    {
        var compilation = GeneratorHost.Compile(sources);
        var driver = GeneratorHost.CreateDriver().RunGenerators(compilation);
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
        const string second = "[JsonRpcContract(\"sample.clock\", 1)] public interface ISecond { }";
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
    [DataRow("enum Kind { One, Two }", "enum Kind { One, Two, Three }")]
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
        var result = GeneratorHost.CreateDriver().RunGenerators(GeneratorHost.Compile(Contract, Types, Context + "[JsonRpcContract(\"\", 1)] public interface IBroken { }", OwnAttributes, Settings, s_settingsContext, "[JsonRpcSchema(\"\")] public sealed record Broken;")).GetRunResult().Results[0];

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
