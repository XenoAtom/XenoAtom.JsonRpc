// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using XenoAtom.JsonRpc.Build;

namespace XenoAtom.JsonRpc.Generators.Tests;

/// <summary>
/// The copies of the documentation files of references, which the build gives to the compiler.
/// </summary>
[TestClass]
public sealed class ReferenceDocumentationFolderTests
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "XenoAtom.JsonRpc " + Guid.NewGuid().ToString("N"));
    private readonly List<string> _messages = [];

    private string Folder => Path.Combine(_root, "obj", "jsonrpc.references");

    [TestInitialize]
    public void Initialize() => Directory.CreateDirectory(_root);

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_root, recursive: true);

    /// <summary>Writes the documentation file of an assembly, and gets the path of the assembly, which does not need to exist.</summary>
    private string Write(string assembly, string text)
    {
        var path = Path.Combine(_root, assembly);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(Path.ChangeExtension(path, ".xml"), text);
        return path;
    }

    private (string Path, string Assembly)[] Copy(params string[] assemblies) => [.. new ReferenceDocumentationFolder(Folder, _messages.Add).Copy(assemblies)];

    [TestMethod]
    public void OnlyChangedFilesAreWritten()
    {
        string[] assemblies = [Write("One.Two.dll", "1"), Write("Three.dll", "3")];

        var copies = Copy(assemblies);

        CollectionAssert.AreEqual(new[] { (Path.Combine(Folder, "One.Two.xmldoc"), "One.Two"), (Path.Combine(Folder, "Three.xmldoc"), "Three") }, copies);
        var time = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        foreach (var (path, _) in copies) File.SetLastWriteTimeUtc(path, time);

        // The first file is written again with the same content, and the second one with another one of the same length
        Write("One.Two.dll", "1");
        Write("Three.dll", "4");
        CollectionAssert.AreEqual(copies, Copy(assemblies));
        Assert.AreEqual(time, File.GetLastWriteTimeUtc(copies[0].Path));
        Assert.AreNotEqual(time, File.GetLastWriteTimeUtc(copies[1].Path));
        Assert.AreEqual("4", File.ReadAllText(copies[1].Path));
        Assert.IsEmpty(_messages);
    }

    [TestMethod]
    public void AssemblyWithoutAFile()
    {
        var assembly = Write("One.dll", "1");
        Assert.HasCount(1, Copy(assembly, Path.Combine(_root, "Two.dll"), Path.Combine(_root, "nowhere", "Three.dll")));

        // Its project does not write one any more. The old copy would describe a type that has changed.
        File.Delete(Path.ChangeExtension(assembly, ".xml"));
        Assert.IsEmpty(Copy(assembly));
        Assert.IsEmpty(_messages);
    }

    [TestMethod]
    public void TwoAssembliesWithTheSameName()
    {
        var copies = Copy(Path.Combine(_root, "none", "One.dll"), Write("a/One.dll", "a"), Write("b/one.dll", "b"));

        Assert.AreEqual("One", copies.Single().Assembly);
        Assert.AreEqual("a", File.ReadAllText(copies.Single().Path));
    }

    [TestMethod]
    public void ACompilerReadingTheCopyKeepsItsContents()
    {
        var assembly = Write("One.dll", "first");
        var copy = Copy(assembly).Single().Path;
        using var reader = new StreamReader(new FileStream(copy, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));

        Write("One.dll", "second");
        Assert.AreEqual(copy, Copy(assembly).Single().Path);
        Assert.AreEqual("first", reader.ReadToEnd());
        Assert.AreEqual("second", File.ReadAllText(copy));
        Assert.IsEmpty(_messages);
    }

    [TestMethod]
    public void UnreadableCopyIsNotGivenToTheCompiler()
    {
        var assembly = Write("One.dll", "first");
        var copy = Copy(assembly).Single().Path;
        using var locked = new FileStream(copy, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.IsEmpty(Copy(assembly));
        Assert.HasCount(1, _messages);
    }

    [TestMethod]
    public void FileThatAnotherProcessWrites()
    {
        var (first, second) = (Write("One.dll", "1"), Write("Two.dll", "2"));
        Copy(first);
        Write("One.dll", "new");
        using (new FileStream(Path.ChangeExtension(first, ".xml"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        using (new FileStream(Path.ChangeExtension(second, ".xml"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.AreEqual("1", File.ReadAllText(Copy(first, second).Single().Path));
        }

        Assert.HasCount(2, _messages);
        Assert.AreEqual("new", File.ReadAllText(Copy(first, second)[0].Path));
    }
}
