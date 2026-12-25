// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text.Json;
using XenoAtom.JsonRpc.Build;

namespace XenoAtom.JsonRpc.Generators.Tests;

/// <summary>
/// The comparison of a schema with the published one. Each row of the table in <see cref="SchemaComparer"/> has a test.
/// </summary>
[TestClass]
public sealed class SchemaComparerTests
{
    private const string Source = SchemaTests.Usings + """
        /// <summary>The settings.</summary>
        [Settings("test", Risk.None, Json = typeof(SettingsJson))]
        public sealed record Settings
        {
            /// <summary>The size.</summary>
            [Range(1, 9)] public int Size { get; init; } = 5;
            /// <summary>The count.</summary>
            public long Count { get; init; }
            /// <summary>The factor.</summary>
            [Range(0, 1e30)] public double Factor { get; init; }
            /// <summary>The name.</summary>
            [StringLength(8, MinimumLength = 1), TextFormat(TextFormat.Address)] public string Name { get; init; } = "abc";
            /// <summary>The note.</summary>
            public string? Note { get; init; }
            /// <summary>The kind.</summary>
            public Kind Kind { get; init; }
            /// <summary>The texts.</summary>
            [MaxCount(4), StringLength(5)] public string[] Texts { get; init; } = [];
            /// <summary>The parts.</summary>
            [MaxCount(3), KeyFormat(TextFormat.Address)] public Dictionary<string, Part> Parts { get; init; } = [];
        }
        /// <summary>A part.</summary>
        public sealed record Part
        {
            /// <summary>The id.</summary>
            public required string Id { get; init; }
            /// <summary>The weight.</summary>
            public int Weight { get; init; }
        }
        public enum Kind { /** <summary>1.</summary> */ One, /** <summary>2.</summary> */ Two }
        """;

    private static readonly Lazy<string> s_published = new(static () => Describe(Source));

    private static string Describe(string source) => SchemaTests.Describe(source, SchemaTests.Attributes, SchemaTests.Context());

    private static string Change(string text, string replacement)
    {
        Assert.Contains(text, Source);
        return Describe(Source.Replace(text, replacement));
    }

    private static string[] Compare(string oldSchema, string newSchema)
    {
        using var oldDocument = JsonDocument.Parse(oldSchema);
        using var newDocument = JsonDocument.Parse(newSchema);
        return [.. SchemaComparer.Compare(oldDocument.RootElement, newDocument.RootElement).Select(static change => (change.IsBreaking ? "breaking: " : "compatible: ") + change.Text)];
    }

