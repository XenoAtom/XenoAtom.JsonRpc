// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;
using XenoAtom.JsonRpc.Generated;

namespace XenoAtom.JsonRpc.Generators.Tests;

/// <summary>
/// The description of a contract.
/// </summary>
[TestClass]
public sealed partial class OpenRpcTests
{
    private const string Token = "CancellationToken cancellationToken";

    /// <summary>Types with everything that JSON can look like. Their names end with where they are used.</summary>
    private const string Types = """
        [assembly: JsonRpcAttachment(typeof(Fd), typeof(FdConverter))]

        /// <summary>A
        /// request, "quoted".</summary>
        public sealed class InRequest
        {
            /// <summary>The name.</summary>
            public required string Name { get; init; }
            /// <summary>The access.</summary>
            public Access Access { get; set; }
            public Kind? Kind { get; set; }
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Note { get; set; }
        }

        public sealed class InAnswer
        {
            public required string Name { get; init; }
            public int Size { get; set; }
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Note { get; set; }
            /// <summary>A file.</summary>
            public Fd? File { get; set; }
        }

        public sealed class InBoth
        {
            public required string Name { get; init; }
            public int Size { get; set; }
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Note { get; set; }
        }

        public sealed record Defaults(int Number = 5, Kind Kind = Kind.Two, Access Access = Access.Read | Access.Write, string Text = "a\"\\\n\u2028b", string? None = null, double Infinite = double.PositiveInfinity);

        /// <summary>The kind.</summary>
        public enum Kind { One, /** <summary>The second.</summary> */ [JsonStringEnumMemberName("2nd")] Two }

        [Flags] public enum Access { None, Read, Write, ReadWrite, Execute }

        [Flags] public enum NoZero { [JsonStringEnumMemberName("a.b")] A = 1, B = 2 }

        [JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
        [JsonDerivedType(typeof(Circle), "circle"), JsonDerivedType(typeof(Square), 2)]
        public abstract record Shape(string Name);
        /// <summary>A circle.</summary>
        public sealed record Circle(string Name, double Radius) : Shape(Name);
        public sealed record Square(string Name, SquareSize Size) : Shape(Name);
        public sealed record SquareSize(int Value);

        /// <summary>A file descriptor.</summary>
        public sealed class Fd : IDisposable { public void Dispose() { } }
        public sealed class FdConverter : JsonConverter<Fd>
        {
            public override Fd? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => null;
            public override void Write(Utf8JsonWriter writer, Fd value, JsonSerializerOptions options) { }
        }
        """;

    private const string Contract = $$"""
        /// <summary>Everything.</summary>
        [JsonRpcContract("test.everything", 2, Minor = 7, MaxAttachments = 3, Json = typeof(Json))]
        public interface IEverything
        {
            /// <summary>Sends.</summary>
            /// <param name="request">What.</param>
            [Idempotent, Deadline(0.5), FullPermission("Sends things", "send", Level = 2, Text = "Replaced")]
            Task SendAsync(InRequest request, InBoth both, Defaults defaults, Shape shape, {{Token}});
            /// <summary>Gets.</summary>
            /// <returns>The answer.</returns>
            Task<InAnswer?> GetAsync(Kind kind = Kind.Two, Access access = Access.Read | Access.Execute, Access all = (Access)7, NoZero none = 0, double limit = double.NaN, InBoth? both = null, Fd? file = null, CancellationToken cancellationToken = default);
            [OneWay] Task NotifyAsync(NoZero flags, {{Token}});
            IAsyncEnumerable<InBoth> WatchAsync(List<Dictionary<string, Kind?>?> list, {{Token}});
        }

        public sealed class FullPermissionAttribute(string text, string name) : JsonRpcPermissionAttribute(name) { public string Text { get; set; } = text; public int Level { get; set; } }

        {{GeneratorHost.ContextOptions}}
        [JsonSerializable(typeof(InRequest)), JsonSerializable(typeof(InBoth)), JsonSerializable(typeof(InAnswer)), JsonSerializable(typeof(Defaults)), JsonSerializable(typeof(Shape))]
        [JsonSerializable(typeof(Kind)), JsonSerializable(typeof(Access)), JsonSerializable(typeof(NoZero)), JsonSerializable(typeof(List<Dictionary<string, Kind?>>))]
        public sealed partial class Json : JsonSerializerContext;
        """;

    private static readonly Lazy<JsonElement> s_everything = new(static () => Parse(Describe(Types, Contract).Json));

