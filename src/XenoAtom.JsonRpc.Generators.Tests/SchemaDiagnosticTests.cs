// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using Microsoft.CodeAnalysis;

namespace XenoAtom.JsonRpc.Generators.Tests;

/// <summary>
/// The errors of schemas. Each test marks the place of its errors.
/// </summary>
[TestClass]
public sealed class SchemaDiagnosticTests
{
    private const string Kind = "public enum Kind { /** <summary>1.</summary> */ One = 1, /** <summary>2.</summary> */ Two }";

    /// <summary>A valid schema with a member.</summary>
    private static string Settings(string members, string types = "") => $$"""
        {{SchemaTests.Usings}}
        /// <summary>The settings.</summary>
        [Settings("test", Risk.None, Json = typeof(SettingsJson))]
        public sealed record Settings
        {
            {{members}}
        }
        {{types}}
        {{Kind}}
        /// <summary>A part.</summary>
        public sealed record Part { /** <summary>The id.</summary> */ public int Id { get; init; } }
        """;

    private static string[] ExpectErrors(string members, string types = "") => GeneratorHost.ExpectErrors(Settings(members, types), SchemaTests.Attributes, SchemaTests.Context());

    private static string ExpectError(string property, string types = "") => ExpectErrors("/** <summary>The value.</summary> */ " + property, types).Single();

    [TestMethod]
    [DataRow("")]
    [DataRow("a/b")]
    [DataRow(".a")]
    public void InvalidName(string name)
    {
        GeneratorHost.ExpectErrors($$"""/** <summary>A.</summary> */ [{|JRPC001:JsonRpcSchema("{{name}}", Json = typeof(SettingsJson))|}] public sealed record Settings;""", SchemaTests.Context());
    }

    [TestMethod]
    public void SchemasWithTheSameName()
    {
        const string source = """
            /** <summary>A.</summary> */ [JsonRpcSchema("test", Json = typeof(SettingsJson))] public sealed record {|JRPC002:Settings|};
            /** <summary>A.</summary> */ [JsonRpcSchema("Test", Json = typeof(SettingsJson))] public sealed record {|JRPC002:Other|};
            """;
        var messages = GeneratorHost.ExpectErrors(source, SchemaTests.Context().Replace("[JsonSerializable", "[JsonSerializable(typeof(Other)), JsonSerializable").Replace("(typeof(Settings))]", "(typeof(Settings))]"));
        Assert.Contains("'test'", messages[0]);
        Assert.Contains("'Test'", messages[1]);
    }

    [TestMethod]
    public void DuplicateNamesPointToThePartsWithTheAttribute()
    {
        GeneratorHost.ExpectErrors("""
            public static partial class Outer { public sealed partial record Settings; }
            """, """
            public static partial class Outer
            {
                /** <summary>One.</summary> */ [JsonRpcSchema("same", Json = typeof(SettingsJson))]
                public sealed partial record {|JRPC002:Settings|};
            }
            /** <summary>Two.</summary> */ [JsonRpcSchema("SAME", Json = typeof(SettingsJson))]
            public sealed record {|JRPC002:Other|};
            """, SchemaTests.Context("Outer.Settings").Replace("[JsonSerializable", "[JsonSerializable(typeof(Other)), JsonSerializable"));
    }

    [TestMethod]
    public void ClassesThatCannotHaveASchema()
    {
        Assert.Contains("generic", GeneratorHost.ExpectErrors("/** <summary>A.</summary> */ [JsonRpcSchema(\"test\")] public sealed record {|JRPC012:Settings|}<T>;").Single());
        Assert.Contains("derived types", GeneratorHost.ExpectErrors("""
            /** <summary>A.</summary> */ [JsonRpcSchema("test", Json = typeof(SettingsJson)), JsonDerivedType(typeof(Derived), "a")] public abstract record {|JRPC014:Settings|};
            /** <summary>A.</summary> */ public sealed record Derived : Settings;
            """, SchemaTests.Context()).Single());
        GeneratorHost.ExpectErrors("/** <summary>A.</summary> */ [JsonRpcSchema(\"test\", Json = typeof(SettingsJson))] public abstract record {|JRPC014:Settings|};", SchemaTests.Context());
        Assert.Contains("more than one", GeneratorHost.ExpectErrors("/** <summary>A.</summary> */ [JsonRpcSchema(\"test\", Json = typeof(SettingsJson)), Settings(\"other\", Risk.None)] public sealed record {|JRPC012:Settings|};", SchemaTests.Attributes, SchemaTests.Context()).Single());
    }

    /// <summary>What a constructor sets is not in the source of the properties.</summary>
    [TestMethod]
    public void ConstructorWithABody()
    {
        ExpectErrors("public {|JRPC014:Settings|}() { X = 5; } /** <summary>X.</summary> */ public int X { get; init; }");
        ExpectErrors("/** <summary>X.</summary> */ public Dictionary<string, Entry> X { get; init; } = [];", "/** <summary>E.</summary> */ public sealed record Entry { public {|JRPC014:Entry|}() { } }");
    }

