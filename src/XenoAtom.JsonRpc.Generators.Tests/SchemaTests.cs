// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using XenoAtom.JsonRpc.Generated;

namespace XenoAtom.JsonRpc.Generators.Tests;

/// <summary>
/// The schema of a record.
/// </summary>
[TestClass]
public sealed class SchemaTests
{
    /// <summary>Attributes of a program: a schema with a risk, and formats of texts and keys. The name of the enum is also the one of its attribute.</summary>
    internal const string Attributes = """
        public enum Risk { None, Reboots }
        public enum TextFormat { Address, HardwareAddress }

        [AttributeUsage(AttributeTargets.Class)]
        public sealed class SettingsAttribute(string name, [JsonRpcSchemaKeyword("x-risk")] Risk risk) : JsonRpcSchemaAttribute(name)
        {
            public Risk Risk { get; } = risk;
            [JsonRpcSchemaKeyword("x-live")] public bool IsLive { get; set; }
        }

        [AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter)]
        public sealed class TextFormatAttribute([JsonRpcSchemaKeyword("x-format", Target = JsonRpcSchemaTarget.Text)] TextFormat format) : Attribute { public TextFormat Format { get; } = format; }

        [AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter)]
        public sealed class KeyFormatAttribute([JsonRpcSchemaKeyword("x-key-format", Target = JsonRpcSchemaTarget.Keys)] TextFormat format) : Attribute { public TextFormat Format { get; } = format; }
        """;

    internal const string Usings = "using System.ComponentModel.DataAnnotations;\n";

    internal static string Context(string type = "Settings") => $"{GeneratorHost.ContextOptions} [JsonSerializable(typeof({type}))] public sealed partial class SettingsJson : JsonSerializerContext;";

    /// <summary>Gets the only schema of a project that compiles without a warning.</summary>
    internal static string Describe(params string[] sources)
    {
        var compilation = GeneratorHost.Compile(sources);
        GeneratorHost.GenerateValid(compilation);
        var result = GeneratorHost.CreateDriver().RunGenerators(compilation).GetRunResult().Results[0];
        return ((SchemaModel)result.TrackedSteps[JsonRpcGenerator.SchemaStep].Single().Outputs.Single().Value).Json;
    }

    /// <summary>Writes quotes as they are in the document.</summary>
    private static readonly JsonSerializerOptions s_readable = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Gets the schema of a property.</summary>
    private static string DescribeProperty(string property, string types = "")
    {
        var schema = Describe(Attributes, $$"""
            {{Usings}}
            /// <summary>The settings.</summary>
            [Settings("test", Risk.None, Json = typeof(SettingsJson))]
            public sealed record Settings
            {
                /// <summary>The value.</summary>
                {{property}}
            }
            {{types}}
            {{Context()}}
            """);
        using var document = JsonDocument.Parse(schema);
        var value = document.RootElement.GetProperty("properties").EnumerateObject().Single().Value;
        return JsonSerializer.Serialize(value, s_readable).Replace("\"description\":\"The value.\",", "");
    }

    private const string Network = """
        /// <summary>How the machine reaches its networks.</summary>
        [Settings("sample.network", Risk.Reboots, IsLive = true, Json = typeof(SettingsJson))]
        internal sealed record Settings
        {
            /// <summary>The name servers, the best one first.</summary>
            [MaxCount(3), TextFormat(TextFormat.Address)]
            public string[] NameServers { get; init; } = [];

            /// <summary>The cards by their
            /// hardware address.</summary>
            [MaxCount(8), KeyFormat(TextFormat.HardwareAddress)]
            public Dictionary<string, FixedAddress> Cards { get; init; } = [];

            /// <summary>How it logs.</summary>
            public Level? Level { get; init; }

            [JsonIgnore] public bool IsEmpty => Cards.Count == 0;

            public void Check() { }
        }

        /// <summary>The fixed address of a card.</summary>
        internal sealed record FixedAddress
        {
            /// <summary>The address.</summary>
            [TextFormat(TextFormat.Address)]
            public required string Address { get; init; }

            /// <summary>The router, if it has one.</summary>
            public string? Gateway { get; init; }
        }

        internal enum Level
        {
            /// <summary>Only errors.</summary>
            Low,
            /// <summary>Everything.</summary>
            [JsonStringEnumMemberName("all")] High,
        }
        """;