    /// <summary>The types, without the generated code, which registers the contract with the library.</summary>
    private static readonly Lazy<Assembly> s_types = new(static () =>
    {
        using var stream = new MemoryStream();
        var result = GeneratorHost.Compile(Types).Emit(stream);
        Assert.IsTrue(result.Success, string.Join("\n", result.Diagnostics));
        return Assembly.Load(stream.ToArray());
    });

    /// <summary>Gets the description of the only contract of a project that compiles.</summary>
    internal static ContractDescription Describe(params string[] sources) => Describe(GeneratorHost.Compile(sources));

    internal static ContractDescription Describe(CSharpCompilation compilation, params DocumentationFile[] files)
    {
        GeneratorHost.GenerateValid(compilation, files);
        var result = GeneratorHost.CreateDriver(files).RunGenerators(compilation).GetRunResult().Results[0];
        return OpenRpcWriter.Write((ContractModel)result.TrackedSteps[JsonRpcGenerator.ContractStep].Single().Outputs.Single().Value);
    }

    /// <summary>A contract can change from arrays to <c>ReadOnlyMemory</c> and back without a new version, and the two sides can use different ones.</summary>
    [TestMethod]
    public void ReadOnlyMemoryIsDescribedAsAnArray()
    {
        const string source = $$"""
            [JsonRpcContract("test", 1, Json = typeof(Json))]
            public interface ITest
            {
                Task<byte[]> CopyAsync(byte[] bytes, byte[]? optional, int[] numbers, string?[]? texts = null, {{Token}} = default);
                IAsyncEnumerable<byte[]?> ReadAsync(byte[][] parts, {{Token}});
                Task<int[]?> GetAsync(Box box, {{Token}});
                IAsyncEnumerable<Kind[]> WatchAsync({{Token}});
            }
            /// <summary>A box.</summary>
            public sealed record Box(byte[] Bytes, byte[]? Optional, int[] Numbers)
            {
                /// <summary>The names.</summary>
                public required string[] Names { get; set; }
                [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Item?[]? Items { get; set; }
                public Dictionary<string, List<byte[]>> Values { get; set; } = [];
            }
            public sealed record Item(int?[] Gaps);
            public enum Kind { One, Two }
            {{GeneratorHost.ContextOptions}}
            [JsonSerializable(typeof(Box)), JsonSerializable(typeof(int[])), JsonSerializable(typeof(string[])), JsonSerializable(typeof(byte[][])), JsonSerializable(typeof(Kind[]))]
            public sealed partial class Json : JsonSerializerContext;
            """;
        var memory = ArrayType.Replace(source.Replace("byte[][]", "ReadOnlyMemory<ReadOnlyMemory<byte>>"), "ReadOnlyMemory<$1>");
        Assert.DoesNotContain("[]>", memory);
        Assert.DoesNotContain("[] ", memory);
        var (expected, actual) = (Describe(source), Describe(memory));
        Assert.AreEqual(expected.Json, actual.Json);
        Assert.AreEqual(expected.Hash, actual.Hash);
    }

    [GeneratedRegex(@"(\w+\??)\[\](?= |>|\?|\))")]
    private static partial Regex ArrayType { get; }

    [TestMethod]
    public void DefaultValuesOfReadOnlyMemory()
    {
        var description = Parse(Describe($$"""
            [JsonRpcContract("test", 1, Json = typeof(Json))]
            public interface ITest { Task SendAsync(Box box, ReadOnlyMemory<byte> bytes = default, ReadOnlyMemory<int> numbers = default, ReadOnlyMemory<int>? optional = null, {{Token}} = default); }
            public sealed record Box(ReadOnlyMemory<byte> Bytes = default, ReadOnlyMemory<int> Numbers = default, ReadOnlyMemory<byte>? Optional = null);
            {{GeneratorHost.ContextOptions}}
            [JsonSerializable(typeof(Box)), JsonSerializable(typeof(ReadOnlyMemory<int>))]
            public sealed partial class Json : JsonSerializerContext;
            """).Json);
        CollectionAssert.AreEqual(new[] { "\"\"", "[]", "null" }, description.GetProperty("methods")[0].GetProperty("params").EnumerateArray().Skip(1).Select(static parameter => parameter.GetProperty("schema").GetProperty("default").GetRawText()).ToArray());
        CollectionAssert.AreEqual(new[] { "\"\"", "[]", "null" }, description.GetProperty("components").GetProperty("schemas").GetProperty("Box").GetProperty("properties").EnumerateObject().Select(static property => property.Value.GetProperty("default").GetRawText()).ToArray());
    }

