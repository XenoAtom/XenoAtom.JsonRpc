// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Reflection;
using System.Text.Json;
using Microsoft.CodeAnalysis;

namespace XenoAtom.JsonRpc.Generators.Tests;

/// <summary>
/// The checks of types. They come from <c>RpcGeneratorTests</c> of NeoAstra, except that here each type is written and read in C#.
/// </summary>
[TestClass]
public sealed class TypeTests
{
    /// <summary>A contract with <c>Request</c> as parameter, and <c>Answer</c> as result.</summary>
    private static string Contract(string types) => $$"""
        [JsonRpcContract("documents", 1, Json = typeof(Json))]
        public interface IDocuments
        {
            Task<Answer> OpenAsync(Request request, CancellationToken cancellationToken);
        }
        {{types}}
        {{(types.Contains("class Answer") ? "" : "public sealed class Answer { public string Title { get; set; } = \"\"; }")}}
        {{(types.Contains("Request") ? "" : "public sealed class Request { public string Id { get; set; } = \"\"; }")}}
        {{GeneratorHost.ContextOptions}}
        [JsonSerializable(typeof(Request))]
        [JsonSerializable(typeof(Answer))]
        public sealed partial class Json : JsonSerializerContext;
        """;

    private static void ExpectValid(string types) => GeneratorHost.GenerateValid(GeneratorHost.Compile(Contract(types)));

    private static string ExpectError(string types) => GeneratorHost.ExpectErrors(Contract(types)).Single();

    [TestMethod]
    [DataRow("object")]
    [DataRow("dynamic")]
    [DataRow("nint")]
    [DataRow("UIntPtr")]
    [DataRow("char")]
    [DataRow("DateOnly")]
    [DataRow("Uri")]
    [DataRow("Int128")]
    [DataRow("Exception")]
    [DataRow("JsonElement")]
    [DataRow("System.Numerics.Vector3")]
    [DataRow("Action")]
    [DataRow("IDisposable")]
    [DataRow("CancellationToken")]
    [DataRow("Task")]
    [DataRow("(int A, int B)")]
    [DataRow("int[,]")]
    [DataRow("object[]")]
    [DataRow("ReadOnlyMemory<object>")]
    [DataRow("ReadOnlyMemory<char>")]
    [DataRow("ArraySegment<byte>")]
    [DataRow("List<object>")]
    [DataRow("HashSet<int>")]
    [DataRow("IList<int>")]
    [DataRow("KeyValuePair<string, int>")]
    [DataRow("Dictionary<int, string>")]
    [DataRow("IAsyncEnumerable<int>")]
    [DataRow("Page<int>")]
    [DataRow("Names")]
    [DataRow("INamed")]
    [DataRow("DoesNotExist")]
    public void TypesThatAreNotAllowed(string type)
    {
        const string types = "public sealed record Page<T>(T Value); public sealed class Names : List<string>; public interface INamed { string Name { get; } }";
        ExpectError($$"""public sealed class Request { public {{type}} {|JRPC005:Value|} { get; set; } = default!; } {{types}}""");
    }

    [TestMethod]
    public void TypeIsReportedAtTheParameterAndAtTheMethod()
    {
        GeneratorHost.ExpectErrors("""
            [JsonRpcContract("documents", 1)]
            public interface IDocuments
            {
                Task<object> {|JRPC005:GetAsync|}(object {|JRPC005:value|}, CancellationToken cancellationToken);
                Task<List<object>> {|JRPC005:ListAsync|}(object[] {|JRPC005:values|}, CancellationToken cancellationToken);
            }
            """);
    }

    [TestMethod]
    [DataRow("Memory<byte>")]
    [DataRow("Memory<string>?")]
    [DataRow("Span<int>")]
    [DataRow("ReadOnlySpan<byte>")]
    public void ReadOnlyMemoryInsteadOfOtherSlices(string type)
    {
        var message = GeneratorHost.ExpectErrors($$"""
            [JsonRpcContract("documents", 1)]
            public interface IDocuments { Task WriteAsync({{type}} {|JRPC005:value|}, CancellationToken cancellationToken); }
            """).Single();
        Assert.Contains("use ReadOnlyMemory<T>", message);
    }