    [TestMethod]
    // Members and values
    [DataRow("public string? Note { get; init; }", "public string? Remark { get; init; }", "breaking: 'note' is gone", "compatible: 'remark' is new")]
    [DataRow("public int Weight { get; init; }", "public int Mass { get; init; }", "breaking: 'parts/*/weight' is gone", "compatible: 'parts/*/mass' is new")]
    [DataRow("public int Weight { get; init; }", "public int Weight { get; init; } /** <summary>N.</summary> */ public required int New { get; init; }", "breaking: 'parts/*/new' is new and required")]
    [DataRow("public int Weight", "public required int Weight", "breaking: 'parts/*/weight' is required and was optional")]
    [DataRow("public required string Id { get; init; }", "public string Id { get; init; } = \"\";", "compatible: 'parts/*/id' is optional and was required")]
    [DataRow("One,", "Zero = 0, /** <summary>1.</summary> */ One = 1,", "compatible: the value 'Zero' of 'kind' is new", "compatible: 'kind' has the default value \"Zero\" and had \"One\"")]
    [DataRow(", /** <summary>2.</summary> */ Two", "", "breaking: the value 'Two' of 'kind' is gone")]
    // Types
    [DataRow("public int Size", "public short Size", "breaking: 'size' has the type 'integer, format int16' and had 'integer, format int32'")]
    [DataRow("public int Weight", "public uint Weight", "breaking: 'parts/*/weight' has the type 'integer, format uint32' and had 'integer, format int32'")]
    [DataRow("public long Count", "public int Count", "breaking: 'count' has the type 'integer, format int32' and had 'integer, format int64'")]
    [DataRow("public long Count", "public string? Count", "breaking: 'count' has the type 'string' and had 'integer, format int64'")]
    [DataRow("public Kind Kind { get; init; }", "public string Kind { get; init; } = \"\";", "breaking: 'kind' has the type 'string' and had 'enum'")]
    [DataRow("public string? Note { get; init; }", "public string Note { get; init; } = \"\";", "breaking: 'note' cannot be null and could", "compatible: 'note' has the default value \"\" and had null")]
    [DataRow("public Kind Kind { get; init; }", "public Kind? Kind { get; init; } = global::Kind.One;", "compatible: 'kind' can be null and could not")]
    // Limits
    [DataRow("Range(1, 9)", "Range(2, 9)", "breaking: 'size' has the minimum 2 and had 1")]
    [DataRow("Range(1, 9)", "Range(0, 9)", "compatible: 'size' has the minimum 0 and had 1")]
    [DataRow("Range(1, 9)", "Range(1, 8)", "breaking: 'size' has the maximum 8 and had 9")]
    [DataRow("Range(1, 9)", "Range(1, 10)", "compatible: 'size' has the maximum 10 and had 9")]
    [DataRow("[Range(1, 9)] ", "", "compatible: 'size' has the minimum -2147483648 and had 1", "compatible: 'size' has the maximum 2147483647 and had 9")]
    [DataRow("[Range(0, 1e30)] ", "", "compatible: 'factor' has no minimum and had 0", "compatible: 'factor' has no maximum and had 1E+30")]
    [DataRow("Range(0, 1e30)", "Range(0, 1e29)", "breaking: 'factor' has the maximum 1E+29 and had 1E+30")]
    [DataRow("public long Count", "[Range(0, 5)] public long Count", "breaking: 'count' has the minimum 0 and had none", "breaking: 'count' has the maximum 5 and had none")]
    [DataRow("MinimumLength = 1", "MinimumLength = 2", "breaking: 'name' has the minimum length 2 and had 1")]
    [DataRow("StringLength(8", "StringLength(9", "compatible: 'name' has the maximum length 9 and had 8")]
    [DataRow("StringLength(5)", "StringLength(4)", "breaking: 'texts/*' has the maximum length 4 and had 5")]
    [DataRow("MaxCount(4)", "MaxCount(3)", "breaking: 'texts' has the maximum number of values 3 and had 4")]
    [DataRow("MaxCount(3), ", "", "compatible: 'parts' has no maximum number of values and had 3")]
    // Default values
    [DataRow("= 5;", "= 6;", "compatible: 'size' has the default value 6 and had 5")]
    // Keywords
    [DataRow("Risk.None", "Risk.Reboots", "compatible: the record has 'x-risk' \"Reboots\" and had 'x-risk' \"None\"")]
    [DataRow("Risk.None", "Risk.None, IsLive = true", "compatible: the record has 'x-live' true and had no 'x-live'")]
    [DataRow(", TextFormat(TextFormat.Address)", ", TextFormat(TextFormat.HardwareAddress)", "breaking: 'name' has 'x-format' \"HardwareAddress\" and had 'x-format' \"Address\"")]
    [DataRow(", TextFormat(TextFormat.Address)", "", "breaking: 'name' has no 'x-format' and had 'x-format' \"Address\"")]
    [DataRow("TextFormat(TextFormat.Address)", "ReplacedBy(nameof(Note))", "compatible: 'name' is now replaced by 'note'", "breaking: 'name' has no 'x-format' and had 'x-format' \"Address\"")]
    [DataRow("MaxCount(4)", "MaxCount(4), TextFormat(TextFormat.Address)", "breaking: 'texts/*' has 'x-format' \"Address\" and had no 'x-format'")]
    [DataRow(", KeyFormat(TextFormat.Address)", "", "breaking: 'parts' has no 'x-key-format' and had 'x-key-format' \"Address\"")]
    // No change
    [DataRow("The size.", "The size of it.")]
    [DataRow("A part.", "One part.")]
    [DataRow("1.</summary>", "The first.</summary>")]
    [DataRow("public string[] Texts { get; init; }", "public IReadOnlyList<string> Texts { get; init; }")]
    public void EachChange(string text, string replacement, params string[] expected)
    {
        CollectionAssert.AreEqual(expected, Compare(s_published.Value, Change(text, replacement)));
    }

    /// <summary>Adding or removing the writeOnly annotation changes the type.</summary>
    [TestMethod]
    public void WriteOnly()
    {
        var source = Source.Replace("string? Note", "Color? Note") + SchemaTests.Secrets;
        var first = Describe(source);
        var second = Describe(source.Replace("[JsonRpcSchemaString,", "[JsonRpcSchemaString(IsWriteOnly = true),"));
        Assert.IsEmpty(Compare(s_published.Value, first));
        CollectionAssert.AreEqual(new[] { "breaking: 'note' has the type 'write-only string' and had 'string'" }, Compare(first, second));
        CollectionAssert.AreEqual(new[] { "breaking: 'note' has the type 'string' and had 'write-only string'" }, Compare(second, first));
        Assert.IsEmpty(Compare(second, second));
        Assert.AreEqual("JRPC103", PublishedSchema.Check(second.Replace("\"writeOnly\": true", "\"writeOnly\": 1"), second).Single().Code);
    }

