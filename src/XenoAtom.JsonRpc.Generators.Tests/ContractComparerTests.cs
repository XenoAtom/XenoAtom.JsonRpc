// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Reflection;
using System.Text.Json;
using XenoAtom.JsonRpc.Build;

namespace XenoAtom.JsonRpc.Generators.Tests;

/// <summary>
/// The comparison of a contract with its published description. Each row of the table in <see cref="ContractComparer"/> has a test.
/// </summary>
[TestClass]
public sealed class ContractComparerTests
{
    private const string Source = $$"""
        [assembly: JsonRpcAttachment(typeof(Fd), typeof(FdConverter)), JsonRpcAttachment(typeof(OtherFd), typeof(OtherFdConverter))]

        [JsonRpcContract("test", 1, Minor = 2, MaxAttachments = 2, Json = typeof(Json))]
        public interface ITest
        {
            Task<Answer> GetAsync(Request request, Both both, CancellationToken cancellationToken);
            [Idempotent, Deadline(5), JsonRpcPermission("send")] Task SendAsync(int first, string? second, int third = 3, CancellationToken cancellationToken = default);
            [OneWay] Task NotifyAsync(List<int> values, CancellationToken cancellationToken);
            IAsyncEnumerable<Dictionary<string, Color?>> WatchAsync(CancellationToken cancellationToken);
            Task PaintAsync(Color color, Rights rights, Part part, Fd file, CancellationToken cancellationToken);
            Task<Shape> ShapeAsync(CancellationToken cancellationToken);
            Task<Rights> RightsAsync(CancellationToken cancellationToken);
            [JsonRpcPermission("free")] Task FreeAsync(CancellationToken cancellationToken);
            Task OpenAsync(CancellationToken cancellationToken);
        }

        public sealed class Request { public required string Name { get; set; } public int Size { get; set; } public string? Note { get; set; } }
        public sealed class Answer { public required string Text { get; set; } public int Count { get; set; } public string? Remark { get; set; } [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Hint { get; set; } }
        public sealed record Both(int Value, int Other = 1);
        public enum Color { Red, Green, Blue }
        [Flags] public enum Rights { None = 0, Read = 1, Write = 2 }
        [JsonDerivedType(typeof(Text), "text"), JsonDerivedType(typeof(Image), "image")] public abstract record Part(int Id);
        public sealed record Text(int Id, string Value) : Part(Id);
        public sealed record Image(int Id) : Part(Id);
        [JsonDerivedType(typeof(Circle), "circle"), JsonDerivedType(typeof(Square), "square")] public abstract record Shape;
        public sealed record Circle(double Radius) : Shape;
        public sealed record Square(double Side) : Shape;
        public sealed class Fd : IDisposable { public void Dispose() { } }
        public sealed class FdConverter : JsonConverter<Fd> { public override Fd? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => null; public override void Write(Utf8JsonWriter writer, Fd value, JsonSerializerOptions options) { } }
        public sealed class OtherFd : IDisposable { public void Dispose() { } }
        public sealed class OtherFdConverter : JsonConverter<OtherFd> { public override OtherFd? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => null; public override void Write(Utf8JsonWriter writer, OtherFd value, JsonSerializerOptions options) { } }
        public sealed class TextPermissionAttribute(string name, string text) : JsonRpcPermissionAttribute(name) { public string Text { get; } = text; }

        {{GeneratorHost.ContextOptions}}
        [JsonSerializable(typeof(Request)), JsonSerializable(typeof(Answer)), JsonSerializable(typeof(Both)), JsonSerializable(typeof(Color)), JsonSerializable(typeof(Rights)), JsonSerializable(typeof(Part)), JsonSerializable(typeof(Shape))]
        [JsonSerializable(typeof(List<int>)), JsonSerializable(typeof(List<long>)), JsonSerializable(typeof(Dictionary<string, Color?>)), JsonSerializable(typeof(Dictionary<string, Color>)), JsonSerializable(typeof(Dictionary<string, int>))]
        public sealed partial class Json : JsonSerializerContext;
        """;