    [TestMethod]
    public void OnlyReadOnlyMemoryOfBytesNeedsNoContext()
    {
        GeneratorHost.GenerateValid(GeneratorHost.Compile("""
            [JsonRpcContract("documents", 1)]
            public interface IDocuments
            {
                Task<ReadOnlyMemory<byte>> CopyAsync(ReadOnlyMemory<byte> value, ReadOnlyMemory<byte>? other = null, CancellationToken cancellationToken = default);
                IAsyncEnumerable<ReadOnlyMemory<byte>?> ReadAsync(CancellationToken cancellationToken);
            }
            """));
        var message = GeneratorHost.ExpectErrors("""
            [{|JRPC007:JsonRpcContract("documents", 1)|}]
            public interface IDocuments { Task<ReadOnlyMemory<int>?> CopyAsync(ReadOnlyMemory<ReadOnlyMemory<byte>> value, CancellationToken cancellationToken); }
            """).Single();
        Assert.Contains("[JsonSerializable(typeof(System.ReadOnlyMemory<int>))]", message);
        Assert.Contains("[JsonSerializable(typeof(System.ReadOnlyMemory<System.ReadOnlyMemory<byte>>))]", message);
    }

    [TestMethod]
    public void TypeOfAnotherAssemblyIsReportedAtTheMethod()
    {
        var library = GeneratorHost.CompileLibrary("public sealed class Request { public object Value { get; set; } = new(); }");
        GeneratorHost.ExpectErrors([library], $$"""
            [JsonRpcContract("documents", 1, Json = typeof(Json))]
            public interface IDocuments
            {
                Task CloseAsync(CancellationToken cancellationToken);
                Task {|JRPC005:OpenAsync|}(Request request, CancellationToken cancellationToken);
            }
            {{GeneratorHost.ContextOptions}}
            [JsonSerializable(typeof(Request))]
            public sealed partial class Json : JsonSerializerContext;
            """);
    }

    [TestMethod]
    public void AllowedMembers()
    {
        ExpectValid("""
            public class RequestBase { public string BaseName { get; set; } = ""; public virtual int Size { get; set; } }
            public sealed class Request : RequestBase
            {
                public bool Flag { get; set; } public byte Byte { get; set; } public sbyte SByte { get; set; } public short Short { get; set; } public ushort UShort { get; set; }
                public int Int { get; set; } public uint UInt { get; set; } public long Large { get; set; } public ulong ULarge { get; set; } public long? OptionalLarge { get; set; }
                public float Float { get; set; } public double Double { get; set; } public decimal Decimal { get; set; } public string Text { get; set; } = "";
                public Guid Id { get; set; } public DateTime Time { get; set; } public DateTimeOffset Offset { get; set; } public TimeSpan Duration { get; set; }
                public int? Optional { get; set; } public byte[] Bytes { get; set; } = []; public DayOfWeek Day { get; set; }
                public ReadOnlyMemory<byte> Slice { get; set; } public ReadOnlyMemory<byte>? OptionalSlice { get; set; } public ReadOnlyMemory<Nested?> Slices { get; set; }
                [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ReadOnlyMemory<Kind?>? OmittedSlice { get; set; } public List<ReadOnlyMemory<byte>> Parts { get; set; } = [];
                public List<string> Items { get; set; } = []; public Dictionary<string, int> Values { get; set; } = []; public Kind Kind { get; set; } public Nested? Nested { get; init; }
                [JsonIgnore] public object? Ignored { get; set; }
                [JsonIgnore(Condition = JsonIgnoreCondition.Always)] public int Computed => 5;
                [JsonIgnore(Condition = JsonIgnoreCondition.Never)] public int Never { get; set; }
                [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Omitted { get; set; }
                [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? OmittedNumber { get; set; }
                [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int OmittedDefault { get; set; }
                [JsonConverter(typeof(JsonStringEnumConverter<Kind>))] public Kind Converted { get; set; }
                [JsonConverter(typeof(JsonStringEnumConverter<Kind>))] public Kind? ConvertedOptional { get; set; }
                public override int Size { get; set; }
                public static object Static { get; } = "";
                internal object? Internal { get; set; }
                public int Field;
            }
            public enum Kind { First, [JsonStringEnumMemberName("2nd")] Second }
            public sealed record Nested(int X, int Y = 5) { public string? Text { get; set; } }
            """);
    }

