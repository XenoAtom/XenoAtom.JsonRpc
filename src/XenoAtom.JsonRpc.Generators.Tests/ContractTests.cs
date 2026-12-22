// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace XenoAtom.JsonRpc.Generators.Tests;

/// <summary>
/// The generated code of contracts without errors.
/// </summary>
[TestClass]
public sealed class ContractTests
{
    /// <summary>The contract of <c>HandWrittenContract.cs</c>.</summary>
    private const string HandWritten = """
        namespace XenoAtom.JsonRpc.Tests.HandWritten;

        [JsonRpcContract("test.hand", 1, Minor = 2, Json = typeof(HandWrittenJson))]
        public interface IHandWritten
        {
            Task<State> GetStateAsync(CancellationToken cancellationToken);

            [JsonRpcPermission("set")]
            Task SetTimeAsync(DateTimeOffset time, CancellationToken cancellationToken);

            [Idempotent, Deadline(2.5)]
            ValueTask<int> AddAsync(int left, int right = 1, CancellationToken cancellationToken = default);

            [OneWay]
            ValueTask LogAsync(string message, string? category, CancellationToken cancellationToken);

            Task<State?> FindAsync(StateKind kind, Query query, TimeSpan? age, byte[] data, CancellationToken cancellationToken);

            IAsyncEnumerable<State> WatchAsync(int count, CancellationToken cancellationToken);
        }

        public sealed record State(DateTimeOffset Now, bool IsSynchronized);

        public sealed record Query(string Text, int Maximum = 10);

        public enum StateKind
        {
            Current,
            Previous,
        }

        [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
        [JsonSerializable(typeof(State))]
        [JsonSerializable(typeof(Query))]
        [JsonSerializable(typeof(StateKind))]
        public sealed partial class HandWrittenJson : JsonSerializerContext;
        """;

    [TestMethod]
    public void HandWrittenContractHasTheExpectedCode()
    {
        var files = GeneratorHost.GenerateValid(GeneratorHost.Compile(HandWritten));

        using var reader = new StreamReader(typeof(ContractTests).Assembly.GetManifestResourceStream("HandWritten.generated.txt")!);
        Assert.HasCount(1, files);
        var expected = reader.ReadToEnd().Replace("\r\n", "\n");
        var actual = files["XenoAtom.JsonRpc.Tests.HandWritten.IHandWritten.g.cs"];
        var path = Path.Combine(AppContext.BaseDirectory, "HandWritten.generated.txt");
        if (expected != actual) File.WriteAllText(path, actual);
        Assert.AreEqual(expected, actual, $"When the change is wanted, copy {path} into the project.");
    }

    [TestMethod]
    public void NothingIsGeneratedWithoutAContract()
    {
        Assert.IsEmpty(GeneratorHost.GenerateValid(GeneratorHost.Compile("[Obsolete] public interface INotAContract { }")));
    }

    [TestMethod]
    public void EveryTypeCompilesAsParameterAndResult()
    {
        string[] types =
        [
            "bool", "byte", "sbyte", "short", "ushort", "int", "uint", "long", "ulong", "float", "double", "decimal", "string", "Guid", "DateTime", "DateTimeOffset", "TimeSpan", "byte[]",
            "Point", "Kind", "Item", "Shape", "int[]", "Item?[]", "List<string?>", "List<byte>", "IReadOnlyList<Item>", "IEnumerable<int?>", "Dictionary<string, Item?>", "IReadOnlyDictionary<string, List<Kind>>",
        ];
        var methods = types.SelectMany(static type => new[] { type, type + "?" }).Select(static (type, i) => $"""
                Task<{type}> Task{i}Async({type} value, CancellationToken cancellationToken);
                ValueTask<{type}> ValueTask{i}Async(int first, {type} value, CancellationToken cancellationToken);
                IAsyncEnumerable<{type}> Stream{i}Async({type} value, CancellationToken cancellationToken);
            """);
        GeneratorHost.GenerateValid(GeneratorHost.Compile($$"""
            [JsonRpcContract("test.types", 1, Json = typeof(Json))]
            public interface ITypes
            {
            {{string.Join("\n", methods)}}
            }

            public readonly record struct Point(int X, int Y);
            public enum Kind { One, Two }
            public sealed class Item { public required string Name { get; init; } public Point? Point { get; set; } public List<Kind> Kinds { get; set; } = []; }
            [JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
            [JsonDerivedType(typeof(Circle), "circle")]
            [JsonDerivedType(typeof(Square), 2)]
            public abstract record Shape(string Name);
            public sealed record Circle(string Name, double Radius) : Shape(Name);
            public sealed record Square(string Name, double Size) : Shape(Name);

            {{GeneratorHost.ContextOptions}}
            {{string.Join("\n", types.Skip(18).Select(static type => $"[JsonSerializable(typeof({type}))]"))}}
            public sealed partial class Json : JsonSerializerContext;
            """));
    }