    [TestMethod]
    public void CompleteDocument()
    {
        var json = Describe(Attributes, Usings + Network, Context().Replace("public sealed", "internal sealed"));

        Assert.AreEqual("""
            {
              "$schema": "http://json-schema.org/draft-07/schema#",
              "title": "sample.network",
              "x-jsonrpc-schema": true,
              "description": "How the machine reaches its networks.",
              "type": "object",
              "properties": {
                "nameServers": {
                  "description": "The name servers, the best one first.",
                  "type": "array",
                  "maxItems": 3,
                  "items": {
                    "type": "string",
                    "x-format": "Address"
                  },
                  "default": []
                },
                "cards": {
                  "description": "The cards by their hardware address.",
                  "type": "object",
                  "maxProperties": 8,
                  "additionalProperties": {
                    "description": "The fixed address of a card.",
                    "type": "object",
                    "properties": {
                      "address": {
                        "description": "The address.",
                        "type": "string",
                        "x-format": "Address"
                      },
                      "gateway": {
                        "description": "The router, if it has one.",
                        "type": ["string", "null"],
                        "default": null
                      }
                    },
                    "required": [
                      "address"
                    ],
                    "additionalProperties": false
                  },
                  "default": {},
                  "x-key-format": "HardwareAddress"
                },
                "level": {
                  "description": "How it logs.",
                  "type": ["string", "null"],
                  "enum": [
                    "Low",
                    "all",
                    null
                  ],
                  "x-enum-descriptions": {
                    "Low": "Only errors.",
                    "all": "Everything."
                  },
                  "default": null
                }
              },
              "additionalProperties": false,
              "x-risk": "Reboots",
              "x-live": true
            }

            """.ReplaceLineEndings("\n"), json);
    }