    [TestMethod]
    [DataRow("public sealed class {|JRPC005:Request|} { public string Id { get; } private Request(string id) { Id = id; } }", "public constructor")]
    [DataRow("public sealed class {|JRPC005:Request|} { public string Id { get; } public Request(string id) { Id = id; } public Request(string id, int other) { Id = id; } }", "public constructor")]
    [DataRow("public sealed class {|JRPC005:Request|} { public string Id { get; } [JsonConstructor] internal Request(string id) { Id = id; } }", "[JsonConstructor]")]
    [DataRow("public sealed class Request { public Request() { } public required string {|JRPC005:Id|} { get; private set; } }", "no public setter")]
    [DataRow("public sealed class Request { public string {|JRPC005:Id|} { get; private set; } = \"\"; }", "no public setter")]
    [DataRow("public sealed class Request { public string {|JRPC005:Id|} { get; } = \"\"; }", "no public setter")]
    [DataRow("public sealed class Request { public int Id { get; set; } public int {|JRPC005:Next|} => Id + 1; }", "no public setter")]
    [DataRow("public sealed class Request { private string _id = \"\"; public string {|JRPC005:Id|} { set => _id = value; } }", "public getter")]
    [DataRow("public sealed class Request { public Request(string {|JRPC005:other|}) { } }", "same name and type")]
    [DataRow("public sealed class Request { public string Id { get; } public Request(int {|JRPC005:id|}) { Id = id.ToString(); } }", "same name and type")]
    [DataRow("public sealed class Request { public string Id { get; set; } = \"\"; public string {|JRPC005:this|}[int index] => Id; }", "indexer")]
    [DataRow("public sealed class Request { [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int {|JRPC005:Id|} { get; set; } }", "WhenWritingNull")]
    [DataRow("public sealed class Request { [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ReadOnlyMemory<byte> {|JRPC005:Id|} { get; set; } }", "WhenWritingNull")]
    [DataRow("public sealed class Request { [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public required string? {|JRPC005:Id|} { get; set; } }", "required")]
    [DataRow("public sealed class Request { [JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int {|JRPC005:Id|} { get; set; } }", "required")]
    [DataRow("public sealed record Request([property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? {|JRPC005:Id|});", "required")]
    [DataRow("public sealed class Request { [JsonIgnore(Condition = JsonIgnoreCondition.WhenWriting)] public int {|JRPC005:Id|} { get; set; } }", "gets lost")]
    [DataRow("public sealed class Request { [JsonIgnore(Condition = JsonIgnoreCondition.WhenReading)] public int {|JRPC005:Id|} { get; set; } }", "gets lost")]
    [DataRow("public class RequestBase { public string Id { get; set; } = \"\"; } public sealed class Request : RequestBase { public new string {|JRPC005:Id|} { get; set; } = \"\"; }", "hides")]
    [DataRow("public sealed class Request { [JsonInclude] public int {|JRPC005:Id|}; }", "field")]
    [DataRow("public class RequestBase { [JsonInclude] public int {|JRPC005:Id|}; } public sealed class Request : RequestBase;", "field")]
    [DataRow("public sealed class Request { [JsonInclude] internal int {|JRPC005:Id|} { get; set; } }", "[JsonInclude]")]
    [DataRow("public sealed class Request { [JsonExtensionData] public Dictionary<string, int> {|JRPC005:Other|} { get; set; } = []; }", "[JsonExtensionData]")]
    [DataRow("public sealed class Request { [JsonConverter(typeof(JsonNumberEnumConverter<Kind>))] public Kind {|JRPC005:Id|} { get; set; } } public enum Kind { One }", "[JsonConverter]")]
    [DataRow("public sealed class Request { public Kind Id { get; set; } } [JsonConverter(typeof(JsonNumberEnumConverter<Kind>))] public enum {|JRPC005:Kind|} { One }", "[JsonConverter]")]
    [DataRow("public sealed class Request { [JsonNumberHandling(JsonNumberHandling.WriteAsString)] public int {|JRPC005:Id|} { get; set; } }", "[JsonNumberHandling]")]
    [DataRow("public sealed class Request { public Kind Id { get; set; } } [TextEnum] public enum {|JRPC005:Kind|} { One } public sealed class TextEnumAttribute() : JsonConverterAttribute(typeof(JsonStringEnumConverter));", "[TextEnum]")]
    [DataRow("[JsonNamingPolicy(JsonKnownNamingPolicy.SnakeCaseLower)] public class {|JRPC005:RequestBase|} { public int LineCount { get; set; } } public sealed class Request : RequestBase;", "[JsonNamingPolicy]")]
    [DataRow("[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public sealed record {|JRPC005:Request|}(string? Text);", "[JsonIgnore]")]
    [DataRow("public sealed class Request { public Request? {|JRPC005:Next|} { get; set; } }", "contains itself")]
    [DataRow("public sealed class Request { public ReadOnlyMemory<Request> {|JRPC005:Next|} { get; set; } }", "contains itself")]
    [DataRow("public sealed class Request { public List<Node> Nodes { get; set; } = []; } public sealed class Node { public List<Request> {|JRPC005:Requests|} { get; set; } = []; }", "contains itself")]
    [DataRow("public class RequestBase { public Nested Nested { get; set; } = new(); } public sealed class Request : RequestBase; public sealed class Nested { public string {|JRPC005:Value|} { get; } = \"\"; }", "'Value' has no public setter")]
    [DataRow("public sealed class Request { public string Name { get; set; } = \"\"; [JsonPropertyName(\"name\")] public string {|JRPC006:Other|} { get; set; } = \"\"; }", "'name'")]
    [DataRow("public sealed class Request { public string URL { get; set; } = \"\"; public string {|JRPC006:Url|} { get; set; } = \"\"; }", "'url'")]
    [DataRow("public sealed class Request { public Kind Id { get; set; } } public enum Kind { One, [JsonStringEnumMemberName(\"One\")] {|JRPC006:Two|} }", "'One'")]
    [DataRow("public sealed class Request { public Kind Id { get; set; } } public enum Kind { [JsonStringEnumMemberName(\"a, b\")] {|JRPC005:One|} }", "'a, b'")]
    [DataRow("public sealed class Request { public Kind Id { get; set; } } public enum Kind { [JsonStringEnumMemberName(\" a\")] {|JRPC005:One|} }", "white space")]
    [DataRow("public sealed class Request { public Kind Id { get; set; } } [Flags] public enum Kind { [JsonStringEnumMemberName(\"\")] {|JRPC005:One|} }", "empty")]
    [DataRow("public sealed record Request(Kind {|JRPC005:Id|} = (Kind)2); public enum Kind { Zero, One }", "default value of 'Id'")]
    public void MembersThatAreNotAllowed(string types, string expected)
    {
        Assert.Contains(expected, ExpectError(types));
    }