    private static readonly Lazy<string> s_published = new(static () => OpenRpcTests.Describe(Source).Json);

    private static string Describe(string text, string replacement)
    {
        Assert.Contains(text, Source);
        return OpenRpcTests.Describe(Source.Replace(text, replacement)).Json;
    }

    private static string[] Compare(string oldContract, string newContract)
    {
        using var oldDocument = JsonDocument.Parse(oldContract);
        using var newDocument = JsonDocument.Parse(newContract);
        return [.. ContractComparer.Compare(oldDocument.RootElement, newDocument.RootElement).Select(static change => (change.IsBreaking ? "breaking: " : "compatible: ") + change.Text)];
    }

    [TestMethod]
    // Methods
    [DataRow("Task OpenAsync(CancellationToken cancellationToken);", "", "breaking: the method 'test/open' is gone")]
    [DataRow("OpenAsync", "CloseAsync", "breaking: the method 'test/open' is gone", "compatible: the method 'test/close' is new")]
    [DataRow("Task OpenAsync", "Task NewAsync(CancellationToken cancellationToken); Task OpenAsync", "compatible: the method 'test/new' is new")]
    [DataRow("[OneWay] ", "", "breaking: the method 'test/notify' is a call and was a notification")]
    [DataRow("Task OpenAsync", "[OneWay] Task OpenAsync", "breaking: the method 'test/open' is a notification and was a call")]
    [DataRow("Task<Rights> RightsAsync", "IAsyncEnumerable<Rights> RightsAsync", "breaking: the method 'test/rights' is a stream and was a call")]
    [DataRow("[Idempotent, ", "[", "breaking: the method 'test/send' lost its [Idempotent]")]
    [DataRow("Task OpenAsync", "[Idempotent] Task OpenAsync", "compatible: the method 'test/open' has its [Idempotent]")]
    [DataRow("Deadline(5)", "Deadline(6)", "compatible: the method 'test/send' has another deadline")]
    [DataRow("Deadline(5), ", "", "compatible: the method 'test/send' has another deadline")]
    [DataRow("Task OpenAsync", "[Deadline(1)] Task OpenAsync", "compatible: the method 'test/open' has another deadline")]
    [DataRow("Task OpenAsync", "[JsonRpcPermission(\"open\")] Task OpenAsync", "breaking: the method 'test/open' needs the permission 'test/open', which its callers do not have")]
    [DataRow("JsonRpcPermission(\"send\")", "JsonRpcPermission(\"write\")", "breaking: the method 'test/send' needs the permission 'test/write' and not 'test/send', which its callers do not have")]
    [DataRow("[JsonRpcPermission(\"free\")] ", "", "compatible: the method 'test/free' needs no permission any more")]
    [DataRow("JsonRpcPermission(\"free\")", "TextPermission(\"free\", \"Free\")", "compatible: the permission of the method 'test/free' has other arguments")]
    [DataRow("MaxAttachments = 2", "MaxAttachments = 1", "breaking: MaxAttachments is 1 and was 2")]
    [DataRow("MaxAttachments = 2", "MaxAttachments = 3", "compatible: MaxAttachments is 3 and was 2")]
    // Parameters
    [DataRow("string? second, ", "", "breaking: the parameter 'second' of 'test/send' is gone")]
    [DataRow("int first", "int one", "breaking: the parameter 'first' of 'test/send' is gone", "breaking: the parameter 'one' of 'test/send' is new and has no default value")]
    [DataRow("int first, string? second", "string? second, int first", "breaking: the parameter 'first' of 'test/send' is at another position, but a client can send the parameters without their names")]
    [DataRow("int third = 3", "int third = 3, int fourth = 4", "compatible: the parameter 'fourth' of 'test/send' is new")]
    [DataRow("int third = 3", "int fourth = 4, int third = 3", "breaking: the parameter 'third' of 'test/send' is at another position, but a client can send the parameters without their names", "compatible: the parameter 'fourth' of 'test/send' is new")]
    [DataRow("List<int> values", "List<int> values, int count", "breaking: the parameter 'count' of 'test/notify' is new and has no default value")]
    [DataRow("string? second", "string? second = null", "compatible: the parameter 'second' of 'test/send' has a default value")]
    [DataRow("int third = 3", "int third", "breaking: the parameter 'third' of 'test/send' lost its default value")]
    [DataRow("int third = 3", "int third = 4", "compatible: the parameter 'third' of 'test/send' has another default value")]
    // Types
    [DataRow("int first", "short first", "breaking: the parameter 'first' of 'test/send' has the type 'integer, minimum -32768, maximum 32767' and had 'integer, minimum -2147483648, maximum 2147483647'")]
    [DataRow("int first", "long first", "breaking: the parameter 'first' of 'test/send' has the type 'integer, format int64' and had 'integer, minimum -2147483648, maximum 2147483647'")]
    [DataRow("int first", "Color first", "breaking: the parameter 'first' of 'test/send' has the type 'Color' and had 'integer, minimum -2147483648, maximum 2147483647'")]
    [DataRow("List<int> values", "List<long> values", "breaking: the parameter 'values' of 'test/notify' (its values) has the type 'integer, format int64' and had 'integer, minimum -2147483648, maximum 2147483647'")]
    [DataRow("List<int> values", "Dictionary<string, int> values", "breaking: the parameter 'values' of 'test/notify' has the type 'object' and had 'array'")]
    [DataRow("Task<Rights> RightsAsync", "Task RightsAsync", "breaking: the result of 'test/rights' has the type 'null' and had 'Rights'")]
    [DataRow("Task<Rights> RightsAsync", "Task<Color> RightsAsync", "breaking: the type 'Color' is an enum and was an enum with [Flags]")]
    [DataRow("int first", "int? first", "compatible: the parameter 'first' of 'test/send' can be null and could not")]
    [DataRow("string? second", "string second", "breaking: the parameter 'second' of 'test/send' cannot be null and could")]
    [DataRow("Task<Answer> GetAsync", "Task<Answer?> GetAsync", "breaking: the result of 'test/get' can be null and could not")]
    [DataRow("IAsyncEnumerable<Dictionary<string, Color?>>", "IAsyncEnumerable<Dictionary<string, Color>>", "compatible: the result of 'test/watch' (its values) cannot be null and could")]
    // Members
    [DataRow("public string? Note { get; set; }", "", "breaking: the member 'note' of 'Request' is gone")]
    [DataRow("public string? Remark { get; set; }", "", "breaking: the member 'remark' of 'Answer' is gone")]
    [DataRow("string? Note", "string? Comment", "breaking: the member 'note' of 'Request' is gone", "compatible: the member 'comment' of 'Request' is new")]
    [DataRow("public string? Note", "public int New { get; set; } public string? Note", "compatible: the member 'new' of 'Request' is new")]
    [DataRow("public string? Note", "public required int New { get; set; } public string? Note", "breaking: the member 'new' of 'Request' is new and required in a request")]
    [DataRow("public string? Remark", "public required int New { get; set; } public string? Remark", "compatible: the member 'new' of 'Answer' is new")]
    [DataRow("public string? Note", "public required string? Note", "breaking: the member 'note' of 'Request' is required in a request and was optional")]
    [DataRow("public required string Name { get; set; }", "public string Name { get; set; } = \"\";", "compatible: the member 'name' of 'Request' is optional in a request and was required")]
    [DataRow("public string? Remark", "[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Remark", "breaking: the member 'remark' of 'Answer' can be missing in an answer and was always there")]
    [DataRow("[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ", "", "compatible: the member 'hint' of 'Answer' is always there in an answer")]
    [DataRow("int Other = 1", "int Other = 2", "compatible: the member 'other' of 'Both' has another default value")]
    [DataRow("public int Size", "public int? Size", "compatible: the member 'size' of 'Request' can be null and could not")]
    [DataRow("public int Count", "public int? Count", "breaking: the member 'count' of 'Answer' can be null and could not")]
    [DataRow("public string? Remark", "public required string Remark", "compatible: the member 'remark' of 'Answer' cannot be null and could")]
    [DataRow("public int Count", "public float Count", "breaking: the member 'count' of 'Answer' has the type 'number, format float' and had 'integer, minimum -2147483648, maximum 2147483647'")]
    // Values and derived types: Color is in both directions, Part only in a request, Shape only in an answer
    [DataRow("{ Red, Green, Blue }", "{ Red, Green, Blue, White }", "compatible: the value 'White' of 'Color' is new", "breaking: the value 'White' of 'Color' is new, and an answer can contain it, which an older client cannot read")]
    [DataRow("{ Red, Green, Blue }", "{ Red, Green }", "compatible: the value 'Blue' of 'Color' is gone", "breaking: the value 'Blue' of 'Color' is gone, and a request can contain it")]
    [DataRow("Write = 2 }", "Write = 2, Run = 4 }", "compatible: the value 'Run' of 'Rights' is new", "breaking: the value 'Run' of 'Rights' is new, and an answer can contain it, which an older client cannot read")]
    [DataRow("[Flags] ", "", "breaking: the type 'Rights' is an enum and was an enum with [Flags]")]
    [DataRow(", JsonDerivedType(typeof(Image), \"image\")", "", "breaking: the derived type 'image' of 'Part' is gone, and a request can contain it")]
    [DataRow("JsonDerivedType(typeof(Image), \"image\")", "JsonDerivedType(typeof(Image), \"image\"), JsonDerivedType(typeof(Image2), \"image2\")", "compatible: the derived type 'image2' of 'Part' is new")]
    [DataRow(", JsonDerivedType(typeof(Square), \"square\")", "", "compatible: the derived type 'square' of 'Shape' is gone")]
    [DataRow("JsonDerivedType(typeof(Square), \"square\")", "JsonDerivedType(typeof(Square), \"square\"), JsonDerivedType(typeof(Square2), \"square2\")", "breaking: the derived type 'square2' of 'Shape' is new, and an answer can contain it, which an older client cannot read")]
    [DataRow("[JsonDerivedType(typeof(Circle)", "[JsonPolymorphic(TypeDiscriminatorPropertyName = \"kind\"), JsonDerivedType(typeof(Circle)", "breaking: the discriminator of 'Shape' is 'kind' and was '$type'")]
    [DataRow("Text(int Id, string Value)", "Text(int Id, string Value, int Length)", "breaking: the member 'length' of 'Text' is new and required in a request")]
    [DataRow("Circle(double Radius)", "Circle(double Radius, int Color)", "compatible: the member 'color' of 'Circle' is new")]
    // Names
    [DataRow("Answer", "Result", "compatible: the type 'Answer' is 'Result' now")]
    [DataRow("Circle", "Round", "compatible: the type 'Circle' is 'Round' now")]
    [DataRow("Fd file", "OtherFd file", "breaking: the type 'Fd' is 'OtherFd' now")]
    public void Changes(string text, string replacement, params string[] expected)
    {
        const string more = "public sealed record Image2(int Id) : Part(Id); public sealed record Square2(double Side) : Shape;\n";
        var contract = OpenRpcTests.Describe(Source.Replace(text, replacement), more).Json;
        Assert.Contains(text, Source);

        CollectionAssert.AreEquivalent(expected, Compare(s_published.Value, contract), string.Join("\n", Compare(s_published.Value, contract)));
    }