    [TestMethod]
    public void SimpleTypesNeedNoContext()
    {
        var file = GeneratorHost.GenerateValid(GeneratorHost.Compile("""
            [JsonRpcContract("test.simple", 1)]
            internal interface ISimple
            {
                Task<string?> GetAsync(int? id, byte[]? data, CancellationToken cancellationToken);
                ValueTask<int?> CountAsync(CancellationToken cancellationToken);
            }
            """))["ISimple.g.cs"];

        Assert.Contains("JsonTypeInfo<string?> AnswerNullableString = global::XenoAtom.JsonRpc.Generated.JsonRpcTypes.String!;", file);
        Assert.Contains("JsonTypeInfo<int?> AnswerNullableInt32 = global::XenoAtom.JsonRpc.Generated.JsonRpcTypes.Nullable(global::XenoAtom.JsonRpc.Generated.JsonRpcTypes.Int32);", file);
        Assert.DoesNotContain("s_answers", file);
    }

    [TestMethod]
    public void ContractWithoutMethodsCompiles()
    {
        Assert.HasCount(1, GeneratorHost.GenerateValid(GeneratorHost.Compile("""[JsonRpcContract("test.empty", 1)] public interface IEmpty { const int Maximum = 5; enum Kind { One } }""")));
    }

    [TestMethod]
    public void NamesOnTheWire()
    {
        var file = GeneratorHost.GenerateValid(GeneratorHost.Compile("""
            [JsonRpcContract("sample.clock", 2)]
            public interface IClock
            {
                [JsonRpcPermission("set")]
                Task SetTimeAsync(DateTime time, CancellationToken cancellationToken);
                Task GetURLAsync(CancellationToken cancellationToken);
                Task IOStateAsync(CancellationToken cancellationToken);
                Task Async(CancellationToken cancellationToken);
            }
            """))["IClock.g.cs"];

        // A permission belongs to the contract and not to its version
        Assert.Contains("""new("sample.clock.v2/setTime", global::XenoAtom.JsonRpc.Generated.JsonRpcMethodFlags.None, "time") { Permission = "sample.clock/set" };""", file);
        Assert.Contains("\"sample.clock.v2/getURL\"", file);
        Assert.Contains("\"sample.clock.v2/ioState\"", file);
        Assert.Contains("\"sample.clock.v2/async\"", file);
        Assert.Contains("base(\"sample.clock\", 2, 0, ", file);
    }

    [TestMethod]
    public void CamelCaseIsTheOneOfSystemTextJson()
    {
        foreach (var name in new[] { "", "a", "A", "AB", "ABC", "Ab", "aB", "GetURL", "IOState", "URLValue", "URL", "X1", "XY1", "X_Y", "_Name", "Éa", "ÉAb", "XMLHttpRequest", "I", "IPhone", "IsOK", "ID3" })
            Assert.AreEqual(System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(name), Names.ToCamelCase(name));
    }

    [TestMethod]
    public void FlagsOfMethods()
    {
        var file = GeneratorHost.GenerateValid(GeneratorHost.Compile("""
            [JsonRpcContract("test.flags", 1)]
            public interface IFlags
            {
                [Idempotent] IAsyncEnumerable<int> WatchAsync(CancellationToken cancellationToken);
                [Idempotent] IAsyncEnumerable<string?> WatchTextAsync(CancellationToken cancellationToken);
                [OneWay, Idempotent, Deadline(3)] Task LogAsync(CancellationToken cancellationToken);
            }
            """))["IFlags.g.cs"].Replace("global::XenoAtom.JsonRpc.Generated.JsonRpcMethodFlags.", "");

        Assert.Contains("(\"test.flags/watch\", Stream | Idempotent);", file);
        Assert.Contains("(\"test.flags/watchText\", Stream | Idempotent | NullableResult);", file);
        Assert.Contains("(\"test.flags/log\", OneWay | Idempotent) { Deadline = global::System.TimeSpan.FromSeconds(3D) };", file);
    }