    [TestMethod]
    public void AnswerIsReadInCSharpToo()
    {
        // In NeoAstra a result needs only getters, because its client is TypeScript
        Assert.Contains("no public setter", ExpectError("public sealed class Answer { public string {|JRPC005:Title|} { get; } = \"read-only\"; }"));
    }

    [TestMethod]
    public void ConstructorThatSetsRequiredMembers()
    {
        ExpectValid("""
            public sealed class Request
            {
                [System.Diagnostics.CodeAnalysis.SetsRequiredMembers] public Request() { }
                [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public required string? Id { get; set; }
            }
            """);
    }

    /// <summary>What the compiler makes of <c>public union Pet(Cat, Dog);</c>. These tests use a compiler without unions.</summary>
    [TestMethod]
    [DataRow("[System.Runtime.CompilerServices.Union] public struct Pet : System.Runtime.CompilerServices.IUnion { public Pet(Cat value) { Value = value; } public Pet(Dog value) { Value = value; } public object? Value { get; } }")]
    [DataRow("[System.Runtime.CompilerServices.Union] public class Pet { public Pet(Cat value) { Value = value; } public Pet(Dog value) { Value = value; } public object? Value { get; } }")]
    public void Unions(string union)
    {
        var types = " public sealed record Cat(string Name); public sealed record Dog(string Name, int Age); " + union;

        Assert.Contains("a union is not possible, use an abstract record with a [JsonDerivedType]", ExpectError("public sealed class Request { public Pet {|JRPC005:Pet|} { get; set; } = default!; }" + types));
        Assert.Contains("a union is not possible", ExpectError("public sealed class Request { public Pet? {|JRPC005:Pet|} { get; set; } }" + types));
    }

