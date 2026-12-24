// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using XenoAtom.JsonRpc.Build;

namespace XenoAtom.JsonRpc.Generators.Tests;

/// <summary>
/// What the MSBuild task does with the files of an assembly.
/// </summary>
[TestClass]
public sealed class GeneratedFileWriterTests
{
    private const string Contract = "sample.clock.openrpc.json";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "XenoAtom.JsonRpc " + Guid.NewGuid().ToString("N"));
    private readonly List<string> _published = [];

    private string Output => Path.Combine(_folder, "obj", "jsonrpc");

    private string Contracts => Path.Combine(_folder, "contracts");

    [TestInitialize]
    public void CreateFolder() => Directory.CreateDirectory(_folder);

    [TestCleanup]
    public void DeleteFolder() => Directory.Delete(_folder, recursive: true);

    private string[] Write(bool update, params (string Path, string Content)[] files)
    {
        var errors = new List<string>();
        new GeneratedFileWriter(Output, Contracts, update, (path, error) => errors.Add($"{error.Code} {Path.GetFileName(path)}"), _published.Add)
            .Write([.. files.Select(static file => new GeneratedFile(file.Path, file.Content))]);
        return [.. errors];
    }

    private static string Describe(string methods, int minor = 0) => OpenRpcTests.Describe($$"""[JsonRpcContract("sample.clock", 1, Minor = {{minor}})] public interface IClock { {{methods}} }""").Json;

    private const string Get = "Task<int> GetAsync(CancellationToken cancellationToken);";
    private const string Set = "Task SetAsync(int value, CancellationToken cancellationToken);";

    [TestMethod]
    public void AssemblyIsReadWithoutLoadingIt()
    {
        const string source = """
            [assembly: XenoAtom.JsonRpc.Generated.JsonRpcGeneratedFile("folder/service.json", "{ \"é😀\": 1 }\n")]
            [assembly: XenoAtom.JsonRpc.Generated.JsonRpcGeneratedFile("empty.txt", "", Hash = "sha256:")]
            [assembly: XenoAtom.JsonRpc.Generated.JsonRpcGeneratedFile("null.txt", null!)]
            [assembly: System.Reflection.AssemblyMetadata("other", "attribute")]
            [JsonRpcContract("sample.clock", 1)] public interface IClock { Task SetAsync(CancellationToken cancellationToken); }
            """;
        GeneratorHost.GenerateValid(GeneratorHost.Compile(source), out var output);
        const string name = nameof(AssemblyIsReadWithoutLoadingIt); // Other tests load an assembly with the usual name
        var path = Path.Combine(_folder, $"{name}.dll");
        using (var stream = File.Create(path)) Assert.IsTrue(output.WithAssemblyName(name).Emit(stream).Success);

        var files = GeneratedFile.Read(path);

        CollectionAssert.AreEquivalent(new[] { "folder/service.json", "empty.txt", Contract }, files.Select(static file => file.Path).ToArray());
        Assert.AreEqual("{ \"é😀\": 1 }\n", files.Single(static file => file.Path == "folder/service.json").Content);
        Assert.AreEqual("", files.Single(static file => file.Path == "empty.txt").Content);
        Assert.AreEqual(Describe("Task SetAsync(CancellationToken cancellationToken);"), files.Single(static file => file.Path == Contract).Content);
        File.Delete(path); // Nothing keeps it open
        Assert.IsFalse(AppDomain.CurrentDomain.GetAssemblies().Any(static assembly => assembly.GetName().Name == name));
    }

    [TestMethod]
    public void FilesAreOnlyWrittenWhenTheyDiffer()
    {
        Assert.IsEmpty(Write(false, ("a.json", "é\n"), ("folder/b.txt", "b")));
        var (a, b) = (Path.Combine(Output, "a.json"), Path.Combine(Output, "folder", "b.txt"));
        CollectionAssert.AreEqual("é\n"u8.ToArray(), File.ReadAllBytes(a)); // Without a byte order mark
        var old = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(a, old);
        File.SetLastWriteTimeUtc(b, old);

        Assert.IsEmpty(Write(false, ("a.json", "é\n"), ("folder/b.txt", "c")));

        Assert.AreEqual(old, File.GetLastWriteTimeUtc(a));
        Assert.AreEqual("c", File.ReadAllText(b));
        Assert.IsFalse(Directory.Exists(Contracts));
    }

    [TestMethod]
    public void FilesThatAreGoneAreDeleted()
    {
        Write(false, ("a.json", "a"), ("b.json", "b"));
        Write(false, ("b.json", "b"));
        CollectionAssert.AreEqual(new[] { "b.json" }, Directory.GetFiles(Output).Select(Path.GetFileName).ToArray());
        Write(false);
        Assert.IsEmpty(Directory.GetFiles(Output));
    }

    [TestMethod]
    public void ProjectWithoutFilesGetsNoFolder()
    {
        Assert.IsEmpty(Write(true));
        Assert.IsEmpty(Directory.GetFileSystemEntries(_folder));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("../a.json")]
    [DataRow("folder/../../a.json")]
    [DataRow(".")]
    public void PathsStayInTheFolder(string path)
    {
        CollectionAssert.AreEqual(new[] { "JRPC103 jsonrpc" }, Write(true, (path, "a")));
        Assert.IsEmpty(Directory.GetFileSystemEntries(_folder));
    }

    [TestMethod]
    public void OnlyContractsArePublished()
    {
        Assert.IsEmpty(Write(false, (Contract, Describe(Get)), ("service.json", "{}")));
        Assert.IsFalse(Directory.Exists(Contracts));

        Assert.IsEmpty(Write(true, (Contract, Describe(Get)), ("service.json", "{}")));

        CollectionAssert.AreEqual(new[] { Path.Combine(Contracts, Contract) }, Directory.GetFiles(Contracts));
        Assert.AreEqual(Describe(Get), File.ReadAllText(Path.Combine(Contracts, Contract)));
        Assert.HasCount(1, _published);
    }

    [TestMethod]
    public void UpdateNeverHidesAnError()
    {
        var path = Path.Combine(Contracts, Contract);
        Write(true, (Contract, Describe(Get)));

        // Breaking, not without another minor version, then the published file is written
        CollectionAssert.AreEqual(new[] { "JRPC101 " + Contract }, Write(true, (Contract, Describe(Set))));
        CollectionAssert.AreEqual(new[] { "JRPC102 " + Contract }, Write(true, (Contract, Describe(Get + Set))));
        Assert.AreEqual(Describe(Get), File.ReadAllText(path));
        Assert.IsEmpty(Write(false, (Contract, Describe(Get + Set, minor: 1))));
        Assert.AreEqual(Describe(Get), File.ReadAllText(path));
        Assert.IsEmpty(Write(true, (Contract, Describe(Get + Set, minor: 1))));
        Assert.AreEqual(Describe(Get + Set, minor: 1), File.ReadAllText(path));
        Assert.HasCount(2, _published);

        // The way out for a contract that nobody uses yet
        File.Delete(path);
        Assert.IsEmpty(Write(true, (Contract, Describe(Set))));
        Assert.AreEqual(Describe(Set), File.ReadAllText(path));
    }

    [TestMethod]
    public void TextOfTheDocumentationIsOnlyWrittenByAnUpdate()
    {
        var path = Path.Combine(Contracts, Contract);
        Write(true, (Contract, Describe(Get)));
        var changed = Describe("/** <summary>Gets it.</summary> */ " + Get);

        Assert.IsEmpty(Write(false, (Contract, changed)));
        Assert.AreEqual(Describe(Get), File.ReadAllText(path));
        Assert.IsEmpty(Write(true, (Contract, changed)));
        Assert.AreEqual(changed, File.ReadAllText(path));
    }

    private const string Schema = "sample.clock.settings.schema.json";

    private static string DescribeSettings(string member) => SchemaTests.Describe(
        SchemaTests.Usings + "/** <summary>The settings.</summary> */ [JsonRpcSchema(\"sample.clock.settings\", Json = typeof(SettingsJson))] public sealed record Settings { /** <summary>The size.</summary> */ " + member + " }",
        SchemaTests.Context());

    /// <summary>A schema has no version, so an update publishes each change that breaks nobody.</summary>
    [TestMethod]
    public void UpdatePublishesACompatibleChangeOfASchema()
    {
        var path = Path.Combine(Contracts, Schema);
        var (first, wider, other) = (DescribeSettings("[Range(1, 5)] public int Size { get; init; } = 1;"), DescribeSettings("[Range(0, 5)] public int Size { get; init; } = 1;"), DescribeSettings("public string? Size { get; init; }"));
        Assert.IsEmpty(Write(false, (Schema, first)));
        Assert.IsFalse(Directory.Exists(Contracts));
        Assert.IsEmpty(Write(true, (Schema, first)));

        CollectionAssert.AreEqual(new[] { "JRPC102 " + Schema }, Write(false, (Schema, wider)));
        Assert.AreEqual(first, File.ReadAllText(path));
        Assert.IsEmpty(Write(true, (Schema, wider)));
        Assert.AreEqual(wider, File.ReadAllText(path));
        Assert.HasCount(2, _published);

        // Never over a change that breaks somebody, or over a file that is something else
        CollectionAssert.AreEqual(new[] { "JRPC101 " + Schema }, Write(true, (Schema, first)));
        CollectionAssert.AreEqual(new[] { "JRPC101 " + Schema }, Write(true, (Schema, other)));
        Assert.AreEqual(wider, File.ReadAllText(path));
        File.WriteAllText(path, "{}");
        CollectionAssert.AreEqual(new[] { "JRPC103 " + Schema }, Write(true, (Schema, first)));
        Assert.AreEqual("{}", File.ReadAllText(path));
        Assert.HasCount(2, _published);
    }

    /// <summary>The life of a member that another one replaces. Each step has to be published before the next one.</summary>
    [TestMethod]
    public void UpdatePublishesTheRemovalOfAReplacedMember()
    {
        const string old = "public int Size { get; init; }";
        const string other = "/** <summary>The length.</summary> */ public string? Length { get; init; }";
        var path = Path.Combine(Contracts, Schema);
        var (first, replaced, removed) = (DescribeSettings(old), DescribeSettings($"[ReplacedBy(nameof(Length))] {old} {other}"), DescribeSettings("public string? Length { get; init; }"));
        Assert.IsEmpty(Write(true, (Schema, first)));

        // The removal needs a published mark
        CollectionAssert.AreEqual(new[] { "JRPC101 " + Schema }, Write(true, (Schema, removed)));
        Assert.AreEqual(first, File.ReadAllText(path));

        foreach (var schema in new[] { replaced, removed })
        {
            var before = File.ReadAllText(path);
            CollectionAssert.AreEqual(new[] { "JRPC102 " + Schema }, Write(false, (Schema, schema)));
            Assert.AreEqual(before, File.ReadAllText(path));
            Assert.IsEmpty(Write(true, (Schema, schema)));
            Assert.AreEqual(schema, File.ReadAllText(path));
            Assert.IsEmpty(Write(false, (Schema, schema)));
        }

        // The published schema does not have the old name any more. So a new member with it looks like any other, and only the docs can forbid it.
        CollectionAssert.AreEqual(new[] { "JRPC102 " + Schema }, Write(false, (Schema, DescribeSettings("public string? Length { get; init; } /** <summary>The size.</summary> */ public string? Size { get; init; }"))));
        Assert.HasCount(3, _published);
    }

    [TestMethod]
    public void WithdrawingAReplacementRestoresTheRemovalCheck()
    {
        const string members = "public int Size { get; init; } /** <summary>The length.</summary> */ public int Length { get; init; }";
        var marked = DescribeSettings("[ReplacedBy(nameof(Length))] " + members);
        var unmarked = DescribeSettings(members);
        var removed = DescribeSettings("public int Length { get; init; }");
        var path = Path.Combine(Contracts, Schema);

        Assert.IsEmpty(Write(true, (Schema, marked)));
        CollectionAssert.AreEqual(new[] { "JRPC102 " + Schema }, Write(false, (Schema, unmarked)));
        Assert.IsEmpty(Write(true, (Schema, unmarked)));
        CollectionAssert.AreEqual(new[] { "JRPC101 " + Schema }, Write(true, (Schema, removed)));
        Assert.AreEqual(unmarked, File.ReadAllText(path));
    }

    [TestMethod]
    public void SchemaOfAnotherGeneratorIsNotCompared()
    {
        const string other = """{"$schema":"http://json-schema.org/draft-07/schema#","title":"other","type":"object","properties":{},"additionalProperties":false}""";
        Assert.IsEmpty(Write(true, ("other.schema.json", other), ("text.schema.json", "no JSON"), ("folder/" + Schema, DescribeSettings("public int Size { get; init; }"))));
        Assert.IsFalse(Directory.Exists(Contracts));
        Assert.IsTrue(File.Exists(Path.Combine(Output, "other.schema.json")));
    }

    /// <summary>Git writes them on Windows.</summary>
    [TestMethod]
    public void OtherLineBreaksAreNoChange()
    {
        var path = Path.Combine(Contracts, Contract);
        Directory.CreateDirectory(Contracts);
        var published = Describe(Get).Replace("\n", "\r\n");
        File.WriteAllText(path, published);

        Assert.IsEmpty(Write(true, (Contract, Describe(Get))));

        Assert.AreEqual(published, File.ReadAllText(path));
        Assert.IsEmpty(_published);
    }

    /// <summary>The builds for several target frameworks publish the same contract at the same time.</summary>
    [TestMethod]
    public void SeveralBuildsPublishAtTheSameTime()
    {
        var content = Describe(Get);
        var errors = new System.Collections.Concurrent.ConcurrentBag<string>();
        var published = 0;
        Parallel.For(0, 32, new ParallelOptions { MaxDegreeOfParallelism = 16 }, i =>
            new GeneratedFileWriter(Path.Combine(_folder, "obj", i.ToString()), Contracts, true, (_, error) => errors.Add(error.Message), _ => Interlocked.Increment(ref published)).Write([new GeneratedFile(Contract, content)]));

        Assert.IsEmpty(errors);
        Assert.AreEqual(1, published);
        Assert.AreEqual(content, File.ReadAllText(Path.Combine(Contracts, Contract)));
    }
}