    internal static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
        return document.RootElement.Clone();
    }

    private static JsonElement Get(JsonElement value, params string[] path) =>
        path.Aggregate(value, static (current, name) => current.ValueKind == JsonValueKind.Array ? current.EnumerateArray().Single(item => item.GetProperty("name").GetString()!.EndsWith(name, StringComparison.Ordinal)) : current.GetProperty(name));

    private static JsonElement Schema(string name) => Get(s_everything.Value, "components", "schemas", name);

    private static JsonElement Method(string name) => Get(s_everything.Value, "methods", "/" + name);

    private static JsonElement Parameter(string method, string name) => Get(Method(method), "params", name, "schema");

    internal static void AssertJson(string expected, JsonElement actual) => AssertSame(Parse(expected), actual);

    internal static void AssertSame(JsonElement expected, JsonElement actual) =>
        Assert.IsTrue(JsonElement.DeepEquals(expected, actual), $"Expected: {expected.GetRawText()}\nActual: {actual.GetRawText()}");

    internal static JsonElement ReadResource(string name)
    {
        using var stream = typeof(OpenRpcTests).Assembly.GetManifestResourceStream(name)!;
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.Clone();
    }

    /// <summary>The schema of OpenRPC 1.4 (https://github.com/open-rpc/spec, spec/1.4/schema.json) and the one of JSON Schema that it uses (https://meta.json-schema.tools).</summary>
    internal static SchemaValidator CreateOpenRpcValidator() =>
        new(ReadResource("openrpc-1.4.json"), new Dictionary<string, JsonElement> { ["https://meta.json-schema.tools"] = ReadResource("json-schema-draft-07.json") });

    [TestMethod]
    public void DocumentIsValidForTheOfficialSchema()
    {
        var validator = CreateOpenRpcValidator();

        CollectionAssert.AreEqual(Array.Empty<string>(), validator.Validate(s_everything.Value));
        CollectionAssert.AreEqual(Array.Empty<string>(), validator.Validate(Parse(Describe($$"""[JsonRpcContract("test.empty", 1)] public interface IEmpty { }""").Json)));
    }

    [TestMethod]
    [DataRow("\"openrpc\": \"1.4.0\"", "\"openrpc\": \"2.0.0\"")]
    [DataRow("\"title\": \"test.everything\"", "\"title\": 1")]
    [DataRow("\"paramStructure\": \"either\"", "\"paramStructure\": \"any\"")]
    [DataRow("\"x-stream\"", "\"stream\"")]
    [DataRow("\"required\": true", "\"required\": 1")]
    [DataRow("\"type\": \"object\"", "\"type\": \"thing\"")]
    [DataRow("\"minimum\": 0", "\"minimum\": \"0\"")]
    public void OfficialSchemaFindsMistakes(string text, string replacement)
    {
        var json = Describe(Types, Contract.Replace("NoZero flags", "NoZero flags, byte number")).Json;
        Assert.Contains(text, json);

        Assert.IsNotEmpty(CreateOpenRpcValidator().Validate(Parse(json.Replace(text, replacement))));
    }

    [TestMethod]
    public void Header()
    {
        AssertJson("\"1.4.0\"", Get(s_everything.Value, "openrpc"));
        AssertJson("""{"title":"test.everything","version":"2.7","description":"Everything.","x-max-attachments":3}""", Get(s_everything.Value, "info"));
        CollectionAssert.AreEqual(new[] { "send", "get", "notify", "watch" }.Select(static name => "test.everything.v2/" + name).ToArray(), Get(s_everything.Value, "methods").EnumerateArray().Select(static method => method.GetProperty("name").GetString()).ToArray());
        var schemas = Get(s_everything.Value, "components", "schemas").EnumerateObject().Select(static schema => schema.Name).ToArray();
        CollectionAssert.AreEqual(new[] { "Access", "Defaults", "Fd", "InAnswer", "InBoth", "InRequest", "Kind", "NoZero", "Shape", "SquareSize" }, schemas);
    }

    [TestMethod]
    public void Methods()
    {
        AssertJson("""{"name":"test.everything/send","arguments":{"text":"Replaced","level":2}}""", Get(Method("send"), "x-permission"));
        AssertJson("true", Get(Method("send"), "x-idempotent"));
        AssertJson("0.5", Get(Method("send"), "x-deadline-seconds"));
        AssertJson("""{"name":"result","schema":{"type":"null"}}""", Get(Method("send"), "result"));
        AssertJson("""{"name":"request","description":"What.","required":true,"schema":{"$ref":"#/components/schemas/InRequest"}}""", Get(Method("send"), "params", "request"));
        AssertJson("\"Gets.\"", Get(Method("get"), "description"));
        AssertJson("""{"name":"result","description":"The answer.","schema":{"anyOf":[{"$ref":"#/components/schemas/InAnswer"},{"type":"null"}]}}""", Get(Method("get"), "result"));
        AssertJson("true", Get(Method("notify"), "x-one-way"));
        Assert.IsFalse(Method("notify").TryGetProperty("result", out _));
        AssertJson("true", Get(Method("watch"), "x-stream"));
        AssertJson("""{"name":"result","schema":{"$ref":"#/components/schemas/InBoth"}}""", Get(Method("watch"), "result"));
        AssertJson("""{"type":"array","items":{"type":["object","null"],"additionalProperties":{"anyOf":[{"$ref":"#/components/schemas/Kind"},{"type":"null"}]}}}""", Parameter("watch", "list"));
    }

    [TestMethod]
    public void DefaultValues()
    {
        AssertJson("""{"allOf":[{"$ref":"#/components/schemas/Kind"}],"default":"2nd"}""", Parameter("get", "kind"));
        AssertJson("\"Read, Execute\"", Get(Parameter("get", "access"), "default"));
        AssertJson("\"ReadWrite, Execute\"", Get(Parameter("get", "all"), "default"));
        AssertJson("0", Get(Parameter("get", "none"), "default"));
        AssertJson("""{"type":"number","format":"double","x-default":"NaN"}""", Parameter("get", "limit"));
        AssertJson("""{"anyOf":[{"$ref":"#/components/schemas/InBoth"},{"type":"null"}],"default":null}""", Parameter("get", "both"));
        Assert.IsTrue(Get(Method("get"), "params").EnumerateArray().All(static parameter => !parameter.GetProperty("required").GetBoolean()));

        var properties = Get(Schema("Defaults"), "properties");
        AssertJson("5", Get(properties, "number", "default"));
        AssertJson("\"2nd\"", Get(properties, "kind", "default"));
        AssertJson("\"ReadWrite\"", Get(properties, "access", "default"));
        AssertJson("\"a\\\"\\\\\\n\\u2028b\"", Get(properties, "text", "default"));
        AssertJson("null", Get(properties, "none", "default"));
        Assert.IsFalse(Get(properties, "infinite").TryGetProperty("default", out _));
        Assert.IsFalse(Schema("Defaults").TryGetProperty("required", out _));
    }

    /// <summary>An ignored override hides the base property of the same type. A further override does not inherit <c>[JsonIgnore]</c>.</summary>
    [TestMethod]
    public void IgnoredOverrides()
    {
        var description = Parse(Describe("""
            [JsonRpcContract("test", 1, Json = typeof(Json))] public interface ITest { Task SetAsync(Request request, Again again, CancellationToken cancellationToken); }
            public class First { public virtual int Ignored { get; set; } public virtual int Kept { get; set; } }
            public class Second : First { public override int Ignored { get; set; } [JsonIgnore] public override int Kept { get; set; } }
            public class Request : Second { [JsonIgnore] public override int Ignored { get; set; } public override int Kept { get; set; } }
            public sealed class Again : Request { public override int Ignored { get; set; } }
            [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
            [JsonSerializable(typeof(Request)), JsonSerializable(typeof(Again))] public sealed partial class Json : JsonSerializerContext;
            """).Json);
        CollectionAssert.AreEqual(new[] { "kept" }, GetMembers("Request"));
        CollectionAssert.AreEqual(new[] { "ignored", "kept" }, GetMembers("Again"));

        string[] GetMembers(string type) => [.. Get(description, "components", "schemas", type, "properties").EnumerateObject().Select(static member => member.Name)];
    }

    /// <summary>An ignored property declared with <c>new</c> hides a base property only when both are virtual and have the same type.</summary>
    [TestMethod]
    public void IgnoredHidingProperties()
    {
        var description = Parse(Describe("""
            [JsonRpcContract("test", 1, Json = typeof(Json))] public interface ITest { Task SetAsync(Request request, CancellationToken cancellationToken); }
            public class Base
            {
                public virtual int Hidden { get; set; }
                public virtual int OtherType { get; set; }
                public virtual int NotVirtual { get; set; }
                public int Plain { get; set; }
            }
            public class Request : Base
            {
                [JsonIgnore] public new virtual int Hidden { get; set; }
                [JsonIgnore] public new virtual string? OtherType { get; set; }
                [JsonIgnore] public new int NotVirtual { get; set; }
                [JsonIgnore] public new virtual int Plain { get; set; }
            }
            [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
            [JsonSerializable(typeof(Request))] public sealed partial class Json : JsonSerializerContext;
            """).Json);
        var properties = Get(description, "components", "schemas", "Request", "properties");
        CollectionAssert.AreEquivalent(new[] { "otherType", "notVirtual", "plain" }, properties.EnumerateObject().Select(static member => member.Name).ToArray());
    }

    /// <summary>What a schema says depends on where its type is used.</summary>
    [TestMethod]
    public void Objects()
    {
        AssertJson("""
            {
              "description": "A request, \"quoted\".",
              "type": "object",
              "properties": {
                "name": { "description": "The name.", "type": "string" },
                "access": { "description": "The access.", "allOf": [{ "$ref": "#/components/schemas/Access" }] },
                "kind": { "anyOf": [{ "$ref": "#/components/schemas/Kind" }, { "type": "null" }] },
                "note": { "type": ["string", "null"] }
              },
              "required": ["name"],
              "additionalProperties": false
            }
            """, Schema("InRequest"));
        AssertJson("""["name","size","file"]""", Get(Schema("InAnswer"), "required"));
        AssertJson("""["note"]""", Get(Schema("InAnswer"), "x-omitted"));
        Assert.IsFalse(Schema("InAnswer").TryGetProperty("additionalProperties", out _));
        AssertJson("""["name"]""", Get(Schema("InBoth"), "required"));
        AssertJson("""["note"]""", Get(Schema("InBoth"), "x-omitted"));
        Assert.IsFalse(Schema("InBoth").TryGetProperty("additionalProperties", out _));
    }

    [TestMethod]
    public void EnumsAndAttachments()
    {
        AssertJson("""{"description":"The kind.","type":"string","enum":["One","2nd"],"x-enum-descriptions":{"2nd":"The second."}}""", Schema("Kind"));
        AssertJson("""{"type":"string","pattern":"^(None|Read|Write|ReadWrite|Execute)(, (None|Read|Write|ReadWrite|Execute))*$","x-flags":["None","Read","Write","ReadWrite","Execute"]}""", Schema("Access"));
        AssertJson("""{"anyOf":[{"type":"string","pattern":"^(a\\.b|B)(, (a\\.b|B))*$"},{"const":0}],"x-flags":["a.b","B"]}""", Schema("NoZero"));
        AssertJson("""{"description":"A file descriptor.","x-attachment":true}""", Schema("Fd"));
    }

    [TestMethod]
    public void DerivedTypes()
    {
        AssertJson("""
            {
              "oneOf": [
                {
                  "title": "Circle",
                  "description": "A circle.",
                  "type": "object",
                  "properties": { "kind": { "const": "circle" }, "radius": { "type": "number", "format": "double" }, "name": { "type": "string" } },
                  "required": ["kind", "radius", "name"],
                  "additionalProperties": false
                },
                {
                  "title": "Square",
                  "type": "object",
                  "properties": { "kind": { "const": 2 }, "size": { "$ref": "#/components/schemas/SquareSize" }, "name": { "type": "string" } },
                  "required": ["kind", "size", "name"],
                  "additionalProperties": false
                }
              ]
            }
            """, Schema("Shape"));
    }

    [TestMethod]
    [DataRow("bool", """{"type":"boolean"}""")]
    [DataRow("byte", """{"type":"integer","minimum":0,"maximum":255}""")]
    [DataRow("sbyte", """{"type":"integer","minimum":-128,"maximum":127}""")]
    [DataRow("short", """{"type":"integer","minimum":-32768,"maximum":32767}""")]
    [DataRow("ushort", """{"type":"integer","minimum":0,"maximum":65535}""")]
    [DataRow("int", """{"type":"integer","minimum":-2147483648,"maximum":2147483647}""")]
    [DataRow("uint", """{"type":"integer","minimum":0,"maximum":4294967295}""")]
    [DataRow("long", """{"type":"integer","format":"int64"}""")]
    [DataRow("ulong", """{"type":"integer","format":"uint64","minimum":0}""")]
    [DataRow("float", """{"type":"number","format":"float"}""")]
    [DataRow("double", """{"type":"number","format":"double"}""")]
    [DataRow("decimal", """{"type":"number","format":"decimal"}""")]
    [DataRow("string", """{"type":"string"}""")]
    [DataRow("Guid", """{"type":"string","format":"uuid"}""")]
    [DataRow("DateTimeOffset", """{"type":"string","format":"date-time"}""")]
    [DataRow("DateTime", """{"type":"string","pattern":"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\\.[0-9]{1,7})?(Z|[+-][0-9]{2}:[0-9]{2})?$"}""")]
    [DataRow("TimeSpan", """{"type":"string","pattern":"^-?([0-9]{1,8}\\.)?([01][0-9]|2[0-3]):[0-5][0-9]:[0-5][0-9](\\.[0-9]{1,7})?$"}""")]
    [DataRow("byte[]", """{"type":"string","contentEncoding":"base64"}""")]
    public void SimpleTypes(string type, string expected)
    {
        // Compared with published files: a change here is a change of each contract
        var document = Parse(Describe($$"""[JsonRpcContract("test.simple", 1)] public interface ISimple { Task<{{type}}?> GetAsync({{type}} value, {{Token}}); }""").Json);

        AssertJson(expected, Get(document, "methods", "get", "params", "value", "schema"));
        AssertJson(Regex.Replace(expected, "\"type\":(\"\\w+\")", "\"type\":[$1,\"null\"]"), Get(document, "methods", "get", "result", "schema"));
    }

    /// <summary>The schemas accept exactly what <c>System.Text.Json</c> writes for the types of a contract.</summary>
    [TestMethod]
    [DataRow("InRequest", """{"name":"a"}""", """{"name":"a","access":"Read, Write","kind":"2nd","note":"b"}""")]
    [DataRow("InAnswer", """{"name":"a"}""", """{"name":"a","size":-5,"note":"b"}""")]
    [DataRow("InBoth", """{"name":"a"}""", """{"name":"a","size":-5,"note":"b"}""")]
    [DataRow("Defaults", """{"infinite":0}""", """{"number":1,"kind":"One","access":0,"text":"b","none":"c","infinite":1e300}""")]
    [DataRow("Shape", """{"kind":"circle","name":"a","radius":0.1}""", """{"kind":2,"name":"a","size":{"value":1}}""")]
    [DataRow("Kind", "0", "1")]
    [DataRow("Access", "0", "4", "5", "7")]
    [DataRow("NoZero", "0", "1", "3")]
    public void SchemasAcceptWhatIsWritten(string type, params string[] values)
    {
        var clrType = s_types.Value.GetType(type, throwOnError: true)!;
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Converters = { new JsonStringEnumConverter() } };
        var validator = new SchemaValidator(s_everything.Value);
        foreach (var value in values)
        {
            var json = JsonSerializer.SerializeToElement(JsonSerializer.Deserialize(value, clrType, options), clrType, options);
            CollectionAssert.AreEqual(Array.Empty<string>(), validator.Validate(Schema(type), json), json.GetRawText());
        }
    }

    /// <summary>The library reads exactly what the schemas accept, apart from the case of a name.</summary>
    [TestMethod]
    [DataRow("Kind")]
    [DataRow("Access")]
    [DataRow("NoZero")]
    public void EnumsAreReadAsTheirSchemaSays(string type)
    {
        var clrType = s_types.Value.GetType(type, throwOnError: true)!;
        var options = new JsonSerializerOptions { Converters = { (JsonConverter)typeof(JsonRpcTypes).GetMethod(nameof(JsonRpcTypes.Enum))!.MakeGenericMethod(clrType).Invoke(null, null)! } };
        var validator = new SchemaValidator(s_everything.Value);
        string[] names = [.. Schema(type).TryGetProperty("enum", out var values) ? values.EnumerateArray().Select(static name => name.GetString()!) : Schema(type).GetProperty("x-flags").EnumerateArray().Select(static name => name.GetString()!)];
        string[] texts = ["0", "1", "2", "7", "8", "-1", "", " ", ",", "One", "Two", "None", "A", "axb", .. names, .. names.Select(static name => name + " "), .. names.Select(static name => " " + name),
            .. from separator in new[] { ", ", ",", ",  ", " , ", ",\u00A0", " ", "|" } from one in names from two in names.Append("").Append("8") select one + separator + two, string.Join(", ", names)];
        var count = 0;
        foreach (var json in texts.Select(static text => JsonSerializer.Serialize(text)).Concat(["0", "1", "3", "8", "-1", "1.5", "true", "null", "{}", "[]"]))
        {
            var isValid = validator.Validate(Schema(type), Parse(json)).Count == 0;
            if (isValid) count++;
            string? error = null;
            try
            {
                var value = JsonSerializer.Deserialize(json, clrType, options);

                // What is read can be written, and is valid again
                Assert.IsEmpty(validator.Validate(Schema(type), JsonSerializer.SerializeToElement(value, clrType, options)));
            }
            catch (JsonException exception)
            {
                error = exception.Message;
            }
            Assert.AreEqual(isValid, error is null, $"{json}: {error}");
        }
        Assert.IsGreaterThanOrEqualTo(names.Length, count);
    }

    [TestMethod]
    [DataRow("InRequest", """{"name":"a","other":1}""")]
    [DataRow("InRequest", """{"access":"Read"}""")]
    [DataRow("InRequest", """{"name":null}""")]
    [DataRow("InAnswer", """{"name":"a","file":null}""")]
    [DataRow("InBoth", """{"size":1}""")]
    [DataRow("Shape", """{"name":"a","radius":1}""")]
    [DataRow("Shape", """{"kind":"circle","name":"a","size":{"value":1}}""")]
    [DataRow("Kind", "\"Two\"")]
    [DataRow("Access", "\"Read,Write\"")]
    [DataRow("Access", "0")]
    [DataRow("NoZero", "\"aXb\"")]
    public void SchemasRefuseOtherValues(string type, string json) => Assert.IsNotEmpty(new SchemaValidator(s_everything.Value).Validate(Schema(type), Parse(json)));

    [TestMethod]
    [DataRow("byte", "0", "255")]
    [DataRow("long", "-9223372036854775808", "9223372036854775807")]
    [DataRow("ulong", "18446744073709551615")]
    [DataRow("decimal", "-79228162514264337593543950335", "1.10")]
    [DataRow("double", "5E-10", "1E+20")]
    [DataRow("DateTime", "\"0001-01-01T00:00:00\"", "\"9999-12-31T23:59:59.9999999\"", "\"2026-12-22T01:02:03.04Z\"", "\"2026-12-22T01:02:03-05:00\"")]
    [DataRow("DateTimeOffset", "\"0001-01-01T00:00:00+00:00\"", "\"2026-12-22T01:02:03.0000001-05:30\"")]
    [DataRow("TimeSpan", "\"00:00:00\"", "\"-10675199.02:48:05.4775808\"", "\"23:59:59.5000000\"")]
    [DataRow("Guid", "\"6f9619ff-8b86-d011-b42d-00cf4fc964ff\"")]
    [DataRow("byte[]", "\"AQID\"", "\"\"")]
    public void SchemasOfSimpleTypesAcceptWhatIsWritten(string type, params string[] values)
    {
        Type[] types = [typeof(byte), typeof(long), typeof(ulong), typeof(decimal), typeof(double), typeof(DateTime), typeof(DateTimeOffset), typeof(TimeSpan), typeof(Guid)];
        string[] names = ["byte", "long", "ulong", "decimal", "double", "DateTime", "DateTimeOffset", "TimeSpan", "Guid"];
        var clrType = type == "byte[]" ? typeof(byte[]) : types[Array.IndexOf(names, type)];
        var document = Parse(Describe($$"""[JsonRpcContract("test.simple", 1)] public interface ISimple { Task SetAsync({{type}} value, {{Token}}); }""").Json);
        foreach (var value in values)
        {
            var json = JsonSerializer.SerializeToElement(JsonSerializer.Deserialize(value, clrType), clrType);
            CollectionAssert.AreEqual(Array.Empty<string>(), new SchemaValidator(document).Validate(Get(document, "methods", "set", "params", "value", "schema"), json), json.GetRawText());
        }
    }

    [TestMethod]
    public void TypesWithTheSameNameHaveTheirFullNames()
    {
        const string first = "namespace A { public sealed record State(int A); public static class Outer { public sealed record State(int Outer); } }";
        const string second = "namespace B { public sealed record State(int B); public sealed record Other(int C); }";
        const string contract = $$"""
            [JsonRpcContract("test.names", 1, Json = typeof(Json))]
            public interface INames { Task SetAsync(A.State a, A.Outer.State outer, B.State b, B.Other other, {{Token}}); }
            {{GeneratorHost.ContextOptions}}
            [JsonSerializable(typeof(A.State), TypeInfoPropertyName = "S1"), JsonSerializable(typeof(A.Outer.State), TypeInfoPropertyName = "S2"), JsonSerializable(typeof(B.State), TypeInfoPropertyName = "S3"), JsonSerializable(typeof(B.Other))]
            public sealed partial class Json : JsonSerializerContext;
            """;
        var description = Describe(first, second, contract);

        var schemas = Get(Parse(description.Json), "components", "schemas").EnumerateObject().Select(static schema => schema.Name).ToArray();
        CollectionAssert.AreEqual(new[] { "A.Outer.State", "A.State", "B.State", "Other" }, schemas);
        Assert.Contains("\"$ref\": \"#/components/schemas/A.Outer.State\"", description.Json);
        CollectionAssert.AreEqual(Array.Empty<string>(), CreateOpenRpcValidator().Validate(Parse(description.Json)));
        Assert.AreEqual(description, Describe(contract, second, first));
    }

    [TestMethod]
    public void TextIsTheSameOnEachComputer()
    {
        var (json, hash) = Describe(Types, Contract);
        var windows = Describe(Types.ReplaceLineEndings("\r\n"), Contract.ReplaceLineEndings("\r\n"));

        Assert.AreEqual(json, Describe(Types.ReplaceLineEndings("\n"), Contract.ReplaceLineEndings("\n")).Json);
        Assert.AreEqual(json, windows.Json);
        Assert.AreEqual(hash, windows.Hash);
        Assert.DoesNotContain('\r', json);
        Assert.DoesNotContain('\t', json);
        Assert.IsTrue(json.EndsWith("\n}\n", StringComparison.Ordinal));
        foreach (var line in json.Split('\n'))
        {
            Assert.AreEqual(line.TrimEnd(), line);
            Assert.AreEqual(0, (line.Length - line.TrimStart().Length) % 2);
        }
    }

    [TestMethod]
    public void HashIgnoresOnlyTheDocumentation()
    {
        var (json, hash) = Describe(Types, Contract);
        string Remove(string source) => Documentation.Replace(source, "");
        var plain = Describe(Remove(Types), Remove(Contract));

        Assert.IsTrue(HashFormat.IsMatch(hash));
        Assert.AreNotEqual(json, plain.Json);
        Assert.DoesNotContain("description", plain.Json);
        Assert.AreEqual(hash, plain.Hash);
        // It is the one of the document without documentation, so others can compute it too
        Assert.AreEqual("sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(plain.Json))), hash);
        Assert.AreEqual(hash, Describe(Types.Replace("The second.", "Second."), Contract.Replace("Everything.", "All.").Replace("What.", "Which.").Replace("The answer.", "Answer.")).Hash);
    }

    [TestMethod]
    [DataRow("Minor = 7", "Minor = 8")]
    [DataRow("MaxAttachments = 3", "MaxAttachments = 4")]
    [DataRow("Deadline(0.5)", "Deadline(1)")]
    [DataRow("Level = 2", "Level = 3")]
    [DataRow("double.NaN", "double.NegativeInfinity")]
    [DataRow("Access.Read | Access.Execute", "Access.Write | Access.Execute")]
    [DataRow("[OneWay]", "")]
    [DataRow("[Idempotent, ", "[")]
    [DataRow("public int Size { get; set; }", "public int Size { get; set; } public int Description { get; set; }")]
    [DataRow("[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]", "")]
    [DataRow("SquareSize", "Extent")]
    public void HashSeesEachChange(string text, string replacement)
    {
        Assert.AreNotEqual(Describe(Types, Contract).Hash, Describe(Types.Replace(text, replacement), Contract.Replace(text, replacement)).Hash);
    }

    [TestMethod]
    public void AssemblyContainsTheFiles()
    {
        const string source = $$"""
            [JsonRpcContract("sample.clock", 1)] public interface IClock { Task SetAsync({{Token}}); }
            [JsonRpcContract("sample.clock", 2)] internal interface IClock2 { /** <summary>Text with "quotes", \ and 'é😀'.</summary> */ Task SetAsync({{Token}}); }
            """;
        GeneratorHost.GenerateValid(GeneratorHost.Compile(source), out var output);

        var files = output.Assembly.GetAttributes().Where(static attribute => attribute.AttributeClass!.Name == "JsonRpcGeneratedFileAttribute").ToDictionary(static attribute => (string)attribute.ConstructorArguments[0].Value!);
        CollectionAssert.AreEqual(new[] { "sample.clock.openrpc.json", "sample.clock.v2.openrpc.json" }, files.Keys.Order().ToArray());
        var content = (string)files["sample.clock.v2.openrpc.json"].ConstructorArguments[1].Value!;
        Assert.AreEqual("Text with \"quotes\", \\ and 'é😀'.", Get(Parse(content), "methods", "set", "description").GetString());
        Assert.IsTrue(content.EndsWith("\n}\n", StringComparison.Ordinal));
        Assert.IsTrue(HashFormat.IsMatch((string)files["sample.clock.openrpc.json"].NamedArguments.Single().Value.Value!));
    }

    [GeneratedRegex(@"\s*///.*|/\*\*.*?\*/")]
    private static partial Regex Documentation { get; }

    [GeneratedRegex("^sha256:[0-9a-f]{64}$")]
    private static partial Regex HashFormat { get; }
}