    [TestMethod]
    [DataRow("public int Size { get; init; } = 5;", true)]
    [DataRow("public string? Text { get; init; } = \"a\";", true)]
    [DataRow("public int[] Items { get; init; } = [];", true)]
    [DataRow("public string Text { get; init; } = null!;", false)]
    [DataRow("public string Text { get; init; } = default!;", false)]
    [DataRow("public int Size { get; init; }", false)]
    [DataRow("public int Size { get; set; } = 5;", false)]
    [DataRow("public required int Size { get; init; } = 5;", false)]
    [DataRow("[JsonRequired] public int Size { get; init; } = 5;", false)]
    public void InitialValueOfAnInitProperty(string property, bool isError)
    {
        // From .NET 11 on, System.Text.Json keeps the initial value
        var source = Contract($$"""public sealed class Request { {{property}} }""");
        GeneratorHost.GenerateValid(GeneratorHost.Compile(source));

        var diagnostics = GetErrorsWithOldJson(source);

        CollectionAssert.AreEqual(isError ? new[] { "JRPC005" } : [], diagnostics.Select(static diagnostic => diagnostic.Id).ToArray(), string.Join("\n", diagnostics));
        if (isError) Assert.Contains("use set, or a constructor parameter with a default value", diagnostics[0].GetMessage());
    }

    [TestMethod]
    public void InitialValueOfAConstructorParameter()
    {
        var source = Contract("public sealed record Request(int Size = 5) { public int Size { get; init; } = Size; }");

        Assert.IsEmpty(GetErrorsWithOldJson(source));
    }