    /// <summary>The schema is a valid JSON Schema, and says the same about JSON as <c>System.Text.Json</c>.</summary>
    [TestMethod]
    [DataRow("{}", true)]
    [DataRow("""{"nameServers":["10.0.0.1"],"cards":{"a":{"address":"b","gateway":null}},"level":"all"}""", true)]
    [DataRow("""{"level":null}""", true)]
    [DataRow("""{"level":"High"}""", false)]
    [DataRow("""{"nameServers":[1]}""", false)]
    [DataRow("""{"cards":{"a":{}}}""", false)]
    [DataRow("""{"cards":[]}""", false)]
    [DataRow("""{"other":1}""", false)]
    [DataRow("""{"cards":{"a":{"address":"b","other":1}}}""", false)]
    public void SchemaAgreesWithTheReader(string json, bool isValid)
    {
        using var schema = JsonDocument.Parse(Describe(Attributes, Usings + Network, Context().Replace("public sealed", "internal sealed")));
        CollectionAssert.AreEqual(Array.Empty<string>(), new SchemaValidator(OpenRpcTests.ReadResource("json-schema-draft-07.json")).Validate(schema.RootElement));

        using var value = JsonDocument.Parse(json);
        Assert.AreEqual(isValid, new SchemaValidator(schema.RootElement).Validate(value.RootElement).Count == 0);

        var context = (JsonSerializerContext)s_network.Value.GetType("SettingsJson", throwOnError: true)!.GetProperty("Default")!.GetValue(null)!;
        var type = JsonRpcTypes.ForRequests(context).GetTypeInfo(s_network.Value.GetType("Settings", throwOnError: true)!);
        if (isValid) Assert.IsNotNull(JsonSerializer.Deserialize(json, type));
        else Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Deserialize(json, type));
    }

    private static readonly Lazy<Assembly> s_network = new(static () =>
    {
        using var stream = new MemoryStream();
        var project = GeneratorHost.Compile(Attributes, Usings + Network, Context().Replace("public sealed", "internal sealed")).WithAssemblyName("SchemaNetwork");
        var result = GeneratorHost.Generate(project).Output.Emit(stream);
        Assert.IsTrue(result.Success, string.Join("\n", result.Diagnostics));
        return Assembly.Load(stream.ToArray());
    });

    [TestMethod]
    [DataRow("public bool X { get; init; }", """{"type":"boolean","default":false}""")]
    [DataRow("public bool X { get; init; } = true;", """{"type":"boolean","default":true}""")]
    [DataRow("public bool? X { get; init; }", """{"type":["boolean","null"],"default":null}""")]
    [DataRow("public byte X { get; init; } = 7;", """{"type":"integer","format":"uint8","minimum":0,"maximum":255,"default":7}""")]
    [DataRow("public sbyte X { get; init; } = -7;", """{"type":"integer","format":"int8","minimum":-128,"maximum":127,"default":-7}""")]
    [DataRow("public short X { get; init; }", """{"type":"integer","format":"int16","minimum":-32768,"maximum":32767,"default":0}""")]
    [DataRow("public ushort X { get; init; } = 'a';", """{"type":"integer","format":"uint16","minimum":0,"maximum":65535,"default":97}""")]
    [DataRow("public int X { get; init; } = 2 * Half; private const int Half = 21;", """{"type":"integer","format":"int32","minimum":-2147483648,"maximum":2147483647,"default":42}""")]
    [DataRow("public int? X { get; init; } = 5;", """{"type":["integer","null"],"format":"int32","minimum":-2147483648,"maximum":2147483647,"default":5}""")]
    [DataRow("public int? X { get; init; } = null;", """{"type":["integer","null"],"format":"int32","minimum":-2147483648,"maximum":2147483647,"default":null}""")]
    [DataRow("public uint X { get; init; } = uint.MaxValue;", """{"type":"integer","format":"uint32","minimum":0,"maximum":4294967295,"default":4294967295}""")]
    [DataRow("public long X { get; init; } = long.MinValue;", """{"type":"integer","format":"int64","default":-9223372036854775808}""")]
    [DataRow("public ulong X { get; init; } = 1;", """{"type":"integer","format":"uint64","minimum":0,"default":1}""")]
    [DataRow("public float X { get; init; } = 0.1f;", """{"type":"number","format":"float","default":0.1}""")]
    [DataRow("public double X { get; init; } = 0.1f;", """{"type":"number","format":"double","default":0.10000000149011612}""")]
    [DataRow("public double X { get; init; } = 5;", """{"type":"number","format":"double","default":5}""")]
    [DataRow("public decimal X { get; init; } = 1.50m;", """{"type":"number","format":"decimal","default":1.50}""")]
    [DataRow("public decimal X { get; init; } = 'a';", """{"type":"number","format":"decimal","default":97}""")]
    [DataRow("public int X { get; init; } = default;", """{"type":"integer","format":"int32","minimum":-2147483648,"maximum":2147483647,"default":0}""")]
    [DataRow("public string X { get; init; } = \"\";", """{"type":"string","default":""}""")]
    [DataRow("public string X { get; init; } = nameof(X) + \"\\\"\\n\";", """{"type":"string","default":"X\"\n"}""")]
    [DataRow("public string? X { get; init; }", """{"type":["string","null"],"default":null}""")]
    [DataRow("public string? X { get; init; } = \"a\";", """{"type":["string","null"],"default":"a"}""")]
    [DataRow("public string? X { get; init; } = default!;", """{"type":["string","null"],"default":null}""")]
    [DataRow("public Kind X { get; init; }", """{"type":"string","enum":["One","Two"],"x-enum-descriptions":{"One":"1.","Two":"2."},"default":"One"}""")]
    [DataRow("public Kind X { get; init; } = Kind.Two;", """{"type":"string","enum":["One","Two"],"x-enum-descriptions":{"One":"1.","Two":"2."},"default":"Two"}""")]
    [DataRow("public Kind? X { get; init; } = 0;", """{"type":["string","null"],"enum":["One","Two",null],"x-enum-descriptions":{"One":"1.","Two":"2."},"default":"One"}""")]
    [DataRow("public Kind[] X { get; init; } = [];", """{"type":"array","items":{"type":"string","enum":["One","Two"],"x-enum-descriptions":{"One":"1.","Two":"2."}},"default":[]}""")]
    [DataRow("public List<int> X { get; set; } = [];", """{"type":"array","items":{"type":"integer","format":"int32","minimum":-2147483648,"maximum":2147483647},"default":[]}""")]
    [DataRow("public ReadOnlyMemory<bool> X { get; init; }", """{"type":"array","items":{"type":"boolean"},"default":[]}""")]
    [DataRow("public IReadOnlyList<bool> X { get; init; } = [];", """{"type":"array","items":{"type":"boolean"},"default":[]}""")]
    [DataRow("[JsonPropertyName(\"y/z\")] public bool X { get; init; }", """{"type":"boolean","default":false}""")]
    public void TypesAndDefaultValues(string property, string expected)
    {
        Assert.AreEqual(expected, DescribeProperty(property, "public enum Kind { /** <summary>1.</summary> */ One, /** <summary>2.</summary> */ Two }"));
    }

    [TestMethod]
    [DataRow("[Range(1, 5)] public int X { get; init; } = 1;", """{"type":"integer","format":"int32","minimum":1,"maximum":5,"default":1}""")]
    [DataRow("[Range(1, 5)] public byte? X { get; init; }", """{"type":["integer","null"],"format":"uint8","minimum":1,"maximum":5,"default":null}""")]
    [DataRow("[Range(-1, 9007199254740992.0)] public long X { get; init; }", """{"type":"integer","format":"int64","minimum":-1,"maximum":9007199254740992,"default":0}""")]
    [DataRow("[Range(1, double.PositiveInfinity)] public ulong X { get; init; } = 1;", """{"type":"integer","format":"uint64","minimum":1,"default":1}""")]
    [DataRow("[Range(double.NegativeInfinity, 9)] public short X { get; init; }", """{"type":"integer","format":"int16","minimum":-32768,"maximum":9,"default":0}""")]
    [DataRow("[Range(0.5, 1e20)] public double X { get; init; } = 0.5;", """{"type":"number","format":"double","minimum":0.5,"maximum":1E+20,"default":0.5}""")]
    [DataRow("[Range(0, 9007199254740991.0)] public decimal X { get; init; }", """{"type":"number","format":"decimal","minimum":0,"maximum":9007199254740991,"default":0}""")]
    [DataRow("[Range(0, 0.25)] public decimal X { get; init; }", """{"type":"number","format":"decimal","minimum":0,"maximum":0.25,"default":0}""")]
    [DataRow("[Range(1, 5)] public int[] X { get; init; } = [];", """{"type":"array","items":{"type":"integer","format":"int32","minimum":1,"maximum":5},"default":[]}""")]
    [DataRow("[StringLength(4)] public string X { get; init; } = \"😀😀😀😀\";", """{"type":"string","maxLength":4,"default":"😀😀😀😀"}""")]
    [DataRow("[StringLength(4, MinimumLength = 1)] public string? X { get; init; }", """{"type":["string","null"],"minLength":1,"maxLength":4,"default":null}""")]
    [DataRow("[StringLength(4), MaxCount(2)] public string[] X { get; init; } = [];", """{"type":"array","maxItems":2,"items":{"type":"string","maxLength":4},"default":[]}""")]
    [DataRow("[TextFormat(TextFormat.Address)] public string? X { get; init; }", """{"type":["string","null"],"default":null,"x-format":"Address"}""")]
    public void Limits(string property, string expected)
    {
        Assert.AreEqual(expected, DescribeProperty(property).Replace("\\uD83D\\uDE00", "😀")); // No encoder of .NET writes it as it is
    }

    [TestMethod]
    [DataRow("[All(\"a\", 5, null, Flag = true, Off = false)] public string[] X { get; init; } = [];", """{"type":"array","items":{"type":"string","x-text":"a"},"default":[],"x-number":5,"x-flag":true}""")]
    [DataRow("[All(\"a\", 5, null, Again = 6, Types = new[] { typeof(int) })] public string X { get; init; } = \"\";", """{"type":"string","default":"","x-text":"a","x-number":6,"x-types":["int"]}""")]
    [DataRow("[Derived(Flag = true)] public bool X { get; init; }", """{"type":"boolean","default":false,"x-flag":true}""")]
    public void Keywords(string property, string expected)
    {
        Assert.AreEqual(expected, DescribeProperty(property, """
            public class BaseAttribute : Attribute { [JsonRpcSchemaKeyword("x-flag")] public bool Flag { get; set; } [JsonRpcSchemaKeyword("x-off")] public bool Off { get; set; } }
            public sealed class DerivedAttribute : BaseAttribute;
            public sealed class AllAttribute([JsonRpcSchemaKeyword("x-text", Target = JsonRpcSchemaTarget.Text)] string text, [JsonRpcSchemaKeyword("x-number")] int number, [JsonRpcSchemaKeyword("x-none")] string? none) : BaseAttribute
            {
                public string Text => text + number + none;
                [JsonRpcSchemaKeyword("x-number")] public int Again { get; set; }
                [JsonRpcSchemaKeyword("x-types")] public Type[]? Types { get; set; }
                public int Unused { get; set; } = 1;
            }
            """));
    }

    /// <summary>These types and their attributes can come from another project.</summary>
    internal const string Secrets = """
        public sealed class MarkAttribute([JsonRpcSchemaKeyword("x-secret")] bool isSecret) : Attribute { public bool IsSecret => isSecret; }
        public sealed class BelongsToAttribute([JsonRpcSchemaKeyword("x-belongs-to", IsPropertyName = true)] params string[] names) : Attribute { public string[] Names => names; }

        [JsonRpcSchemaString(IsWriteOnly = true), Mark(true), JsonConverter(typeof(SecretConverter))]
        public sealed class Secret { public string Text { get; init; } = ""; public object? Other => null; }

        [JsonRpcSchemaString, JsonConverter(typeof(ColorConverter))]
        public readonly struct Color;

        public sealed class SecretConverter : JsonConverter<Secret>
        {
            public override Secret? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => new() { Text = reader.GetString()! };
            public override void Write(Utf8JsonWriter writer, Secret value, JsonSerializerOptions options) => writer.WriteStringValue("(secret)");
        }

        public sealed class ColorConverter : JsonConverter<Color>
        {
            public override Color Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => default;
            public override void Write(Utf8JsonWriter writer, Color value, JsonSerializerOptions options) => writer.WriteStringValue("red");
        }
        """;

    [TestMethod]
    [DataRow("public Secret? X { get; init; }", """{"type":["string","null"],"default":null,"writeOnly":true,"x-secret":true}""")]
    [DataRow("[StringLength(63, MinimumLength = 8), TextFormat(TextFormat.Address)] public Secret? X { get; init; } = null;", """{"type":["string","null"],"minLength":8,"maxLength":63,"default":null,"writeOnly":true,"x-secret":true,"x-format":"Address"}""")]
    [DataRow("public Color? X { get; init; } = null;", """{"type":["string","null"],"default":null}""")]
    [DataRow("public Color? X { get; init; } = default(Color?);", """{"type":["string","null"],"default":null}""")]
    [DataRow("public Color? X { get; init; } = default!;", """{"type":["string","null"],"default":null}""")]
    [DataRow("public Color? X { get; init; } = default;", """{"type":["string","null"],"default":null}""")]
    [DataRow("[MaxCount(2)] public Color[] X { get; init; } = [];", """{"type":"array","maxItems":2,"items":{"type":"string"},"default":[]}""")]
    [DataRow("[StringLength(8)] public Secret[] X { get; init; } = [];", """{"type":"array","items":{"type":"string","maxLength":8,"writeOnly":true,"x-secret":true},"default":[]}""")]
    [DataRow("[BelongsTo(nameof(X))] public int X { get; init; }", """{"type":"integer","format":"int32","minimum":-2147483648,"maximum":2147483647,"default":0,"x-belongs-to":["x"]}""")]
    public void SchemaString(string property, string expected) => Assert.AreEqual(expected, DescribeProperty(property, Secrets));

    [TestMethod]
    public void SchemaStringWithConverterFactory()
    {
        var types = Secrets.Replace("typeof(ColorConverter)", "typeof(ColorFactory)") + """
            public sealed class ColorFactory : JsonConverterFactory
            {
                public override bool CanConvert(Type type) => type == typeof(Color);
                public override JsonConverter CreateConverter(Type type, JsonSerializerOptions options) => new ColorConverter();
            }
            """;
        Assert.AreEqual("""{"type":["string","null"],"default":null}""", DescribeProperty("public Color? X { get; init; }", types));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SchemaStringsFromAnotherProject(bool isSource)
    {
        var library = isSource ? GeneratorHost.Compile(Secrets).WithAssemblyName("Library").ToMetadataReference() : GeneratorHost.CompileLibrary(Secrets);
        var compilation = GeneratorHost.Compile(Attributes, Usings + """
            /// <summary>The settings.</summary>
            [Settings("test", Risk.None, Json = typeof(SettingsJson))]
            public sealed record Settings
            {
                /// <summary>The networks.</summary>
                public Dictionary<string, Network> Networks { get; init; } = [];
            }
            /// <summary>A network.</summary>
            public sealed record Network
            {
                /// <summary>The name.</summary>
                [JsonPropertyName("ssid")] public required string Name { get; init; }
                /// <summary>The kind.</summary>
                public string UsedKind { get; init; } = "";
                /// <summary>The password.</summary>
                [BelongsTo(nameof(Name), nameof(UsedKind))] public Secret? Password { get; init; }
                /// <summary>The key.</summary>
                public required Secret Key { get; init; }
                /// <summary>The color.</summary>
                public Color? Color { get; init; }
            }
            """, Context()).AddReferences(library);
        GeneratorHost.GenerateValid(compilation);
        var result = GeneratorHost.CreateDriver().RunGenerators(compilation).GetRunResult().Results[0];
        using var document = JsonDocument.Parse(((SchemaModel)result.TrackedSteps[JsonRpcGenerator.SchemaStep].Single().Outputs.Single().Value).Json);
        var entry = document.RootElement.GetProperty("properties").GetProperty("networks").GetProperty("additionalProperties");
        Assert.AreEqual("""{"description":"The password.","type":["string","null"],"default":null,"writeOnly":true,"x-secret":true,"x-belongs-to":["ssid","usedKind"]}""", JsonSerializer.Serialize(entry.GetProperty("properties").GetProperty("password"), s_readable));
        CollectionAssert.AreEqual(new[] { "ssid", "key" }, entry.GetProperty("required").EnumerateArray().Select(static item => item.GetString()).ToArray());
        Assert.AreEqual("""{"description":"The key.","type":"string","writeOnly":true,"x-secret":true}""", JsonSerializer.Serialize(entry.GetProperty("properties").GetProperty("key"), s_readable));
        Assert.AreEqual("""{"description":"The color.","type":["string","null"],"default":null}""", JsonSerializer.Serialize(entry.GetProperty("properties").GetProperty("color")));
    }

    [TestMethod]
    public void PositionalStringNamesAnInheritedProperty()
    {
        using var document = JsonDocument.Parse(Describe(Secrets, """
            public sealed class LinkAttribute : Attribute
            {
                [JsonRpcSchemaKeyword("x-link", IsPropertyName = true)] public string? Name { get; set; }
            }
            public record Base
            {
                /// <summary>The network name.</summary>
                [JsonPropertyName("network-id")] public string? Ssid { get; init; }
            }
            [JsonRpcSchema("test", Json = typeof(SettingsJson))]
            public sealed partial record Settings : Base;
            """, Usings + """
            /// <summary>The settings.</summary>
            /// <param name="Password">The password.</param>
            public partial record Settings([Link(Name = nameof(Base.Ssid)), StringLength(63)] Secret? Password = null);
            """, Context()));
        var password = document.RootElement.GetProperty("properties").GetProperty("password");
        Assert.AreEqual("network-id", password.GetProperty("x-link").GetString());
        Assert.IsTrue(password.GetProperty("writeOnly").GetBoolean());
        Assert.AreEqual(63, password.GetProperty("maxLength").GetInt32());
        Assert.AreEqual(JsonValueKind.Null, password.GetProperty("default").ValueKind);
    }

    /// <summary>The attributes of a positional record are those of its parameters, and so are its comments and default values.</summary>
    [TestMethod]
    public void PositionalRecord()
    {
        var json = Describe(Attributes, Usings + """
            /// <summary>The settings.</summary>
            /// <param name="Size">The size.</param>
            /// <param name="Kind">The kind.</param>
            [Settings("test", Risk.None, Json = typeof(SettingsJson))]
            public sealed record Settings([Range(1, 9)] int Size = 5, Kind Kind = Kind.Two)
            {
                /// <summary>The text.</summary>
                [TextFormat(TextFormat.Address)] public string? Text { get; init; } = null;
                /// <summary>The parts.</summary>
                public Dictionary<string, Part> Parts { get; init; } = [];
            }
            /// <summary>A part.</summary>
            /// <param name="Id">The id.</param>
            /// <param name="Weight">The weight.</param>
            public sealed record Part([StringLength(3)] string Id, double Weight = 1);
            public enum Kind { /** <summary>1.</summary> */ One, /** <summary>2.</summary> */ Two }
            """, Context());
        using var document = JsonDocument.Parse(json);
        var properties = document.RootElement.GetProperty("properties");
        Assert.AreEqual("""{"description":"The size.","type":"integer","format":"int32","minimum":1,"maximum":9,"default":5}""", JsonSerializer.Serialize(properties.GetProperty("size")));
        Assert.AreEqual("\"Two\"", properties.GetProperty("kind").GetProperty("default").GetRawText());
        var part = properties.GetProperty("parts").GetProperty("additionalProperties");
        Assert.AreEqual("""{"id":{"description":"The id.","type":"string","maxLength":3},"weight":{"description":"The weight.","type":"number","format":"double","default":1}}""", JsonSerializer.Serialize(part.GetProperty("properties")));
        Assert.AreEqual("""["id"]""", JsonSerializer.Serialize(part.GetProperty("required")));
    }

    /// <summary>A mark names a property in C#, and the schema has its name in JSON. Either property can be inherited or positional, and several can name the same one.</summary>
    [TestMethod]
    public void ReplacedMembers()
    {
        using var schema = JsonDocument.Parse(Describe(Attributes, Usings + """
            public abstract record Base
            {
                /// <summary>An inherited old one.</summary>
                [ReplacedBy(nameof(Settings.Newest)), StringLength(9), TextFormat(TextFormat.Address)] public string? Old { get; init; }
                /// <summary>An old one that is overridden.</summary>
                [ReplacedBy("Next")] public virtual int Virtual { get; init; }
                /// <summary>An inherited new one.</summary>
                public int Next { get; init; }
            }
            /// <summary>The settings.</summary>
            /// <param name="Older">A positional old one.</param>
            /// <param name="Newest">A positional new one.</param>
            [JsonRpcSchema("test", Json = typeof(SettingsJson))]
            public sealed record Settings([ReplacedBy(nameof(Settings.Newest))] int Older = 3, [property: JsonPropertyName("the \"newest\"")] string? Newest = null) : Base
            {
                /// <summary>An old list.</summary>
                [MaxCount(2), ReplacedBy(nameof(Parts))] public string[] List { get; init; } = [];
                /// <summary>The parts.</summary>
                public Dictionary<string, Part> Parts { get; init; } = [];
                /// <summary>An old one that is overridden.</summary>
                public override int Virtual { get; init; }
            }
            /// <summary>A part.</summary>
            public sealed record Part;
            """, Context()));
        var properties = schema.RootElement.GetProperty("properties");
        Assert.AreEqual("""{"description":"An inherited old one.","type":["string","null"],"maxLength":9,"default":null,"deprecated":true,"x-replaced-by":"the \"newest\"","x-format":"Address"}""", JsonSerializer.Serialize(properties.GetProperty("old"), s_readable));
        Assert.AreEqual("""{"description":"An old list.","type":"array","maxItems":2,"items":{"type":"string"},"default":[],"deprecated":true,"x-replaced-by":"parts"}""", JsonSerializer.Serialize(properties.GetProperty("list"), s_readable));
        var replaced = properties.EnumerateObject().Where(static member => member.Value.TryGetProperty("deprecated", out _)).ToDictionary(static member => member.Name, static member => member.Value.GetProperty("x-replaced-by").GetString());
        CollectionAssert.AreEquivalent(new Dictionary<string, string?> { ["old"] = "the \"newest\"", ["virtual"] = "next", ["older"] = "the \"newest\"", ["list"] = "parts" }, replaced);

        // The mark only informs: the old members stay valid
        CollectionAssert.AreEqual(Array.Empty<string>(), new SchemaValidator(OpenRpcTests.ReadResource("json-schema-draft-07.json")).Validate(schema.RootElement));
        Assert.IsEmpty(new SchemaValidator(schema.RootElement).Validate(JsonElement.Parse("""{"old":"a","older":1,"list":["b"]}""")));
    }

    [TestMethod]
    public void PositionalOverrideCanChangeTheReplacement()
    {
        using var schema = JsonDocument.Parse(Describe(Usings + """
            public abstract record Base
            {
                [ReplacedBy(nameof(Next)), Range(1, 5)] public abstract int Old { get; init; }
                /// <summary>The first replacement.</summary>
                public int Next { get; init; }
            }
            /// <summary>The settings.</summary>
            /// <param name="Old">The old value.</param>
            /// <param name="Newest">The new value.</param>
            [JsonRpcSchema("test", Json = typeof(SettingsJson))]
            public sealed record Settings([ReplacedBy(nameof(Settings.Newest)), Range(1, 9)] int Old = 2, int Newest = 3) : Base;
            """, Context()));
        var old = schema.RootElement.GetProperty("properties").GetProperty("old");
        Assert.AreEqual("newest", old.GetProperty("x-replaced-by").GetString());
        Assert.AreEqual(9, old.GetProperty("maximum").GetInt32());
    }

    [TestMethod]
    public void OverrideInheritsTheMarkOfAPositionalParameter()
    {
        using var schema = JsonDocument.Parse(Describe(Usings + """
            public abstract record Base { public abstract int Old { get; init; } }
            /// <param name="Next">The new value.</param>
            public record Middle([ReplacedBy(nameof(Middle.Next)), Range(1, 9)] int Old = 2, int Next = 3) : Base;
            /// <summary>The settings.</summary>
            [JsonRpcSchema("test", Json = typeof(SettingsJson))]
            public sealed record Settings : Middle
            {
                /// <summary>The old value.</summary>
                public override int Old { get; init; } = 2;
            }
            """, Context()));
        var old = schema.RootElement.GetProperty("properties").GetProperty("old");
        Assert.AreEqual("next", old.GetProperty("x-replaced-by").GetString());
        Assert.AreEqual(9, old.GetProperty("maximum").GetInt32());
    }

    /// <summary>A base class of the project, a class without <c>record</c>, a partial one, and a schema without a member.</summary>
    [TestMethod]
    public void OtherClasses()
    {
        const string derived = """
            public abstract class Base
            {
                /// <summary>The size.</summary>
                public int Size { get; set; } = 3;
            }
            /// <summary>The settings.</summary>
            [JsonRpcSchema("test", Json = typeof(SettingsJson))]
            public sealed partial class Settings : Base;
            public partial class Settings
            {
                /// <summary>The name.</summary>
                public string Name { get; set; } = "a";
            }
            """;
        using var document = JsonDocument.Parse(Describe(derived, Context()));
        CollectionAssert.AreEqual(new[] { "name", "size" }, document.RootElement.GetProperty("properties").EnumerateObject().Select(static member => member.Name).ToArray());

        Assert.Contains("\"properties\": {},", Describe("/** <summary>Nothing.</summary> */ [JsonRpcSchema(\"test\", Json = typeof(SettingsJson))] public sealed record Settings;", Context()));
    }

    /// <summary>The deepest that is possible: the record, a dictionary, a record, a dictionary, a record, a list.</summary>
    [TestMethod]
    public void SixLevels()
    {
        Assert.Contains("\"items\"", Describe(Levels("public int[] Values { get; init; } = [];"), Context()));
    }

    internal static string Levels(string deepest) => $$"""
        /// <summary>1.</summary>
        [JsonRpcSchema("test", Json = typeof(SettingsJson))]
        public sealed record Settings { /** <summary>2.</summary> */ public Dictionary<string, Three> Two { get; init; } = []; }
        /// <summary>3.</summary>
        public sealed record Three { /** <summary>4.</summary> */ public Dictionary<string, Five> Four { get; init; } = []; }
        /// <summary>5.</summary>
        public sealed record Five { /** <summary>6.</summary> */ {{deepest}} }
        """;

    [TestMethod]
    public void KeywordsDoNotHideEachOther()
    {
        const string attributes = """
            public sealed class UnitsAttribute([JsonRpcSchemaKeyword("x-unit")] string list, [JsonRpcSchemaKeyword("x-unit", Target = JsonRpcSchemaTarget.Text)] string text) : Attribute
            {
                public string List => list;
                public string Text => text;
            }
            public sealed class OptionalAttribute([JsonRpcSchemaKeyword("x-unit")] string? name) : Attribute { public string? Name => name; }
            """;
        var value = DescribeProperty("[Units(\"list\", \"item\"), Optional(null)] public string[] X { get; set; } = [];", attributes);
        Assert.AreEqual("""{"type":"array","items":{"type":"string","x-unit":"item"},"default":[],"x-unit":"list"}""", value);
    }

    [TestMethod]
    public void CultureDoesNotAffectTheSchema()
    {
        var before = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("fr-FR");
            var value = DescribeProperty("[Range(-0.25, 1.5)] public decimal X { get; set; } = -0.1m;");
            Assert.AreEqual("""{"type":"number","format":"decimal","minimum":-0.25,"maximum":1.5,"default":-0.1}""", value);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = before;
        }
    }

    [TestMethod]
    public void LengthCountsUnicodeCodePointsAtBothEnds()
    {
        using var schema = JsonDocument.Parse(DescribeProperty("[StringLength(2, MinimumLength = 2)] public string X { get; set; } = \"😀a\";"));
        var validator = new SchemaValidator(schema.RootElement);
        Assert.IsNotEmpty(validator.Validate(JsonElement.Parse("\"😀\"")));
        Assert.IsEmpty(validator.Validate(JsonElement.Parse("\"😀a\"")));
        Assert.IsNotEmpty(validator.Validate(JsonElement.Parse("\"😀ab\"")));
    }

    [TestMethod]
    public void ContractAndSchemaCannotCollideInTheGenerator()
    {
        var files = GeneratorHost.GenerateValid(GeneratorHost.Compile("""
            namespace Test { [JsonRpcContract("clock", 1)] public interface Schema { Task TickAsync(CancellationToken cancellationToken); } }
            /** <summary>The settings.</summary> */ [JsonRpcSchema("test", Json = typeof(SettingsJson))]
            public sealed record Settings;
            """, Context()));
        Assert.HasCount(2, files);
    }

    [TestMethod]
    public void OverrideKeepsInheritedLimitsAndKeywords()
    {
        var schema = Describe(Attributes, Usings + """
            [AttributeUsage(AttributeTargets.Property, Inherited = false)]
            public sealed class LocalAttribute([JsonRpcSchemaKeyword("x-local")] string text) : Attribute { public string Text => text; }
            public record Base
            {
                [Local("local"), TextFormat(TextFormat.Address), StringLength(40)]
                public virtual string? Name { get; init; }
            }
            /// <summary>The settings.</summary>
            [JsonRpcSchema("test", Json = typeof(SettingsJson))]
            public sealed record Settings : Base
            {
                /// <summary>The name.</summary>
                public override string? Name { get; init; } = "a";
            }
            """, Context());
        using var document = JsonDocument.Parse(schema);
        var name = document.RootElement.GetProperty("properties").GetProperty("name");
        Assert.AreEqual(40, name.GetProperty("maxLength").GetInt32());
        Assert.AreEqual("Address", name.GetProperty("x-format").GetString());
        Assert.IsFalse(name.TryGetProperty("x-local", out _));
        Assert.AreEqual("a", name.GetProperty("default").GetString());
    }

    [TestMethod]
    public void InheritedPositionalPropertyKeepsItsDefaultAndDocumentation()
    {
        var schema = Describe(Usings + """
            /// <param name="Size">The size.</param>
            public record Base([Range(1, 10)] int Size = 5);
            public class Outer
            {
                /// <summary>The settings.</summary>
                [JsonRpcSchema("test", Json = typeof(SettingsJson))]
                public sealed record Settings : Base;
            }
            """, Context("Outer.Settings"));
        using var document = JsonDocument.Parse(schema);
        var size = document.RootElement.GetProperty("properties").GetProperty("size");
        Assert.AreEqual(5, size.GetProperty("default").GetInt32());
        Assert.AreEqual(10, size.GetProperty("maximum").GetInt32());
        Assert.AreEqual("The size.", size.GetProperty("description").GetString());
    }

    [TestMethod]
    public void PartialRecordWithoutADocumentationFile()
    {
        var compilation = GeneratorHost.Compile(["""
            [JsonRpcSchema("test", Json = typeof(SettingsJson))]
            public sealed partial record Settings;
            """, """
            /// <summary>The settings.</summary>
            /// <param name="Size">The size.</param>
            public partial record Settings(int Size = 42);
            """, Context()], Microsoft.CodeAnalysis.DocumentationMode.None);
        var files = GeneratorHost.GenerateValid(compilation);
        Assert.Contains("The size.", files.Single().Value);
    }

    [TestMethod]
    public void UnusualEnumDefaults()
    {
        const string types = """
            public enum Signed : long { /** <summary>Low.</summary> */ Low = long.MinValue }
            public enum Unsigned : ulong { /** <summary>High.</summary> */ [JsonStringEnumMemberName("max")] High = ulong.MaxValue }
            """;
        Assert.Contains("\"default\":\"Low\"", DescribeProperty("public Signed X { get; init; } = Signed.Low;", types));
        Assert.Contains("\"default\":\"max\"", DescribeProperty("public Unsigned X { get; init; } = Unsigned.High;", types));
    }

    [TestMethod]
    public void GeneratedFileHasTheSchema()
    {
        var files = GeneratorHost.GenerateValid(GeneratorHost.Compile(Attributes, Usings + Network, Context().Replace("public sealed", "internal sealed")), out var output);
        CollectionAssert.AreEqual(new[] { "sample.network.schema-json.g.cs" }, files.Keys.ToArray());
        var attribute = output.Assembly.GetAttributes().Single(static attribute => attribute.AttributeClass!.Name == "JsonRpcGeneratedFileAttribute");
        Assert.AreEqual("sample.network.schema.json", attribute.ConstructorArguments[0].Value);
        Assert.AreEqual(Describe(Attributes, Usings + Network, Context().Replace("public sealed", "internal sealed")), ((string)attribute.ConstructorArguments[1].Value!).ReplaceLineEndings("\n"));
    }
}