    [TestMethod]
    public void DefaultValuesAreTheSameInTheService()
    {
        const string source = """
            [JsonRpcContract("test.defaults", 1, Json = typeof(Json))]
            public interface IDefaults
            {
                Task IntegersAsync(byte a = 255, sbyte b = -128, short c = -5, ushort d = 5, int e = int.MinValue, uint f = uint.MaxValue, long g = long.MinValue, ulong h = ulong.MaxValue, CancellationToken cancellationToken = default);
                Task NumbersAsync(float a = 0.1f, double b = 0.1, double c = double.MaxValue, double d = -0.0, double e = 1e16, decimal f = 1.10m, decimal g = decimal.MinValue, float h = float.Epsilon, CancellationToken cancellationToken = default);
                Task SpecialAsync(double a = double.NaN, double b = double.NegativeInfinity, float c = float.PositiveInfinity, float? d = float.NaN, CancellationToken cancellationToken = default);
                Task TextsAsync(string a = "", string b = "a\"b\\c\r\n\t\0\u2028\ud83d\ude00\ud800{}", string? c = null, string? d = "x", bool e = true, CancellationToken cancellationToken = default);
                Task EnumsAsync(Kind a = Kind.Two, Kind b = default, Kind? c = Kind.Two, Kind? d = null, Kind e = (Kind)(-7), Big f = Big.Large, CancellationToken cancellationToken = default);
                Task NullablesAsync(int? a = 5, short? b = -5, long? c = null, decimal? d = 2.5m, byte[]? e = null, Item? f = null, Point? g = null, CancellationToken cancellationToken = default);
                Task StructsAsync(Guid a = default, DateTime b = default, DateTimeOffset c = default, TimeSpan d = default, Point e = default, CancellationToken cancellationToken = default);
            }

            public enum Kind { One, Two, Negative = -7 }
            public enum Big : ulong { Large = ulong.MaxValue }
            public sealed record Item(int Value);
            public record struct Point(int X, int Y);

            [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
            [JsonSerializable(typeof(Kind)), JsonSerializable(typeof(Big)), JsonSerializable(typeof(Item)), JsonSerializable(typeof(Point))]
            public sealed partial class Json : JsonSerializerContext;
            """;
        var file = GeneratorHost.GenerateValid(GeneratorHost.Compile(source), out var output)["IDefaults.g.cs"];

        // The compiler evaluates both: the default value of the interface, and the start value of the variable in the generated code.
        var tree = output.SyntaxTrees.Single(static tree => tree.FilePath.EndsWith("IDefaults.g.cs", StringComparison.Ordinal));
        var model = output.GetSemanticModel(tree);
        var count = 0;
        foreach (var method in output.GetTypeByMetadataName("IDefaults")!.GetMembers().OfType<IMethodSymbol>())
        {
            var name = "Invoke_" + Names.ToWireName(method.Name);
            var code = tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().Single(node => node.Identifier.Text == name);
            foreach (var parameter in method.Parameters.SkipLast(1))
            {
                var value = code.DescendantNodes().OfType<VariableDeclaratorSyntax>().Single(node => node.Identifier.Text == parameter.Name).Initializer!.Value;
                var constant = model.GetConstantValue(value);
                var actual = constant.HasValue ? constant.Value : value.ToString();
                var expected = parameter.ExplicitDefaultValue ?? (parameter.Type.IsValueType && parameter.NullableAnnotation != NullableAnnotation.Annotated ? "default" : null);
                if (expected is byte or sbyte or short or ushort) expected = Convert.ToInt32(expected);
                Assert.AreEqual(expected, actual, $"{method.Name} {parameter.Name}: {value}");
                if (expected is double d) Assert.AreEqual(double.IsNegative(d), double.IsNegative((double)actual!));
                if (expected is decimal m) Assert.AreEqual(m.Scale, ((decimal)actual!).Scale);
                count++;
            }

            Assert.Contains($"OptionalParameters = 0b{new string('1', method.Parameters.Length - 1)}", file);
        }

        Assert.AreEqual(43, count);

        // JSON has no text for these values, so the client leaves the parameter out
        Assert.Contains("if (!a.Equals(double.NaN)) request.Json.WriteNumber(\"a\"u8, a);", file);
        Assert.Contains("if (d is null) request.Json.WriteNull(\"d\"u8); else if (!d.GetValueOrDefault().Equals(float.NaN)) request.Json.WriteNumber(\"d\"u8, d.GetValueOrDefault());", file);
    }