    [TestMethod]
    [DataRow("public sealed class Request", "/// <summary>Documentation.</summary>\npublic sealed class Request")]
    [DataRow("Task OpenAsync", "/// <summary>Documentation.</summary>\nTask OpenAsync")]
    [DataRow("{ Red, Green, Blue }", "{ Blue, /** <summary>Documentation.</summary> */ Red, Green }")]
    [DataRow("public required string Name { get; set; } public int Size { get; set; }", "public int Size { get; set; } /** <summary>Documentation.</summary> */ public required string Name { get; set; }")]
    [DataRow("Minor = 2", "Minor = 3")]
    [DataRow("string? second", "string? @second")]
    public void NoChanges(string text, string replacement)
    {
        CollectionAssert.AreEqual(Array.Empty<string>(), Compare(s_published.Value, Describe(text, replacement)));
    }

    /// <summary>A type of an answer that a new method also uses in a request gets a weaker schema, but its answers are the same.</summary>
    [TestMethod]
    public void NewUseOfATypeInTheOtherDirection()
    {
        CollectionAssert.AreEqual(new[] { "compatible: the method 'test/new' is new" }, Compare(s_published.Value, Describe("Task OpenAsync", "Task<Request> NewAsync(Answer answer, CancellationToken cancellationToken); Task OpenAsync")));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SharedMemberNullabilityIsBreakingInEitherDirection(bool answerFirst)
    {
        var source = answerFirst
            ? Source.Replace("Task<Answer> GetAsync", "Task<Both> ReadAsync(CancellationToken cancellationToken); Task<Answer> GetAsync")
            : Source.Replace("Task<Answer> GetAsync", "Task<Both> GetAsync");
        var required = OpenRpcTests.Describe(source).Json;
        var nullable = OpenRpcTests.Describe(source.Replace("Both(int Value", "Both(int? Value")).Json;

        CollectionAssert.AreEqual(
            new[] { "breaking: the member 'value' of 'Both' can be null and could not" },
            Compare(required, nullable));
        CollectionAssert.AreEqual(
            new[] { "breaking: the member 'value' of 'Both' cannot be null and could" },
            Compare(nullable, required));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void FlagsNumericZeroCompatibilityDependsOnDirection(bool isAnswer)
    {
        var source = isAnswer ? Source.Replace("Rights rights, ", "") : Source.Replace("Task<Rights> RightsAsync(CancellationToken cancellationToken);", "");
        var namedZero = OpenRpcTests.Describe(source).Json;
        var numericZero = OpenRpcTests.Describe(source.Replace("None = 0", "None = 4")).Json;

        CollectionAssert.AreEqual(
            new[] { $"{(isAnswer ? "breaking" : "compatible")}: the enum 'Rights' can contain the number 0 and could not" },
            Compare(namedZero, numericZero));
        CollectionAssert.AreEqual(
            new[] { $"{(isAnswer ? "compatible" : "breaking")}: the enum 'Rights' cannot contain the number 0 and could" },
            Compare(numericZero, namedZero));
    }

    [TestMethod]
    [DataRow("Task<Fd[]>", true)]
    [DataRow("IAsyncEnumerable<Fd[]>", true)]
    [DataRow("Task<Answer>", true)]
    [DataRow("Task<Shape>", true)]
    [DataRow("IAsyncEnumerable<Fd>", true)]
    [DataRow("Task<Three>", true)]
    [DataRow("Task", false)]
    [DataRow("Task<Fd>", false)]
    [DataRow("Task<Two>", false)]
    public void HigherMaximumBreaksWhenAnAnswerCanHaveMoreAttachments(string result, bool isBreaking)
    {
        var source = Source.Replace("Task OpenAsync", result + " OpenAsync") + """
            public sealed record Two(Fd First, Fd? Second);
            public sealed record Three(Two First, Two Second);
            """;
        if (result == "Task<Answer>") source = source.Replace("public required string Text", "public Fd[] Files { get; set; } = []; public required string Text");
        if (result == "Task<Shape>") source = source.Replace("Circle(double Radius)", "Circle(Three Files)");
        source = source.Replace("public sealed partial class Json", "[JsonSerializable(typeof(Fd[])), JsonSerializable(typeof(Two)), JsonSerializable(typeof(Three))] public sealed partial class Json");
        var published = OpenRpcTests.Describe(source).Json;
        var current = OpenRpcTests.Describe(source.Replace("MaxAttachments = 2", "MaxAttachments = 3").Replace("Minor = 2", "Minor = 3")).Json;

        CollectionAssert.AreEqual(
            new[] { isBreaking ? $"breaking: MaxAttachments is 3 and was 2, and an answer of 'test/{(result == "Task<Shape>" ? "shape" : result == "Task<Answer>" ? "get" : "open")}' can have more than an older client accepts" : "compatible: MaxAttachments is 3 and was 2" },
            Compare(published, current));
        CollectionAssert.AreEqual(isBreaking ? new[] { "JRPC101" } : [], PublishedContract.Check(published, current).Select(static error => error.Code).ToArray());
    }

    [TestMethod]
    public void HigherMaximumForANewMethodIsCompatible()
    {
        var current = OpenRpcTests.Describe(Source.Replace("Task OpenAsync", "Task<Fd> NewAsync(CancellationToken cancellationToken); Task OpenAsync")
            .Replace("MaxAttachments = 2", "MaxAttachments = 3").Replace("Minor = 2", "Minor = 3")).Json;

        Assert.IsEmpty(PublishedContract.Check(s_published.Value, current));
    }

    /// <summary>A newer version of this library can write more into a description.</summary>
    [TestMethod]
    public void UnknownContentIsNoChange()
    {
        var contract = s_published.Value.Replace("\"paramStructure\"", "\"x-new\": 1, \"paramStructure\"").Replace("\"type\": \"object\"", "\"x-new\": {}, \"type\": \"object\"");

        CollectionAssert.AreEqual(Array.Empty<string>(), Compare(s_published.Value, contract));
        CollectionAssert.AreEqual(Array.Empty<string>(), Compare(contract, s_published.Value));
    }

    [TestMethod]
    public void BreakingChangesAreReportedAtTheirPlaces()
    {
        var current = OpenRpcTests.Describe(Source.Replace("{ Red, Green, Blue }", "{ Red, Green }").Replace("int Count", "long Count").Replace("int first", "long first").Replace("Task OpenAsync", "Task NewAsync")).Json;

        var errors = PublishedContract.Check(s_published.Value, current);

        var lines = s_published.Value.Split('\n');
        Assert.IsTrue(errors.All(static error => error.Code == "JRPC101"));
        CollectionAssert.AreEquivalent(new[] { "\"Color\": {", "\"count\": {", "\"name\": \"first\",", "\"name\": \"test/open\"," }, errors.Select(error => lines[error.Line - 1].Trim()).ToArray());
        Assert.AreEqual(
            "The method 'test/open' is gone. This breaks programs that use 'test' 1.2: undo it, or keep this contract and add one with version 2. When no program uses it yet, delete this file and build with -p:UpdateContracts=true.",
            errors.Single(static error => error.Message.Contains("open", StringComparison.Ordinal)).Message);
    }

    [TestMethod]
    [DataRow("Minor = 2", "OpenAsync", null)]
    [DataRow("Minor = 3", "OpenAsync", null)]
    [DataRow("Minor = 1", "OpenAsync", "'test' is published as 1.2 and cannot go back to 1.1. Set Minor = 2 in the attribute of the contract.")]
    [DataRow("Minor = 2", "NewAsync(CancellationToken cancellationToken); [Deadline(2)] Task OpenAsync", "'test' is published as 1.2 and has changed since: the method 'test/open' has another deadline, the method 'test/new' is new. Set Minor = 3 in the attribute of the contract.")]
    [DataRow("Minor = 1", "NewAsync(CancellationToken cancellationToken); Task OpenAsync", "'test' is published as 1.2 and has changed since: the method 'test/new' is new. Set Minor = 3 in the attribute of the contract.")]
    [DataRow("Minor = 3", "NewAsync(CancellationToken cancellationToken); Task OpenAsync", null)]
    [DataRow("Minor = 10", "NewAsync(CancellationToken cancellationToken); Task OpenAsync", null)]
    public void MinorVersion(string minor, string method, string? expected)
    {
        var errors = PublishedContract.Check(s_published.Value, OpenRpcTests.Describe(Source.Replace("Minor = 2", minor).Replace("OpenAsync", method)).Json);

        CollectionAssert.AreEqual(expected is null ? [] : new[] { "JRPC102 " + expected }, errors.Select(static error => $"{error.Code} {error.Message}").ToArray());
    }

    [TestMethod]
    [DataRow("", 1)]
    [DataRow("[]", 1)]
    [DataRow("{}", 1)]
    [DataRow("""{"info":{"title":"test","version":"1.2"}}""", 1)]
    [DataRow("""{"info":{"title":"test","version":"one"}}""", 1)]
    [DataRow("""{"info":{"title":"test","version":null}}""", 1)]
    [DataRow("""{"info":{"title":"test","version":"1.99999999999"}}""", 1)]
    [DataRow("""{"info":{"title":"other","version":"1.2"}}""", 1)]
    [DataRow("""{"info":{"title":"test","version":"2.0"}}""", 1)]
    [DataRow("""{"info":{"title":"test","version":"1.2"},"methods":[{"name":"test/get"}]}""", 1)]
    [DataRow("{\n<<<<<<< HEAD\n", 2)]
    public void FileThatIsNotTheContract(string published, int line)
    {
        var error = PublishedContract.Check(published, s_published.Value).Single();

        Assert.AreEqual("JRPC103", error.Code);
        Assert.AreEqual(line, error.Line);
        Assert.Contains("'test'", error.Message);
    }

    [TestMethod]
    [DataRow(1, "test.openrpc.json")]
    [DataRow(2, "test.v2.openrpc.json")]
    public void RemovedContract(int version, string fileName)
    {
        var published = OpenRpcTests.Describe(Source.Replace("\"test\", 1", $"\"test\", {version}")).Json;

        var error = PublishedContract.CheckRemoved(fileName, published);

        Assert.IsNotNull(error);
        Assert.AreEqual("JRPC101", error.Code);
        Assert.AreEqual($"The project has no contract 'test' {version}.x any more. This breaks programs that use it: restore it, or delete this file when it is no longer offered.", error.Message);
        Assert.Contains("\"title\": \"test\"", published.Split('\n')[error.Line - 1]);

        // The same file with another name was not written by this library
        Assert.IsNull(PublishedContract.CheckRemoved("copy.openrpc.json", published));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("[]")]
    [DataRow("{\n<<<<<<< HEAD\n")]
    [DataRow("""{"openrpc":"1.4.0","info":{"title":"test","version":"1.0.0"},"methods":[]}""")]
    [DataRow("""{"openrpc":"1.4.0","info":{"title":"test","version":"1.0"},"methods":[{"name":"get"}]}""")]
    [DataRow("""{"openrpc":"1.4.0","info":{"title":"test","version":null},"methods":[]}""")]
    [DataRow("""{"openrpc":"1.4.0","info":{"title":"Test of somebody","version":"1.0"},"methods":[]}""")]
    public void FileOfSomebodyElseIsNoRemovedContract(string published) => Assert.IsNull(PublishedContract.CheckRemoved("test.openrpc.json", published));

    /// <summary>The oldest MSBuild that can run the task has these assemblies in version 9.0 or 10.0.0.0, and refuses a higher one.</summary>
    [TestMethod]
    public void TaskNeedsNoNewerAssembliesThanMSBuildHas()
    {
        var references = Assembly.Load("XenoAtom.JsonRpc.Build").GetReferencedAssemblies();

        Assert.IsTrue(references.Any(static reference => reference.Name == "System.Reflection.Metadata"));
        foreach (var reference in references.Where(static reference => reference.Name!.StartsWith("System.", StringComparison.Ordinal))) Assert.IsLessThan(new Version(9, 0), reference.Version!, reference.FullName);
        foreach (var reference in references.Where(static reference => reference.Name!.StartsWith("Microsoft.Build", StringComparison.Ordinal))) Assert.AreEqual(new Version(15, 1, 0, 0), reference.Version, reference.FullName);
    }
}