    [TestMethod]
    public void MissingDescriptions()
    {
        var messages = GeneratorHost.ExpectErrors("""
            [JsonRpcSchema("test", Json = typeof(SettingsJson))]
            public sealed record {|JRPC013:Settings|}
            {
                public int {|JRPC013:Size|} { get; init; }
                /// <summary> </summary>
                public Kind {|JRPC013:Kind|} { get; init; }
                /// <summary>The parts.</summary>
                public Dictionary<string, Part> Parts { get; init; } = [];
            }
            public enum Kind { {|JRPC013:One|}, /** <summary>2.</summary> */ Two }
            public sealed record {|JRPC013:Part|}(string {|JRPC013:Id|});
            """, SchemaTests.Context());
        Assert.Contains("'Settings' needs a <summary>", messages[0]);
        Assert.Contains("'Kind.One'", messages[3]);
    }

    [TestMethod]
    [DataRow("object")]
    [DataRow("DateOnly")]
    [DataRow("Guid")]
    [DataRow("DateTime")]
    [DataRow("DateTimeOffset")]
    [DataRow("TimeSpan")]
    [DataRow("byte[]")]
    [DataRow("ReadOnlyMemory<byte>")]
    [DataRow("HashSet<int>")]
    [DataRow("Part")]
    [DataRow("Part?")]
    [DataRow("Part[]")]
    [DataRow("string?[]")]
    [DataRow("int?[]")]
    [DataRow("string[]?")]
    [DataRow("int[][]")]
    [DataRow("Dictionary<string, Part>?")]
    [DataRow("Dictionary<string, Part?>")]
    [DataRow("Dictionary<string, string>")]
    [DataRow("Dictionary<string, int[]>")]
    [DataRow("Dictionary<int, Part>")]
    [DataRow("List<Dictionary<string, Part>>")]
    [DataRow("Access")]
    [DataRow("Fd")]
    [DataRow("IThing")]
    [DataRow("AttributeTargets")]
    [DataRow("DayOfWeek")]
    [DataRow("Settings")]
    public void TypesThatAreNotAllowed(string type)
    {
        ExpectError($$"""public {{type}} {|JRPC014:X|} { get; init; } = default!;""", """
            [Flags] public enum Access { /** <summary>1.</summary> */ None, /** <summary>2.</summary> */ Read }
            public sealed class Fd : IDisposable { public void Dispose() { } }
            [JsonRpcObject] public interface IThing : IAsyncDisposable;
            """);
    }

    [TestMethod]
    public void AttachmentsAreOnlyForContracts()
    {
        var message = GeneratorHost.ExpectErrors("""
            [assembly: JsonRpcAttachment(typeof(Fd), typeof(FdConverter))]
            /** <summary>A.</summary> */ [JsonRpcSchema("test", Json = typeof(SettingsJson))] public sealed record Settings { /** <summary>X.</summary> */ public Fd? {|JRPC014:X|} { get; init; } }
            public sealed class Fd : IDisposable { public void Dispose() { } }
            public sealed class FdConverter : JsonConverter<Fd> { public override Fd? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => null; public override void Write(Utf8JsonWriter writer, Fd value, JsonSerializerOptions options) { } }
            """, SchemaTests.Context()).Single();
        Assert.Contains("only a contract", message);
    }