    [TestMethod]
    [DataRow("Secret? Note { get; init; }", "null", "\"hunter2\"")]
    [DataRow("Secret[] Note { get; init; } = [];", "[]", "[\"hunter2\"]")]
    [DataRow("Dictionary<string, Entry> Note { get; init; } = [];", "{}", "{\"entry\":{\"password\":\"hunter2\"}}")]
    public void ComparisonDoesNotPrintWriteOnlyDefaults(string declaration, string initial, string changed)
    {
        var current = Describe($$"""
            /// <summary>The settings.</summary>
            [JsonRpcSchema("test", Json = typeof(SettingsJson))]
            public sealed record Settings
            {
                /// <summary>The note.</summary>
                public {{declaration}}
            }
            /// <summary>An entry.</summary>
            public sealed record Entry { /** <summary>The password.</summary> */ public Secret? Password { get; init; } }
            """ + SchemaTests.Secrets);
        var published = current.Replace($"\"default\": {initial}", $"\"default\": {changed}");
        var error = PublishedSchema.Check(published, current).Single();
        Assert.AreEqual("JRPC102", error.Code);
        Assert.DoesNotContain("hunter2", error.Message);
    }

    /// <summary>Only a published mark allows removal. It does not allow changes that would otherwise break existing files.</summary>
    [TestMethod]
    [DataRow("", "[ReplacedBy(nameof(Size))]", "compatible: 'count' is now replaced by 'size'")]
    [DataRow("[ReplacedBy(nameof(Size))]", "[ReplacedBy(nameof(Factor))]", "compatible: 'count' is now replaced by 'factor' instead of 'size'")]
    [DataRow("[ReplacedBy(nameof(Size))]", "", "compatible: 'count' is no longer marked as replaced by 'size'")]
    [DataRow("[ReplacedBy(nameof(Size))]", "[ReplacedBy(nameof(Size))]")]
    [DataRow("[ReplacedBy(nameof(Size))]", "[JsonIgnore]", "compatible: 'count' is gone and was replaced by 'size'")]
    [DataRow("", "[JsonIgnore]", "breaking: 'count' is gone")]
    [DataRow("", "[ReplacedBy(nameof(Size)), JsonIgnore]", "breaking: 'count' is gone")]
    [DataRow("[ReplacedBy(nameof(Size))]", "[ReplacedBy(nameof(Size)), Range(0, 5)]", "breaking: 'count' has the minimum 0 and had none", "breaking: 'count' has the maximum 5 and had none")]
    public void ReplacedMember(string before, string after, params string[] expected)
    {
        const string count = "public long Count";
        CollectionAssert.AreEqual(expected, Compare(Change(count, $"{before} {count}"), Change(count, $"{after} {count}")));
    }

    [TestMethod]
    public void ReplacedMemberKeepsItsTypeAndItsReplacement()
    {
        const string count = "public long Count";
        var published = Change(count, $"[ReplacedBy(nameof(Size))] {count}");
        CollectionAssert.AreEqual(new[] { "compatible: 'count' is no longer marked as replaced by 'size'", "breaking: 'count' has the type 'string' and had 'integer, format int64'" }, Compare(published, Change(count, "public string? Count")));

        var withoutBoth = Describe(Source.Replace(count, $"[JsonIgnore] {count}").Replace("[Range(1, 9)] public int Size", "[JsonIgnore] public int Size"));
        CollectionAssert.AreEqual(new[] { "breaking: 'size' is gone", "compatible: 'count' is gone and was replaced by 'size'" }, Compare(published, withoutBoth));
        var errors = PublishedSchema.Check(published, withoutBoth);
        Assert.AreEqual("JRPC101", errors.Single().Code);
    }

    /// <summary>The generator marks no member of a record in a dictionary, so its removal always breaks.</summary>
    [TestMethod]
    public void MarkOfANestedMemberDoesNotAllowItsRemoval()
    {
        const string weight = "\"description\": \"The weight.\",";
        Assert.Contains(weight, s_published.Value);
        var published = s_published.Value.Replace(weight, weight + " \"deprecated\": true, \"x-replaced-by\": \"id\",");
        CollectionAssert.AreEqual(new[] { "breaking: 'parts/*/weight' is gone" }, Compare(published, Change("public int Weight", "[JsonIgnore] public int Weight")));
    }