    [TestMethod]
    public void OnlyTheParametersWithADefaultValueAreOptional()
    {
        var file = GeneratorHost.GenerateValid(GeneratorHost.Compile($$"""
            [JsonRpcContract("test.many", 1)]
            public interface IMany
            {
                Task ManyAsync({{string.Join(", ", Enumerable.Range(0, 32).Select(static i => i == 31 ? "int p31 = 1" : $"int p{i}"))}}, CancellationToken cancellationToken = default);
            }
            """))["IMany.g.cs"];

        Assert.Contains("OptionalParameters = 0b1" + new string('0', 31), file);
    }

    [TestMethod]
    public void NamesOfTheUserCannotCollide()
    {
        var files = GeneratorHost.GenerateValid(GeneratorHost.Compile("""
            namespace First
            {
                [JsonRpcContract("first.clock", 1, Json = typeof(Json))]
                public interface IClock
                {
                    Task<Second.State> StateAsync(State state, Client client, ClockContract contract, CancellationToken cancellationToken);
                    Task<List<State>> ListAsync(CancellationToken cancellationToken);
                }
                public sealed record State(int Value);
                public sealed record Client(int Value);
                public sealed record ClockContract(int Value);

                [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
                [JsonSerializable(typeof(State), TypeInfoPropertyName = "FirstState"), JsonSerializable(typeof(Second.State), TypeInfoPropertyName = "SecondState")]
                [JsonSerializable(typeof(Client)), JsonSerializable(typeof(ClockContract)), JsonSerializable(typeof(List<State>), TypeInfoPropertyName = "FirstStates")]
                internal sealed partial class Json : JsonSerializerContext;
            }

            namespace Second
            {
                public sealed record State(string Value);

                [JsonRpcContract("second.clock", 1)]
                internal interface IClock
                {
                    Task @event(int @event, string @class, CancellationToken cancellationToken);
                    Task InvokeAsync(int service, int json, int call, int seen, int index, int index_2, CancellationToken cancellationToken);
                    Task ClientAsync(int request, string Json, int Begin, int cancellationToken, int s_method_client, int provider, CancellationToken token);
                }

                public class Outer
                {
                    protected internal static class Inner
                    {
                        [JsonRpcContract("nested.clock", 1)]
                        internal interface IClock
                        {
                            Task Begin(CancellationToken cancellationToken);
                            Task Methods(CancellationToken cancellationToken);
                            Task ToString(CancellationToken cancellationToken);
                            Task Json(CancellationToken cancellationToken);
                            Task Register(CancellationToken cancellationToken);
                        }
                    }
                }
            }
            """));

        CollectionAssert.AreEquivalent(new[] { "First.IClock.g.cs", "Second.IClock.g.cs", "Second.Outer.Inner.IClock.g.cs" }, files.Keys);
        Assert.Contains("new(\"second.clock/event\", global::XenoAtom.JsonRpc.Generated.JsonRpcMethodFlags.None, \"event\", \"class\")", files["Second.IClock.g.cs"]);
        Assert.Contains("request.Json.WriteNumber(\"event\"u8, @event);", files["Second.IClock.g.cs"]);
        Assert.Contains("request.Json.WriteNumber(\"index\"u8, index_3);", files["Second.IClock.g.cs"]);
    }

    [TestMethod]
    public void PartialInterfaceIsGeneratedOnce()
    {
        var files = GeneratorHost.GenerateValid(GeneratorHost.Compile(
            """[JsonRpcContract("test.partial", 1)] public partial interface IPartial { Task OneAsync(CancellationToken cancellationToken); }""",
            """[System.ComponentModel.Description("Other part")] public partial interface IPartial { Task TwoAsync(CancellationToken cancellationToken); }"""));

        Assert.HasCount(1, files);
        Assert.Contains("test.partial/two", files["IPartial.g.cs"]);
    }