    /// <summary>A schema rejects types of another project before looking for their descriptions, even with its source or documentation file.</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    public void TypesOfAnotherProject(bool isSource, bool hasDocumentation)
    {
        const string library = """
            /** <summary>A.</summary> */ public enum Far { /** <summary>1.</summary> */ One }
            public enum FarBare { One }
            /** <summary>A.</summary> */ public sealed record FarPart { /** <summary>1.</summary> */ public int X { get; init; } = 5; }
            public abstract record FarBase { /** <summary>1.</summary> */ public int Y { get; init; } = 5; }
            """;
        var compiled = GeneratorHost.CompileLibrary(library, out var documentation);
        Assert.Contains("F:Far.One", documentation);
        var reference = isSource ? GeneratorHost.Compile(library).WithAssemblyName("Library").ToMetadataReference() : compiled;
        var file = new DocumentationFile("Library", documentation);
        var messages = GeneratorHost.ExpectErrors([reference], hasDocumentation ? [file] : [], """
            /// <summary>A.</summary>
            [JsonRpcSchema("test", Json = typeof(SettingsJson))]
            public sealed record Settings
            {
                /** <summary>X.</summary> */ public Far {|JRPC014:Far|} { get; init; }
                /** <summary>X.</summary> */ public Far? {|JRPC014:Optional|} { get; init; }
                /** <summary>X.</summary> */ public List<Far> {|JRPC014:Items|} { get; init; } = [];
                /** <summary>X.</summary> */ public Far[] {|JRPC014:Values|} { get; init; } = [];
                /** <summary>X.</summary> */ public FarBare {|JRPC014:Bare|} { get; init; }
                /** <summary>X.</summary> */ public Dictionary<string, FarPart> {|JRPC014:Parts|} { get; init; } = [];
            }
            /** <summary>A.</summary> */ [JsonRpcSchema("test2", Json = typeof(SettingsJson))] public sealed record {|JRPC014:Derived|} : FarBase;
            """, SchemaTests.Context().Replace("[JsonSerializable", "[JsonSerializable(typeof(Derived)), JsonSerializable"));
        foreach (var message in messages) Assert.Contains("it must be in this project", message);
        Assert.AreEqual(0, file.Reads);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ExternalTypesAreRejectedBeforeCheckingTheirMembers(bool isSource)
    {
        const string library = "public sealed record Entry { public object? Unsupported { get; init; } }";
        var reference = isSource ? GeneratorHost.Compile(library).WithAssemblyName("Library").ToMetadataReference() : GeneratorHost.CompileLibrary(library);
        GeneratorHost.ExpectErrors([reference], Settings("/** <summary>Entries.</summary> */ public Dictionary<string, Entry> {|JRPC014:Entries|} { get; init; } = [];"), SchemaTests.Attributes, SchemaTests.Context());
    }

    [TestMethod]
    public void TooManyLevels()
    {
        Assert.Contains("level 7", GeneratorHost.ExpectErrors(SchemaTests.Levels("public Dictionary<string, Seven> {|JRPC014:Values|} { get; init; } = [];") + "/** <summary>7.</summary> */ public sealed record Seven { /** <summary>8.</summary> */ public int Eight { get; init; } }", SchemaTests.Context()).Single());
    }

    [TestMethod]
    public void TooLarge()
    {
        const string source = "/** <summary>A.</summary> */ [JsonRpcSchema(\"test\", Json = typeof(SettingsJson))] public sealed record Settings { /** <summary>LONG</summary> */ public int X { get; init; } }";
        var size = SchemaTests.Describe(source, SchemaTests.Context()).Length - "LONG".Length;

        // Bytes, and not characters
        Assert.AreEqual(32 * 1024, System.Text.Encoding.UTF8.GetByteCount(SchemaTests.Describe(source.Replace("LONG", "é" + new string('a', 32 * 1024 - size - 2)), SchemaTests.Context())));
        var message = GeneratorHost.ExpectErrors(source.Replace("LONG", "é" + new string('a', 32 * 1024 - size - 1)).Replace("record Settings", "record {|JRPC012:Settings|}"), SchemaTests.Context()).Single();
        Assert.Contains("32769 bytes", message);
    }

    [TestMethod]
    [DataRow("public string {|JRPC015:X|} { get; init; }")]
    [DataRow("public string {|JRPC015:X|} { get; init; } = null!;")]
    [DataRow("public string {|JRPC015:X|} { get; init; } = default!;")]
    [DataRow("public string {|JRPC015:X|} { get; init; } = string.Empty;")]
    [DataRow("public string {|JRPC015:X|} { get; init; } = \"\\ud800\";")]
    [DataRow("public string {|JRPC015:X|} { get; init; } = Environment.NewLine;")]
    [DataRow("public string[] {|JRPC015:X|} { get; init; }")]
    [DataRow("public string[] {|JRPC015:X|} { get; init; } = null!;")]
    [DataRow("public string[] {|JRPC015:X|} { get; init; } = [\"a\"];")]
    [DataRow("public string[] {|JRPC015:X|} { get; init; } = new string[0];")]
    [DataRow("public Dictionary<string, Part> {|JRPC015:X|} { get; init; } = new();")]
    [DataRow("public int {|JRPC015:X|} { get; init; } = int.Parse(\"5\");")]
    [DataRow("public double {|JRPC015:X|} { get; init; } = double.NaN;")]
    [DataRow("public float {|JRPC015:X|} { get; init; } = float.PositiveInfinity;")]
    [DataRow("public Kind {|JRPC015:X|} { get; init; }")]
    [DataRow("public Kind {|JRPC015:X|} { get; init; } = (Kind)7;")]
    [DataRow("public required int {|JRPC015:X|} { get; init; }")]
    [DataRow("[JsonRequired] public int {|JRPC015:X|} { get; init; }")]
    [DataRow("[Range(1, 5)] public int {|JRPC015:X|} { get; init; }")]
    [DataRow("[Range(1, 5)] public int {|JRPC015:X|} { get; init; } = 6;")]
    [DataRow("[Range(0.5, 5)] public double {|JRPC015:X|} { get; init; } = 0.25;")]
    [DataRow("[StringLength(3, MinimumLength = 1)] public string {|JRPC015:X|} { get; init; } = \"\";")]
    [DataRow("[StringLength(3)] public string {|JRPC015:X|} { get; init; } = \"abcd\";")]
    public void DefaultValuesThatAreNotPossible(string property)
    {
        ExpectError(property);
    }

    [TestMethod]
    public void PositionalParameterWithoutADefaultValue()
    {
        GeneratorHost.ExpectErrors("""
            /// <summary>The settings.</summary>
            /// <param name="Size">The size.</param>
            [JsonRpcSchema("test", Json = typeof(SettingsJson))] public sealed record Settings(int {|JRPC015:Size|});
            """, SchemaTests.Context());
    }

    [TestMethod]
    [DataRow("[{|JRPC016:MaxCount(5)|}] public int X { get; init; }")]
    [DataRow("[{|JRPC016:MaxCount(0)|}] public int[] X { get; init; } = [];")]
    [DataRow("[{|JRPC016:Range(1, 5)|}] public string? X { get; init; }")]
    [DataRow("[{|JRPC016:Range(1, 5)|}] public bool X { get; init; }")]
    [DataRow("[{|JRPC016:Range(5, 1)|}] public int X { get; init; }")]
    [DataRow("[{|JRPC016:Range(0, 256)|}] public byte X { get; init; }")]
    [DataRow("[{|JRPC016:Range(0, 0.5)|}] public int X { get; init; }")]
    [DataRow("[{|JRPC016:Range(0, 1e19)|}] public long X { get; init; }")]
    [DataRow("[{|JRPC016:Range(0, 1e300)|}] public float X { get; init; }")]
    [DataRow("[{|JRPC016:Range(0, 16777217)|}] public float X { get; init; }")]
    [DataRow("[{|JRPC016:Range(1e-60, 1)|}] public float X { get; init; }")]
    [DataRow("[{|JRPC016:Range(1e-60, 1)|}] public decimal X { get; init; }")]
    [DataRow("[{|JRPC016:Range(0, 1e300)|}] public decimal X { get; init; }")]
    [DataRow("[{|JRPC016:Range(double.NaN, 1)|}] public double X { get; init; }")]
    [DataRow("[{|JRPC016:Range(double.PositiveInfinity, 1)|}] public double X { get; init; }")]
    [DataRow("[{|JRPC016:Range(typeof(decimal), \"0\", \"1\")|}] public decimal X { get; init; }")]
    [DataRow("[{|JRPC016:Range(0, 1, MaximumIsExclusive = true)|}] public double X { get; init; }")]
    [DataRow("[{|JRPC016:StringLength(5)|}] public int X { get; init; }")]
    [DataRow("[{|JRPC016:StringLength(-1)|}] public string? X { get; init; }")]
    [DataRow("[{|JRPC016:StringLength(1, MinimumLength = 2)|}] public string? X { get; init; }")]
    [DataRow("[{|JRPC016:Required|}] public string? X { get; init; }")]
    [DataRow("[{|JRPC016:RegularExpression(\"a\")|}] public string? X { get; init; }")]
    [DataRow("[{|JRPC016:Port|}] public int X { get; init; }")]
    [DataRow("[{|JRPC016:TextFormat(TextFormat.Address)|}] public int X { get; init; }")]
    [DataRow("[{|JRPC016:TextFormat(TextFormat.Address)|}] public Dictionary<string, Part> X { get; init; } = [];")]
    [DataRow("[{|JRPC016:KeyFormat(TextFormat.Address)|}] public string[] X { get; init; } = [];")]
    [DataRow("[{|JRPC016:Unit(\"s\")|}] public int X { get; init; }")]
    [DataRow("[{|JRPC016:Texts(\"s\")|}] public int X { get; init; }")]
    [DataRow("[{|JRPC016:Marker(\"s\")|}] public int X { get; init; }")]
    [DataRow("[{|JRPC016:Replaced(\"s\")|}] public int X { get; init; }")]
    [DataRow("[First(\"s\"), {|JRPC016:Second(\"s\")|}] public int X { get; init; }")]
    public void LimitsAndKeywordsThatAreNotPossible(string property)
    {
        ExpectError(property, """
            public sealed class PortAttribute() : RangeAttribute(1, 65535);
            public sealed class UnitAttribute([JsonRpcSchemaKeyword("unit")] string unit) : Attribute { public string Unit => unit; }
            public sealed class TextsAttribute([JsonRpcSchemaKeyword("x-enum-descriptions")] string unit) : Attribute { public string Unit => unit; }
            public sealed class MarkerAttribute([JsonRpcSchemaKeyword("x-jsonrpc-schema")] string unit) : Attribute { public string Unit => unit; }
            public sealed class ReplacedAttribute([JsonRpcSchemaKeyword("x-replaced-by")] string unit) : Attribute { public string Unit => unit; }
            public sealed class FirstAttribute([JsonRpcSchemaKeyword("x-unit")] string unit) : Attribute { public string Unit => unit; }
            public sealed class SecondAttribute([JsonRpcSchemaKeyword("x-unit")] string unit) : Attribute { public string Unit => unit; }
            """);
    }

    [TestMethod]
    [DataRow("nameof(X)", "a property cannot replace itself")]
    [DataRow("\"Missing\"", "'Missing' is not the C# name of a public property in the schema of 'Settings'")]
    [DataRow("\"other\"", "'other' is not the C# name of a public property in the schema of 'Settings'")] // The name in JSON
    [DataRow("nameof(Ignored)", "'Ignored' is not the C# name of a public property in the schema of 'Settings'")]
    [DataRow("nameof(InheritedIgnored)", "'InheritedIgnored' is not the C# name of a public property in the schema of 'Settings'")]
    [DataRow("nameof(OverriddenIgnored)", "'OverriddenIgnored' is not the C# name of a public property in the schema of 'Settings'")]
    [DataRow("nameof(Internal)", "'Internal' is not the C# name of a public property in the schema of 'Settings'")]
    [DataRow("nameof(Static)", "'Static' is not the C# name of a public property in the schema of 'Settings'")]
    [DataRow("nameof(Method)", "'Method' is not the C# name of a public property in the schema of 'Settings'")]
    [DataRow("\"\"", "use the C# name of a public property in the schema of 'Settings'")]
    [DataRow("null!", "use the C# name of a public property in the schema of 'Settings'")]
    [DataRow("nameof(Old)", "'Old' is replaced too. Use the name of the newest property")]
    [DataRow("nameof(InheritedOld)", "'InheritedOld' is replaced too. Use the name of the newest property")]
    [DataRow("nameof(PositionalOld)", "'PositionalOld' is replaced too. Use the name of the newest property")]
    public void ReplacementsThatAreNotPossible(string name, string expected)
    {
        var message = GeneratorHost.ExpectErrors($$"""
            public record Base
            {
                [JsonIgnore] public int InheritedIgnored { get; init; }
                /// <summary>The overridden one.</summary>
                public virtual int OverriddenIgnored { get; init; }
                /// <summary>The old one of the base.</summary>
                [ReplacedBy("Other")] public int InheritedOld { get; init; }
            }
            /// <summary>The settings.</summary>
            /// <param name="PositionalOld">The old parameter.</param>
            [JsonRpcSchema("test", Json = typeof(SettingsJson))]
            public sealed record Settings([ReplacedBy("Other")] int PositionalOld = 0) : Base
            {
                /// <summary>The value.</summary>
                [{|JRPC016:ReplacedBy({{name}})|}] public int X { get; init; }
                /// <summary>The old one.</summary>
                [ReplacedBy(nameof(Other))] public int Old { get; init; }
                /// <summary>The other one.</summary>
                public int Other { get; init; }
                [JsonIgnore] public int Ignored { get; init; }
                [JsonIgnore] public override int OverriddenIgnored { get; init; }
                internal int Internal { get; init; }
                public static int Static { get; set; }
                public void Method() { }
            }
            """, SchemaTests.Context()).Single();
        Assert.StartsWith($"[ReplacedBy] is invalid on 'X': {expected}", message);
    }

    [TestMethod]
    public void IgnoredVirtualPropertyAlsoHidesTheVirtualPropertyOfTheSameType()
    {
        GeneratorHost.ExpectErrors("""
            public record Base
            {
                /// <summary>The base property.</summary>
                public virtual int Hidden { get; init; }
            }
            /// <summary>The settings.</summary>
            [JsonRpcSchema("test", Json = typeof(SettingsJson))]
            public record Settings : Base
            {
                /// <summary>The old value.</summary>
                [{|JRPC016:ReplacedBy(nameof(Hidden))|}] public int Old { get; init; }
                [JsonIgnore] public new virtual int Hidden { get; init; }
            }
            """, SchemaTests.Context());
    }

    [TestMethod]
    public void PropertiesThatReplaceEachOther()
    {
        ExpectErrors("""
            /** <summary>One.</summary> */ [{|JRPC016:ReplacedBy(nameof(Two))|}] public int One { get; init; }
            /** <summary>Two.</summary> */ [{|JRPC016:ReplacedBy(nameof(One))|}] public int Two { get; init; }
            """);
    }

    /// <summary>Also when the nested record has the property from the same base class as the root record, which can have the mark.</summary>
    [TestMethod]
    public void PropertyOfANestedRecordCannotBeReplaced()
    {
        const string parts = "/** <summary>The parts.</summary> */ public Dictionary<string, Entry> Parts { get; init; } = [];";
        var message = ExpectErrors(parts, """
            /// <summary>An entry.</summary>
            public sealed record Entry
            {
                /// <summary>The old one.</summary>
                [{|JRPC016:ReplacedBy(nameof(New))|}] public int Old { get; init; }
                /// <summary>The new one.</summary>
                public int New { get; init; }
            }
            """).Single();
        Assert.AreEqual("[ReplacedBy] is invalid on 'Old': it is only for a property of the root record 'Settings'", message);

        const string types = """
            public record Base
            {
                /// <summary>The old one.</summary>
                [{|JRPC016:ReplacedBy(nameof(New))|}] public int Old { get; init; }
                /// <summary>The new one.</summary>
                public int New { get; init; }
            }
            /// <summary>An entry.</summary>
            public sealed record Entry : Base;
            """;
        GeneratorHost.ExpectErrors(Settings(parts, types).Replace("record Settings", "record Settings : Base"), SchemaTests.Attributes, SchemaTests.Context());
    }

    [TestMethod]
    public void ReplacementOfAParameterCannotBeSetTwice()
    {
        var message = GeneratorHost.ExpectErrors("""
            /// <summary>The settings.</summary>
            /// <param name="Old">The old one.</param>
            /// <param name="New">The new one.</param>
            [JsonRpcSchema("test", Json = typeof(SettingsJson))]
            public sealed record Settings([property: ReplacedBy("New")] [{|JRPC016:ReplacedBy("New")|}] int Old = 2, int New = 3);
            """, SchemaTests.Context()).Single();
        Assert.Contains("set it on either the property or its parameter, not both", message);
    }

    [TestMethod]
    public void UnnamedEnumKeyword()
    {
        ExpectError("[{|JRPC016:TextFormat((TextFormat)55)|}] public string? X { get; init; }");
    }

    [TestMethod]
    [DataRow("[{|JRPC016:BelongsTo(\"Missing\")|}] public int X { get; init; }", "[BelongsTo] is invalid on 'X': 'Missing' is not the C# name of a public property in the schema of 'Settings'")]
    [DataRow("[{|JRPC016:BelongsTo(\"x\")|}] public int X { get; init; }", "[BelongsTo] is invalid on 'X': 'x' is not the C# name of a public property in the schema of 'Settings'")] // The name in JSON
    [DataRow("[{|JRPC016:BelongsTo(nameof(X), \"Hidden\")|}] public int X { get; init; } [JsonIgnore] public int Hidden { get; init; }", "[BelongsTo] is invalid on 'X': 'Hidden' is not the C# name of a public property in the schema of 'Settings'")]
    public void KeywordMustNameAPropertyInTheSchema(string property, string expected)
    {
        Assert.AreEqual(expected, ExpectError(property, SchemaTests.Secrets));
    }

    [TestMethod]
    [DataRow("false")]
    [DataRow("new int[0]")]
    [DataRow("new string[] { null! }")]
    [DataRow("new object[] { new string[] { nameof(X) } }")]
    [DataRow("new object[] { (string[]?)null }")]
    public void PropertyNamesMustBeStrings(string argument)
    {
        var message = ExpectError($"[{{|JRPC016:Link({argument})|}}] public int X {{ get; init; }}", """
            public sealed class LinkAttribute([JsonRpcSchemaKeyword("x-link", IsPropertyName = true)] object name) : Attribute { public object Name => name; }
            """);
        Assert.Contains("a string or an array of strings", message);
    }

    [TestMethod]
    public void InheritedKeywordCannotNameAnIgnoredOverride()
    {
        var message = GeneratorHost.ExpectErrors("""
            public record Base
            {
                /// <summary>The name.</summary>
                public virtual string? Name { get; init; }
                /// <summary>The password.</summary>
                [{|JRPC016:BelongsTo(nameof(Name))|}] public Secret? Password { get; init; }
            }
            /// <summary>The settings.</summary>
            [JsonRpcSchema("test", Json = typeof(SettingsJson))]
            public sealed record Settings : Base { [JsonIgnore] public override string? Name { get; init; } }
            """, SchemaTests.Secrets, SchemaTests.Context()).Single();
        Assert.Contains("the schema of 'Settings'", message);
    }

    [TestMethod]
    public void KeywordOfARecordCannotNameAProperty()
    {
        var message = GeneratorHost.ExpectErrors("""
            public sealed class MainAttribute([JsonRpcSchemaKeyword("x-main", IsPropertyName = true)] string name) : Attribute { public string Name => name; }
            /** <summary>The settings.</summary> */ [JsonRpcSchema("test", Json = typeof(SettingsJson)), {|JRPC016:Main("X")|}]
            public sealed record Settings { /** <summary>X.</summary> */ public int X { get; init; } }
            """, SchemaTests.Context()).Single();
        Assert.Contains("apply this keyword to a property or its positional parameter", message);
    }

    [TestMethod]
    [DataRow("public Text {|JRPC015:X|} { get; init; } = new();", OnlyNull)]
    [DataRow("public Text? {|JRPC015:X|} { get; init; } = new();", OnlyNull)]
    [DataRow("public Text {|JRPC015:X|} { get; init; }", OnlyNull)]
    [DataRow("public Text? {|JRPC015:X|} { get; init; } = \"hunter2\";", OnlyNull)] // The compiler finds a constant before the conversion operator
    [DataRow("public Text? {|JRPC015:X|} { get; init; } = Hidden; private const string Hidden = \"hunter2\";", OnlyNull)]
    [DataRow("public Text? {|JRPC015:X|} { get; init; } = (string?)null;", OnlyNull)]
    [DataRow("public Text? {|JRPC015:X|} { get; init; } = default(Text);", OnlyNull)]
    [DataRow("public Text? {|JRPC015:X|} { get; init; } = (Text)default;", OnlyNull)]
    [DataRow("public Wrong? {|JRPC014:X|} { get; init; }", "[JsonConverter]")]
    [DataRow("public Mismatch? {|JRPC014:X|} { get; init; }", "[JsonConverter]")]
    [DataRow("public Plain? {|JRPC014:X|} { get; init; }", "a type with [JsonRpcSchemaString] needs a [JsonConverter] that reads and writes a string")]
    public void InvalidSchemaString(string property, string expected)
    {
        var message = ExpectError(property, """
            [JsonRpcSchemaString, JsonConverter(typeof(TextConverter))] public struct Text { public static implicit operator Text(string? text) => default; }
            [JsonRpcSchemaString] public sealed class Plain;
            [JsonRpcSchemaString, JsonConverter(typeof(string))] public sealed class Wrong;
            [JsonRpcSchemaString, JsonConverter(typeof(TextConverter))] public sealed class Mismatch;
            public sealed class TextConverter : JsonConverter<Text>
            {
                public override Text Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => default;
                public override void Write(Utf8JsonWriter writer, Text value, JsonSerializerOptions options) => writer.WriteStringValue("");
            }
            """);
        Assert.Contains(expected, message);
        Assert.DoesNotContain("hunter2", message);
    }

    private const string OnlyNull = "an optional member with [JsonRpcSchemaString] must allow null and default to null";

    [TestMethod]
    public void WriteOnlyDefaultsAreNotPublished()
    {
        var message = ExpectError("public Secret? {|JRPC015:X|} { get; init; } = new() { Text = \"hunter2\" };", SchemaTests.Secrets);
        Assert.Contains(OnlyNull, message);
        Assert.DoesNotContain("hunter2", message);
    }

    [TestMethod]
    public void SchemaStringCannotBeTheRoot()
    {
        GeneratorHost.ExpectErrors(SchemaTests.Secrets.Replace("public sealed class Secret {", """
            [JsonRpcSchema("test", Json = typeof(SettingsJson))]
            public sealed class {|JRPC012:Secret|} {
            """), SchemaTests.Context("Secret"));
    }

    [TestMethod]
    public void SchemaStringCannotChangeAContract()
    {
        var message = GeneratorHost.ExpectErrors("""
            [JsonRpcContract("test", 1, Json = typeof(SettingsJson))]
            public interface IContract { Task SetAsync(Color color, CancellationToken cancellationToken); }
            """, SchemaTests.Secrets.Replace("struct Color", "struct {|JRPC005:Color|}"), SchemaTests.Context("Color")).Single();
        Assert.Contains("[JsonConverter]", message);
    }

    [TestMethod]
    public void MemberCannotRepeatAKeywordOfItsType()
    {
        Assert.Contains("another attribute already specifies 'x-secret'", ExpectError("[{|JRPC016:Mark(true)|}] public Secret? X { get; init; }", SchemaTests.Secrets));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void InvalidKeywordInAnotherProjectIsReportedAtTheProperty(bool isSource)
    {
        var types = SchemaTests.Secrets.Replace("x-secret", "invalid");
        var library = isSource ? GeneratorHost.Compile(types).WithAssemblyName("Library").ToMetadataReference() : GeneratorHost.CompileLibrary(types);
        GeneratorHost.ExpectErrors([library], Settings("/** <summary>The password.</summary> */ public Secret? {|JRPC016:Password|} { get; init; }"), SchemaTests.Attributes, SchemaTests.Context());
    }

    [TestMethod]
    public void PartialPropertyCannotHideAnInitializer()
    {
        var message = GeneratorHost.ExpectErrors("""
            /// <summary>The settings.</summary>
            [JsonRpcSchema("test", Json = typeof(SettingsJson))]
            public sealed partial record Settings
            {
                /// <summary>The password.</summary>
                public partial Secret? {|JRPC014:Password|} { get; set; }
            }
            """, """
            public partial record Settings
            {
                public partial Secret? Password { get => field; set => field = value; } = new() { Text = "hunter2" };
            }
            """, SchemaTests.Secrets, SchemaTests.Context()).Single();
        Assert.DoesNotContain("hunter2", message);
    }

    [TestMethod]
    public void InvalidKeywordTarget()
    {
        ExpectError("[{|JRPC016:Unit|}] public int X { get; init; }", """
            public sealed class UnitAttribute([JsonRpcSchemaKeyword("x-unit", Target = (JsonRpcSchemaTarget)42)] string unit = "s") : Attribute { public string Unit => unit; }
            """);
    }

    [TestMethod]
    public void ValidationIsNotLostOnABaseType()
    {
        GeneratorHost.ExpectErrors(SchemaTests.Usings + """
            public sealed class CheckAttribute : ValidationAttribute;
            [{|JRPC016:Check|}] public record Base;
            /** <summary>The settings.</summary> */ [JsonRpcSchema("test", Json = typeof(SettingsJson))]
            public sealed record Settings : Base;
            """, SchemaTests.Context());
    }

    [TestMethod]
    public void ConstructorAndAccessorCodeCannotChangeDefaults()
    {
        ExpectError("public int {|JRPC014:X|} { get => 5; init { } }");
        GeneratorHost.ExpectErrors("""
            /// <summary>The settings.</summary>
            [JsonRpcSchema("test", Json = typeof(SettingsJson))]
            public sealed record Settings(int {|JRPC014:Size|} = 5)
            {
                /// <summary>The size.</summary>
                public int Size { get; init; } = 42;
            }
            """, SchemaTests.Context());
        GeneratorHost.ExpectErrors("""
            /// <param name="X">The value.</param>
            public record Base(int X = 5);
            /// <summary>The settings.</summary>
            [JsonRpcSchema("test", Json = typeof(SettingsJson))]
            public sealed record Settings() : {|JRPC014:Base(42)|};
            """, SchemaTests.Context());
    }

    [TestMethod]
    public void OldJsonLosesAnInheritedInitDefault()
    {
        var compilation = GeneratorHost.CompileWithOldJson("""
            /// <param name="X">The value.</param>
            public record Base(int X = 5);
            /** <summary>The settings.</summary> */ [JsonRpcSchema("test", Json = typeof(SettingsJson))]
            public sealed record Settings : Base;
            """ + SchemaTests.Context());
        var error = GeneratorHost.Generate(compilation).Diagnostics.Single();
        Assert.AreEqual("JRPC014", error.Id);
        Assert.Contains("before .NET 11", error.GetMessage());
    }

    [TestMethod]
    public void OldJsonLosesAnInitDefault()
    {
        var compilation = GeneratorHost.CompileWithOldJson(Settings("/** <summary>Value.</summary> */ public int X { get; init; } = 5;") + SchemaTests.Attributes + SchemaTests.Context());
        var error = GeneratorHost.Generate(compilation).Diagnostics.Single();
        Assert.AreEqual("JRPC014", error.Id);
        Assert.Contains("before .NET 11", error.GetMessage());
    }

    [TestMethod]
    public void PositionalDefaultsMustBeRepresentable()
    {
        GeneratorHost.ExpectErrors("""
            /// <summary>The settings.</summary>
            /// <param name="X">The value.</param>
            [JsonRpcSchema("test", Json = typeof(SettingsJson))]
            public sealed record Settings(double {|JRPC015:X|} = double.NaN);
            """, SchemaTests.Context());
    }

    [TestMethod]
    public void EnumValuesMustBeDistinctAndNonempty()
    {
        ExpectError("public Test? X { get; init; }", "public enum {|JRPC014:Test|} { }");
        ExpectError("public Test? X { get; init; }", """
            public enum Test : ulong { /** <summary>First.</summary> */ First = ulong.MaxValue, /** <summary>Second.</summary> */ {|JRPC014:Second|} = First }
            """);
    }

    [TestMethod]
    public void LimitsCannotBeSetTwice()
    {
        GeneratorHost.ExpectErrors(SchemaTests.Usings + """
            /// <summary>The settings.</summary>
            /// <param name="Size">The size.</param>
            [JsonRpcSchema("test", Json = typeof(SettingsJson))]
            public sealed record Settings([property: Range(0, 5)] [{|JRPC016:Range(0, 9)|}] int Size = 2);
            """, SchemaTests.Context());
    }

    [TestMethod]
    public void HiddenPropertyAndInaccessibleRecord()
    {
        GeneratorHost.ExpectErrors("""
            public record Base { /** <summary>Old.</summary> */ public int X { get; init; } }
            /** <summary>The settings.</summary> */ [JsonRpcSchema("test", Json = typeof(SettingsJson))]
            public sealed record Settings : Base { /** <summary>New.</summary> */ public new int {|JRPC014:X|} { get; init; } }
            """, SchemaTests.Context());
        GeneratorHost.ExpectErrors("""
            public partial class Outer
            {
                /** <summary>The settings.</summary> */ [JsonRpcSchema("test", Json = typeof(SettingsJson))]
                private sealed record {|JRPC012:Settings|};
            }
            """);
    }

    [TestMethod]
    public void ContextOfASchema()
    {
        const string record = "/** <summary>A.</summary> */ [{|JRPC007:JsonRpcSchema(\"test\")|}] public sealed record Settings;";
        Assert.AreEqual("The schema 'test' needs a JsonSerializerContext: set Json = typeof(...) in its attribute to one with [JsonSerializable(typeof(Settings))]", GeneratorHost.ExpectErrors(record).Single());

        const string valid = "/** <summary>A.</summary> */ [JsonRpcSchema(\"test\", Json = typeof(SettingsJson))] public sealed record Settings { /** <summary>A.</summary> */ public Kind X { get; init; } = Kind.One; } " + Kind;
        Assert.Contains("The schema 'test' uses the type 'Settings': add [JsonSerializable(typeof(Settings))]", GeneratorHost.ExpectErrors(valid, SchemaTests.Context("int").Replace("SettingsJson", "{|JRPC007:SettingsJson|}")).Single());
        Assert.Contains("because the schema has enums", GeneratorHost.ExpectErrors(valid, SchemaTests.Context().Replace(", UseStringEnumConverter = true", "").Replace("SettingsJson", "{|JRPC008:SettingsJson|}")).Single());
    }

    /// <summary>An IDE gives the source of another project that it has open, so the context has syntax that does not belong to this one.</summary>
    [TestMethod]
    public void ContextOfAProjectThatIsOpen()
    {
        var library = GeneratorHost.Generate(GeneratorHost.Compile(GeneratorHost.ContextOptions + " [JsonSerializable(typeof(int))] public sealed partial class FarJson : JsonSerializerContext;").WithAssemblyName("Library")).Output;

        var message = GeneratorHost.ExpectErrors([library.ToMetadataReference()], "/** <summary>A.</summary> */ [{|JRPC007:JsonRpcSchema(\"test\", Json = typeof(FarJson))|}] public sealed record Settings;").Single();

        Assert.Contains("add [JsonSerializable(typeof(Settings))] to 'FarJson'", message);
    }

    [TestMethod]
    [DataRow("public sealed class MyAttribute(string name) : JsonRpcSchemaAttribute({|JRPC001:\"acme.\" + name|});")]
    [DataRow("public sealed class MyAttribute : JsonRpcSchemaAttribute { public MyAttribute(string name) : base(name) { {|JRPC001:Json = typeof(string)|}; } }")]
    [DataRow("public sealed class MyAttribute(string name) : JsonRpcSchemaAttribute(name) { [JsonRpcSchemaKeyword(\"x-live\")] public bool IsLive { get; set; } {|JRPC001:= true|}; }")]
    [DataRow("public sealed class UnitAttribute : Attribute { public UnitAttribute() { {|JRPC001:Unit = \"s\"|}; Other = 1; } [JsonRpcSchemaKeyword(\"x-unit\")] public string? Unit { get; set; } public int Other { get; set; } = 1; }")]
    [DataRow("public sealed class MyAttribute(string name, int size) : JsonRpcSchemaAttribute(name) { public int Size { get; } = size; }")]
    public void AttributesThatDerive(string source)
    {
        GeneratorHost.ExpectErrors(source);
    }

    [TestMethod]
    public void DerivedAttributeNeedsTheNameOfTheParameter()
    {
        Assert.Contains("'name'", GeneratorHost.ExpectErrors("""
            /** <summary>A.</summary> */ [{|JRPC001:My("test", Json = typeof(SettingsJson))|}] public sealed record Settings;
            public sealed class MyAttribute(string text) : JsonRpcSchemaAttribute(text);
            """, SchemaTests.Context()).Single());
    }
}