    private static Diagnostic[] GetErrorsWithOldJson(string source) =>
        [.. GeneratorHost.CreateDriver().RunGenerators(GeneratorHost.CompileWithOldJson(source)).GetRunResult().Diagnostics.Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning)];

    [TestMethod]
    [DataRow("[JsonDerivedType(typeof(Text), \"text\")] public class {|JRPC005:Part|}; public sealed class Text : Part;", "must be abstract")]
    [DataRow("[JsonDerivedType(typeof(Text))] public abstract class {|JRPC005:Part|}; public sealed class Text : Part;", "text or the number")]
    [DataRow("[JsonDerivedType(typeof(Text), \"a\"), JsonDerivedType(typeof(Image), \"a\")] public abstract class {|JRPC005:Part|}; public sealed class Text : Part; public sealed class Image : Part;", "also has the value \"a\"")]
    [DataRow("[JsonDerivedType(typeof(Text), \"text\")] public abstract class {|JRPC005:Part|}; public sealed class Text;", "does not derive")]
    [DataRow("[JsonPolymorphic] public abstract class {|JRPC005:Part|};", "[JsonDerivedType]")]
    [DataRow("[JsonPolymorphic(IgnoreUnrecognizedTypeDiscriminators = true), JsonDerivedType(typeof(Text), 1)] public abstract class {|JRPC005:Part|}; public sealed class Text : Part;", "[JsonPolymorphic] changes the JSON")]
    [DataRow("public abstract class {|JRPC005:Part|};", "[JsonDerivedType]")]
    [DataRow("[JsonPolymorphic(TypeDiscriminatorPropertyName = \"kind\"), JsonDerivedType(typeof(Text), 1)] public interface Part; public sealed class Text : Part { public int {|JRPC006:Kind|} { get; set; } }", "'kind'")]
    [DataRow("[JsonDerivedType(typeof(Text), 1)] public interface Part; public sealed class Text : Part { public object {|JRPC005:Value|} { get; set; } = 1; }", "object")]
    [DataRow("[JsonDerivedType(typeof(Text), 1)] public interface Part; public sealed class Text : Part { public Part? {|JRPC005:Value|} { get; set; } }", "contains itself")]
    public void DerivedTypes(string types, string expected)
    {
        Assert.Contains(expected, ExpectError("public sealed class Request { public Part? Part { get; set; } } " + types));
    }

    [TestMethod]
    [DataRow("[JsonDerivedType(typeof(Text), 1)] public abstract class {|JRPC005:Part|}; [JsonDerivedType(typeof(Leaf), 2)] public abstract class Text : Part; public sealed class Leaf : Text;", "cannot be abstract")]
    [DataRow("[JsonDerivedType(typeof(Text), 1), JsonDerivedType(typeof(Text), 2)] public abstract class {|JRPC005:Part|}; public sealed class Text : Part;", "more than once")]
    public void DerivedTypesMustBeUsableByTheSerializer(string types, string expected)
    {
        // Confirm that these declarations compile but fail when System.Text.Json first uses them.
        var compilation = GeneratorHost.Compile(types.Replace("{|JRPC005:Part|}", "Part"));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Assert.IsTrue(result.Success, string.Join("\n", result.Diagnostics));
        var part = Assembly.Load(stream.ToArray()).GetType("Part", throwOnError: true)!;
        Assert.ThrowsExactly<InvalidOperationException>(() => JsonSerializer.Serialize((object?)null, part));

        Assert.Contains(expected, ExpectError("public sealed class Request { public Part? Part { get; set; } } " + types));
    }

    [TestMethod]
    public void EveryElementOfReadOnlyMemoryCompiles()
    {
        string[] elements =
        [
            "bool", "byte", "sbyte", "short", "ushort", "int", "uint", "long", "ulong",
            "float", "double", "decimal", "string", "string?", "Guid", "DateTime", "DateTimeOffset", "TimeSpan",
            "int?", "DayOfWeek", "DayOfWeek?", "Point", "Point?", "Item", "Item?", "Shape", "Shape?",
            "int[]", "byte[]", "List<string?>", "IReadOnlyList<int>", "IEnumerable<int?>",
            "Dictionary<string, int?>", "IReadOnlyDictionary<string, string?>", "ReadOnlyMemory<int>", "ReadOnlyMemory<int>?",
        ];
        var types = elements.Select(static type => $"ReadOnlyMemory<{type}>").ToArray();
        var methods = types.SelectMany(static type => new[] { type, type + "?" }).Select(static (type, i) => $"""
            Task<{type}> Call{i}Async({type} value = default, CancellationToken cancellationToken = default);
            ValueTask<{type}> Value{i}Async({type} value, CancellationToken cancellationToken);
            IAsyncEnumerable<{type}> Stream{i}Async({type} value, CancellationToken cancellationToken);
            """);
        GeneratorHost.GenerateValid(GeneratorHost.Compile($$"""
            [JsonRpcContract("test.memory-elements", 1, Json = typeof(Json))]
            public interface IElements
            {
                {{string.Join("\n", methods)}}
            }
            public readonly record struct Point(int X);
            public sealed record Item(string? Name);
            [JsonDerivedType(typeof(Circle), "circle")] public abstract record Shape;
            public sealed record Circle(double Radius) : Shape;
            {{GeneratorHost.ContextOptions}}
            {{string.Join("\n", types.Select(static type => type.Replace("string?", "string").Replace("Item?", "Item").Replace("Shape?", "Shape")).Distinct().Select(static type => $"[JsonSerializable(typeof({type}))]"))}}
            public sealed partial class Json : JsonSerializerContext;
            """));
    }

    [TestMethod]
    public void ReadOnlyMemoryCompilesWhereTypesHideNames()
    {
        GeneratorHost.GenerateValid(GeneratorHost.Compile("""
            namespace Shadows
            {
                public sealed class System;
                public sealed class JsonRpcTypes;
                public sealed class Client;
                public sealed class ReadOnlyMemory;
                public static class Types
                {
                    public sealed record Item(string? Name);
                    public readonly record struct Label(string? Text)
                    {
                        public static implicit operator Label(string? text) => new(text);
                    }
                }
                [global::XenoAtom.JsonRpc.JsonRpcContract("test.shadows", 1, Json = typeof(Json))]
                public interface IReview
                {
                    global::System.Threading.Tasks.Task<global::System.ReadOnlyMemory<Types.Item?>?> ItemsAsync(
                        global::System.ReadOnlyMemory<Types.Label?> value = default,
                        global::System.ReadOnlyMemory<global::System.ReadOnlyMemory<int>?>? nested = null,
                        global::System.Threading.CancellationToken cancellationToken = default);
                }
                [global::System.Text.Json.Serialization.JsonSourceGenerationOptions(
                    PropertyNamingPolicy = global::System.Text.Json.Serialization.JsonKnownNamingPolicy.CamelCase)]
                [global::System.Text.Json.Serialization.JsonSerializable(typeof(global::System.ReadOnlyMemory<Types.Item>))]
                [global::System.Text.Json.Serialization.JsonSerializable(typeof(global::System.ReadOnlyMemory<Types.Label?>))]
                [global::System.Text.Json.Serialization.JsonSerializable(typeof(global::System.ReadOnlyMemory<global::System.ReadOnlyMemory<int>?>))]
                public sealed partial class Json : global::System.Text.Json.Serialization.JsonSerializerContext;
            }
            """));
    }
}