    [TestMethod]
    [DataRow(NullableContextOptions.Disable)]
    [DataRow(NullableContextOptions.Enable)]
    public void ProjectCanHaveNullableOffAndObsoleteTypes(NullableContextOptions nullable)
    {
        var file = GeneratorHost.GenerateValid(GeneratorHost.Compile(
            ["""
             #nullable disable
             [Obsolete, JsonRpcContract("test.old", 1, Json = typeof(Json))]
             public interface IOld
             {
                 [Obsolete("Use another one")]
                 Task<Old> GetAsync(string text, Old old, List<Old> list, byte[] data, CancellationToken cancellationToken);
                 IAsyncEnumerable<string> WatchAsync(string text = null, CancellationToken cancellationToken = default);
             }
             [Obsolete] public sealed class Old { public string Text { get; set; } }
             [Obsolete, JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
             [JsonSerializable(typeof(Old)), JsonSerializable(typeof(List<Old>))]
             public sealed partial class Json : JsonSerializerContext;
             """],
            DocumentationMode.None,
            nullable))["IOld.g.cs"];

        // Without annotations everything can be null, as for System.Text.Json
        Assert.DoesNotContain("ThrowIfNull", file);
        Assert.Contains("JsonRpcMethodFlags.NullableResult", file);
    }

    [TestMethod]
    public void AttributesCanBeDerivedInAnotherAssembly()
    {
        var library = GeneratorHost.CompileLibrary("""
            namespace Melody;
            public sealed class MelodyContractAttribute(int version, string name, string area = "all") : JsonRpcContractAttribute(name, version) { public string Area { get; } = area; }
            public sealed class MelodyPermissionAttribute(string text, string name) : JsonRpcPermissionAttribute(name) { public string Text { get; } = text; public bool Ask { get; set; } }
            """);
        var file = GeneratorHost.GenerateValid(GeneratorHost.Compile("""
            [Melody.MelodyContract(3, "melody.sound", Minor = 4)]
            public interface ISound
            {
                [Melody.MelodyPermission("Changes the volume", "volume", Ask = true)]
                Task SetVolumeAsync(double volume, CancellationToken cancellationToken);
            }
            """).AddReferences(library))["ISound.g.cs"];

        Assert.Contains("base(\"melody.sound\", 3, 4, ", file);
        Assert.Contains("new(\"melody.sound.v3/setVolume\"", file);
        Assert.Contains("Permission = \"melody.sound/volume\"", file);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AttachmentsUseTheirConverter(bool isInLibrary)
    {
        const string attachment = """
            [assembly: JsonRpcAttachment(typeof(OwnedFd), typeof(OwnedFdConverter))]
            public sealed class OwnedFd : IDisposable { public void Dispose() { } }
            public sealed class OwnedFdConverter : JsonConverter<OwnedFd>
            {
                public override OwnedFd? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => JsonRpcAttachments.Take<OwnedFd>(reader.GetInt32());
                public override void Write(Utf8JsonWriter writer, OwnedFd value, JsonSerializerOptions options) => writer.WriteNumberValue(JsonRpcAttachments.Add(value));
            }
            """;
        const string contract = """
            [JsonRpcContract("test.files", 1, MaxAttachments = 4, Json = typeof(Json))]
            public interface IFiles
            {
                Task<OwnedFd> OpenAsync(OwnedFd folder, OwnedFd? other, CancellationToken cancellationToken);
                Task<OwnedFd?> FindAsync(CancellationToken cancellationToken);
                IAsyncEnumerable<Entry> ListAsync(Entry first, CancellationToken cancellationToken);
            }
            public sealed record Entry(string Name, OwnedFd? File, List<OwnedFd> Others);
            [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
            [JsonSerializable(typeof(Entry))]
            public sealed partial class Json : JsonSerializerContext;
            """;
        var compilation = isInLibrary ? GeneratorHost.Compile(contract).AddReferences(GeneratorHost.CompileLibrary(attachment)) : GeneratorHost.Compile(contract, attachment);
        var file = GeneratorHost.GenerateValid(compilation)["IFiles.g.cs"].Replace("global::XenoAtom.JsonRpc.Generated.", "");

        Assert.Contains("private static readonly global::OwnedFdConverter s_converter1 = new();", file);
        Assert.Contains("s_requests = JsonRpcTypes.ForRequests(global::Json.Default, s_converter1);", file);
        Assert.Contains("s_answers = JsonRpcTypes.ForAnswers(global::Json.Default, s_converter1);", file);
        Assert.Contains("RequestOwnedFd = JsonRpcTypes.Attachment<global::OwnedFd>(s_converter1);", file);
        Assert.Contains("AnswerNullableOwnedFd = JsonRpcTypes.Attachment<global::OwnedFd?>(s_converter1!);", file);
        Assert.AreEqual(3, file.Split("MaxAttachments = 4").Length - 1);
    }
}