    [TestMethod]
    [DataRow("null")]
    [DataRow("5")]
    [DataRow("\"missing\"")]
    [DataRow("\"count\"")]
    public void DamagedMarkDoesNotAllowARemoval(string name)
    {
        const string count = "public long Count";
        var published = Change(count, $"[ReplacedBy(nameof(Size))] {count}");
        Assert.Contains("\"x-replaced-by\": \"size\"", published);
        Assert.AreEqual("JRPC103", PublishedSchema.Check(published.Replace("\"x-replaced-by\": \"size\"", $"\"x-replaced-by\": {name}"), Change(count, $"[JsonIgnore] {count}")).Single().Code);
    }

    [TestMethod]
    public void ChainOfReplacementsDoesNotAllowARemoval()
    {
        const string count = "public long Count";
        var published = Change(count, $"[ReplacedBy(nameof(Size))] {count}");
        const string size = "\"description\": \"The size.\",";
        Assert.Contains(size, published);
        var chain = published.Replace(size, size + " \"deprecated\": true, \"x-replaced-by\": \"factor\",");
        var current = Describe(Source.Replace(count, $"[JsonIgnore] {count}").Replace("public int Size", "[ReplacedBy(nameof(Factor))] public int Size"));

        // The target may be replaced when the old member goes away, but not in the same schema as the old mark.
        Assert.AreEqual("JRPC102", PublishedSchema.Check(published, current).Single().Code);
        Assert.AreEqual("JRPC103", PublishedSchema.Check(chain, current).Single().Code);
    }

    [TestMethod]
    public void DeprecatedAloneDoesNotAllowARemoval()
    {
        const string count = "\"description\": \"The count.\",";
        Assert.Contains(count, s_published.Value);
        var published = s_published.Value.Replace(count, count + " \"deprecated\": true,");
        Assert.IsEmpty(Compare(published, s_published.Value));
        CollectionAssert.AreEqual(new[] { "breaking: 'count' is gone" }, Compare(published, Change("public long Count", "[JsonIgnore] public long Count")));
    }

    [TestMethod]
    [DataRow("1e-40", "1e-41")]
    [DataRow("1e-20", "9.999999999999998e-21")]
    public void TighteningASmallLimitBreaks(string before, string after)
    {
        var oldSchema = Change("1e30", before);
        var newSchema = Change("1e30", after);
        Assert.AreEqual("JRPC101", PublishedSchema.Check(oldSchema, newSchema).Single().Code);
        Assert.AreEqual("JRPC102", PublishedSchema.Check(newSchema, oldSchema).Single().Code);
    }

    [TestMethod]
    public void RecordKeywordsAlsoDescribeRecordsInDictionaries()
    {
        const string attribute = "public sealed class GroupAttribute([JsonRpcSchemaKeyword(\"x-group\")] string group) : Attribute { public string Group => group; }";
        var current = Describe(Source.Replace("public sealed record Part", "[Group(\"display\")] public sealed record Part") + attribute);
        Assert.AreEqual("JRPC102", PublishedSchema.Check(s_published.Value, current).Single().Code);
    }

    [TestMethod]
    public void ErrorLineUsesThePropertyPathAndJsonEscapes()
    {
        foreach (var name in new[] { "é\\\"&", "properties", "weight" })
        {
            var source = Source.Replace("public Kind Kind", $"[JsonPropertyName(\"{name}\")] public Kind Kind");
            var published = Describe(source);
            var current = Describe(source.Replace("public Kind Kind { get; init; }", "public bool Kind { get; init; }"));
            var error = PublishedSchema.Check(published, current).Single();
            Assert.AreEqual("JRPC101", error.Code);
            Assert.AreEqual($"    \"{name}\": {{", published.Split('\n')[error.Line - 1]);
        }
    }

    [TestMethod]
    public void OrderIsNoChange()
    {
        const string size = "/// <summary>The size.</summary>\n    [Range(1, 9)] public int Size { get; init; } = 5;\n";
        var source = Source.ReplaceLineEndings("\n");
        Assert.Contains(size, source);
        Assert.IsEmpty(Compare(s_published.Value, Describe(source.Replace(size, "").Replace("= [];\n}", "= [];\n" + size + "}"))));
        Assert.IsEmpty(Compare(s_published.Value, s_published.Value));
    }

    [TestMethod]
    public void KeywordsOfALaterVersionAreNoChange()
    {
        Assert.IsEmpty(Compare(s_published.Value, s_published.Value.Replace("\"maximum\": 9,", "\"maximum\": 9, \"multipleOf\": 1,")));
    }

    [TestMethod]
    public void ErrorsSayWhatToDo()
    {
        var error = PublishedSchema.Check(s_published.Value, Change("public int Weight", "public string? Weight")).Single();
        Assert.AreEqual("JRPC101", error.Code);
        Assert.AreEqual("In the schema 'test', 'parts/*/weight' has the type 'string' and had 'integer, format int32'. Existing files may become invalid or change meaning. Undo the change or use a new name. If nobody uses this schema yet, delete this file and build with -p:UpdateContracts=true.", error.Message);
        Assert.Contains("\"weight\": {", s_published.Value.Split('\n')[error.Line - 1]);

        // Only the breaking ones, one by one
        Assert.HasCount(2, PublishedSchema.Check(s_published.Value, Change("Range(1, 9)", "Range(2, 8)").Replace("\"default\": 5", "\"default\": 6")));

        error = PublishedSchema.Check(s_published.Value, Change("Range(1, 9)", "Range(0, 10)")).Single();
        Assert.AreEqual("JRPC102", error.Code);
        Assert.AreEqual("The schema 'test' has changed since it was published: 'size' has the minimum 0 and had 1, 'size' has the maximum 10 and had 9. Review this, then build with -p:UpdateContracts=true to publish it again.", error.Message);
        Assert.Contains("\"size\": {", s_published.Value.Split('\n')[error.Line - 1]);

        Assert.IsEmpty(PublishedSchema.Check(s_published.Value, Change("The size.", "Another text.")));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("{")]
    [DataRow("[]")]
    [DataRow("{}")]
    public void FileThatIsNotTheSchema(string published)
    {
        Assert.AreEqual("JRPC103", PublishedSchema.Check(published, s_published.Value).Single().Code);
    }

    [TestMethod]
    [DataRow("\"size\": {", "\"size\": 5, \"other\": {")]
    [DataRow("\"type\": \"integer\"", "\"type\": []")]
    [DataRow("\"title\": \"test\"", "\"title\": null")]
    [DataRow("http://json-schema.org/draft-07/schema#", "https://json-schema.org/draft/2020-12/schema")]
    [DataRow("\"items\":", "\"missing\":")]
    [DataRow("\"additionalProperties\": {", "\"missing\": {")]
    [DataRow("\"additionalProperties\": false", "\"additionalProperties\": true")]
    [DataRow("[\"string\", \"null\"]", "[\"string\", \"boolean\"]")]
    [DataRow("\"title\": \"test\"", "\"title\": \"other\"")]
    public void DamagedPublishedSchemaCannotBeUpdated(string text, string replacement)
    {
        Assert.Contains(text, s_published.Value);
        var published = s_published.Value.Replace(text, replacement);
        Assert.AreEqual("JRPC103", PublishedSchema.Check(published, s_published.Value).Single().Code);
    }

    [TestMethod]
    public void ForeignDraftSevenSchemaIsNotOurs()
    {
        const string other = """{"$schema":"http://json-schema.org/draft-07/schema#","title":"test","type":"object","properties":{},"additionalProperties":false}""";
        Assert.IsNull(PublishedSchema.CheckRemoved("test.schema.json", other));
        Assert.AreEqual("JRPC103", PublishedSchema.Check(other, s_published.Value).Single().Code);
    }

    [TestMethod]
    public void RemovedSchema()
    {
        var error = PublishedSchema.CheckRemoved("test.schema.json", s_published.Value)!;
        Assert.AreEqual("JRPC101", error.Code);
        Assert.AreEqual(3, error.Line);
        Assert.Contains("no schema 'test' any more", error.Message);

        // Of somebody else, or damaged
        Assert.IsNull(PublishedSchema.CheckRemoved("other.schema.json", s_published.Value));
        Assert.IsNull(PublishedSchema.CheckRemoved("test.openrpc.json", s_published.Value));
        Assert.IsNull(PublishedSchema.CheckRemoved("test.schema.json", "{"));
        Assert.IsNull(PublishedSchema.CheckRemoved("test.schema.json", "{}"));
        Assert.IsNull(PublishedContract.CheckRemoved("test.schema.json", s_published.Value));
    }
}
