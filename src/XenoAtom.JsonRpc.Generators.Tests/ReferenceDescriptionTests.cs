// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using XenoAtom.JsonRpc.Build;

namespace XenoAtom.JsonRpc.Generators.Tests;

/// <summary>
/// The descriptions of types from other projects and packages. The compiler has no comments of them, so they come from the documentation files of the references.
/// </summary>
[TestClass]
public sealed class ReferenceDescriptionTests
{
    private const string Contract = """
        [assembly: JsonRpcAttachment(typeof(Far.Fd), typeof(Far.FdConverter))]

        /// <summary>A contract.</summary>
        [JsonRpcContract("test", 1, Json = typeof(Json), MaxAttachments = 2)]
        public interface ITest
        {
            /// <summary>Gets it.</summary>
            /// <param name="request">What to get.</param>
            /// <returns>What it is.</returns>
            Task<Far.Answer> GetAsync(Far.Request request, CancellationToken cancellationToken);
            /// <summary>Gets a shape.</summary>
            /// <param name="file">Its file.</param>
            /// <returns>The shape.</returns>
            Task<Far.Shape> GetShapeAsync(Far.Fd file, CancellationToken cancellationToken);
            /// <summary>Gets the nearest one.</summary>
            /// <returns>The nearest one.</returns>
            Task<Near?> GetNearAsync(CancellationToken cancellationToken);
            /// <summary>Opens a thing.</summary>
            /// <returns>The thing.</returns>
            Task<Far.IThing> OpenAsync(CancellationToken cancellationToken);
        }

        /// <summary>A type of the project, with members of a library.</summary>
        public sealed class Near : Far.Base<int>
        {
            /// <summary>Its own member.</summary>
            public int Own { get; set; }
        }

        [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
        [JsonSerializable(typeof(Far.Answer)), JsonSerializable(typeof(Far.Request)), JsonSerializable(typeof(Far.Shape)), JsonSerializable(typeof(Near)), JsonSerializable(typeof(Far.Kind))]
        [JsonSerializable(typeof(IReadOnlyList<Dictionary<string, int?>>))]
        public sealed partial class Json : JsonSerializerContext;
        """;

    /// <summary>Everything of a library that can be a part of a contract, with each way to describe it.</summary>
    private const string Library = """
        namespace Far
        {
            /// <summary>A request, "quoted" &amp; with
            /// two lines.</summary>
            /// <param name="Size">The size, not <paramref name="Kind"/> or <see langword="null"/>.</param>
            /// <param name="Kind">The <see cref="Far.Kind"/>.</param>
            /// <param name="Own">Hidden by the property.</param>
            /// <param name="Bare">Its property has no summary.</param>
            /// <param name="Side">The side of it.</param>
            public sealed record Request(int Size, Kind Kind, int Own, int Bare, Base<int>.Side? Side = null)
            {
                public int Bare { get; init; } = Bare;
                /// <summary>Its own summary.</summary>
                public int Own { get; init; } = Own;
                /// <summary>The names. <para>Each one is a <see cref="List{T}"/>.</para></summary>
                public Dictionary<string, Kind[]>? Names { get; init; }
            }

            /// <summary>An answer.</summary>
            public sealed class Answer
            {
                /// <summary>The access.</summary>
                public required Access Access { get; init; }
                /// <summary>More of it.</summary>
                /// <remarks>Not a part of the description.</remarks>
                public Answers.Nested? Nested { get; init; }
            }

            public static class Answers
            {
                /// <summary>A type in another one.</summary>
                public sealed record Nested
                {
                    /// <summary>The time, see <see cref="Request(int, Kind, int, int, Base{int}.Side?)"/>.</summary>
                    public DateTimeOffset Time { get; set; }
                }
            }

            /// <summary>The kind.</summary>
            public enum Kind
            {
                /// <summary>The first one.</summary>
                One,
                /// <summary>The second one.</summary>
                [JsonStringEnumMemberName("2nd")] Two,
            }

            /// <summary>The access.</summary>
            [Flags]
            public enum Access { /** <summary>To read.</summary> */ Read = 1, /** <summary>To write.</summary> */ Write = 2 }

            /// <summary>A base class.</summary>
            public abstract class Base<T>
            {
                /// <summary>The value of the base class.</summary>
                public T Value { get; set; } = default!;
                /// <summary>A member that others override.</summary>
                public virtual int Virtual { get; set; }
                /// <summary>The side.</summary>
                public enum Side { /** <summary>Left.</summary> */ Left, /** <summary>Right.</summary> */ Right }
            }

            /// <summary>A shape.</summary>
            [JsonDerivedType(typeof(Circle), "circle"), JsonDerivedType(typeof(Square), "square")]
            public abstract record Shape
            {
                /// <summary>The name of the shape.</summary>
                public string Name { get; init; } = "";
            }

            /// <summary>A circle.</summary>
            /// <param name="Radius">The radius.</param>
            public sealed record Circle(double Radius) : Shape;
            /// <summary>A square.</summary>
            /// <param name="Side">The length of a side.</param>
            public sealed record Square(double Side) : Shape;

            /// <summary>A thing with a connection.</summary>
            [JsonRpcObject]
            public interface IThing : IAsyncDisposable
            {
                /// <summary>Moves it.</summary>
                /// <param name="distances">How far.</param>
                /// <param name="kind">How.</param>
                /// <returns>Where it is.</returns>
                Task<int> MoveAsync(IReadOnlyList<Dictionary<string, int?>> distances, Kind kind = Kind.Two, CancellationToken cancellationToken = default);
            }

            /// <summary>A file.</summary>
            public sealed class Fd : IDisposable { /** <summary>Closes it.</summary> */ public void Dispose() { } }

            /// <summary>Reads and writes nothing.</summary>
            public sealed class FdConverter : JsonConverter<Fd>
            {
                /// <summary>Reads nothing.</summary>
                public override Fd? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => null;
                /// <summary>Writes nothing.</summary>
                public override void Write(Utf8JsonWriter writer, Fd value, JsonSerializerOptions options) { }
            }
        }
        """;

    private static readonly MetadataReference s_library = GeneratorHost.CompileLibrary(Library, out s_documentation);

    // Set by the line above, so it has no value of its own
    private static readonly string s_documentation;

    private static ContractDescription Describe(params DocumentationFile[] files) => OpenRpcTests.Describe(GeneratorHost.Compile(Contract).AddReferences(s_library), files);

    private static DocumentationFile File(string? text) => new("Library", text);

    /// <summary>The document is the same as when all types are in the project, down to each character.</summary>
    [TestMethod]
    public void DocumentIsTheSameAsWithTheTypesInTheProject()
    {
        var expected = OpenRpcTests.Describe(Contract, Library);

        var actual = Describe(File(s_documentation));

        Assert.AreEqual(expected.Json, actual.Json);
        Assert.AreEqual(expected.Hash, actual.Hash);
        // Nothing in both would be the same too
        var schemas = JsonDocument.Parse(actual.Json).RootElement.GetProperty("components").GetProperty("schemas");
        Assert.AreEqual("A request, \"quoted\" & with two lines.", schemas.GetProperty("Request").GetProperty("description").GetString());
        var properties = schemas.GetProperty("Request").GetProperty("properties");
        Assert.AreEqual("The size, not Kind or null.", properties.GetProperty("size").GetProperty("description").GetString());
        Assert.AreEqual("Its own summary.", properties.GetProperty("own").GetProperty("description").GetString());
        Assert.AreEqual("Its property has no summary.", properties.GetProperty("bare").GetProperty("description").GetString());
        Assert.AreEqual("The value of the base class.", schemas.GetProperty("Near").GetProperty("properties").GetProperty("value").GetProperty("description").GetString());
        Assert.AreEqual("The second one.", schemas.GetProperty("Kind").GetProperty("x-enum-descriptions").GetProperty("2nd").GetString());
        Assert.AreEqual("Left.", schemas.GetProperty("Side").GetProperty("x-enum-descriptions").GetProperty("Left").GetString());
        Assert.AreEqual("A file.", schemas.GetProperty("Fd").GetProperty("description").GetString());
        Assert.AreEqual("A thing with a connection.", schemas.GetProperty("IThing").GetProperty("description").GetString());
    }

    [TestMethod]
    public void InheritedRecordParameters()
    {
        const string library = """
            /// <summary>The base.</summary>
            /// <param name="Size">Inherited size.</param>
            /// <param name="Width">Base width.</param>
            /// <param name="Height">Base height.</param>
            public record Base<T>(T Size, int Width, int Height)
            {
                public T Size { get; init; } = Size;
                public int Width { get; init; } = Width;
                /// <summary>Property height.</summary>
                public int Height { get; init; } = Height;
                /// <summary>Base value.</summary>
                public virtual int Value { get; init; }
            }
            """;
        const string source = """
            /// <summary>The derived record.</summary>
            /// <param name="Width">Derived width.</param>
            /// <param name="Height">Derived height.</param>
            public sealed record Derived(int Width, int Height) : Base<int>(1, Width, Height)
            {
                /// <summary>Overridden value.</summary>
                public override int Value { get; init; }
            }
            /// <summary>The contract.</summary>
            [JsonRpcContract("test", 1, Json = typeof(Json))]
            public interface ITest
            {
                /// <summary>Gets a record.</summary>
                /// <returns>The record.</returns>
                Task<Derived> GetAsync(CancellationToken cancellationToken);
            }
            [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
            [JsonSerializable(typeof(Derived))]
            public sealed partial class Json : JsonSerializerContext;
            """;
        var compilation = GeneratorHost.Compile(source).AddReferences(GeneratorHost.CompileLibrary(library, out var xml));
        var json = OpenRpcTests.Describe(compilation, File(xml)).Json;
        Assert.Contains("Inherited size.", json);
        Assert.Contains("Derived width.", json);
        Assert.Contains("Property height.", json);
        Assert.Contains("Overridden value.", json);
        Assert.IsEmpty(GeneratorHost.GetMessages(compilation, File(xml)));
        Assert.AreEqual(OpenRpcTests.Describe(source, library).Json, json);
    }

    /// <summary>The hash is only that of the contract, and a published document without the descriptions, of an older version of this library, needs nothing.</summary>
    [TestMethod]
    public void DescriptionsChangeNoContract()
    {
        var before = Describe();
        var after = Describe(File(s_documentation));

        Assert.AreNotEqual(before.Json, after.Json);
        Assert.AreEqual(before.Hash, after.Hash);
        Assert.IsEmpty(PublishedContract.Check(before.Json, after.Json));
        Assert.IsEmpty(PublishedContract.Check(after.Json, before.Json));
    }

    /// <summary>An IDE gives the compiler the documentation of its references, or the source of a project that is open.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void DescriptionsInAnIde(bool isSource)
    {
        MetadataReference library;
        if (isSource)
        {
            library = GeneratorHost.Compile(Library).WithAssemblyName("Library").ToMetadataReference();
        }
        else
        {
            using var stream = new MemoryStream();
            Assert.IsTrue(GeneratorHost.Compile(Library).WithAssemblyName("Library").Emit(stream).Success);
            library = MetadataReference.CreateFromImage(stream.ToArray(), documentation: new IdeDocumentation(s_documentation));
        }

        var stale = File(s_documentation.Replace("The kind.", "The old kind.").Replace("Moves it.", "Moved it."));
        var actual = OpenRpcTests.Describe(GeneratorHost.Compile(Contract).AddReferences(library), stale);

        Assert.AreEqual(OpenRpcTests.Describe(Contract, Library).Json, actual.Json);
        if (isSource) Assert.AreEqual(0, stale.Reads);
    }

    /// <summary>What a file does not have is missing in the document, and nothing else happens.</summary>
    [TestMethod]
    [DataRow(null, DisplayName = "Not readable")]
    [DataRow("", DisplayName = "Empty")]
    [DataRow("\0\0\0", DisplayName = "Binary")]
    [DataRow("no XML", DisplayName = "No XML")]
    [DataRow("<html/>", DisplayName = "Other XML")]
    [DataRow("<doc><members><member/><member name=\"T:Far.Kind\"/><member name=\"\">x</member></members></doc>", DisplayName = "Members without content")]
    [DataRow("<!DOCTYPE doc [<!ENTITY a \"b\">]><doc><members><member name=\"T:Far.Kind\"><summary>&a;</summary></member></members></doc>", DisplayName = "With a DTD")]
    [DataRow("<doc><members><member name=\"T:Far.Kind\"><summary>A", DisplayName = "Ends in the first member")]
    public void FileWithoutDescriptions(string? text)
    {
        Assert.AreEqual(Describe().Json, Describe(File(text)).Json);
    }

    /// <summary>The descriptions before the mistake are good, and one that is only half there is not used.</summary>
    [TestMethod]
    public void DamagedFile()
    {
        const string good = "<doc><members><member name=\"T:Far.Kind\"><summary>The good one.</summary></member>";
        const string half = "<member name=\"T:Far.Access\"><summary>The bad ";
        foreach (var rest in new[] { "", "<", "<member", "</doc>", half, half + "one.</member>", half + "&unknown; one.</summary></member></members></doc>", half + "\u0001 one.</summary></member></members></doc>" })
        {
            var json = Describe(File(good + rest)).Json;
            Assert.Contains("\"The good one.\"", json);
            Assert.DoesNotContain("The bad", json);
        }
    }

    /// <summary>An older file does not know the newest types, and a file of another assembly can have the same names.</summary>
    [TestMethod]
    public void OtherFiles()
    {
        var older = s_documentation.Replace("T:Far.Kind\"", "T:Far.OldKind\"").Replace("The access.", "The old access.");
        var json = Describe(File(older)).Json;
        Assert.DoesNotContain("The kind.", json);
        Assert.Contains("The first one.", json);
        Assert.Contains("The old access.", json);

        var other = new DocumentationFile("Other", s_documentation);
        var settings = new DocumentationFile("", s_documentation); // An additional file of the project itself
        Assert.AreEqual(Describe().Json, Describe(other, settings).Json);
        Assert.AreEqual(0, other.Reads + settings.Reads, "The generator reads a file that it does not need");

        // The file system can have another case than the name of the assembly, and the first of two files is used
        Assert.AreEqual(Describe(File(s_documentation)).Json, Describe(new DocumentationFile("LIBRARY", s_documentation), File(older)).Json);
    }

    /// <summary>The file is only read when a type of its assembly is in a contract.</summary>
    [TestMethod]
    public void FileThatIsNotNeeded()
    {
        var file = File(s_documentation);
        OpenRpcTests.Describe(GeneratorHost.Compile("[JsonRpcContract(\"test\", 1)] public interface ITest { Task SetAsync(int x, CancellationToken cancellationToken); }").AddReferences(s_library), file);
        Assert.AreEqual(0, file.Reads);
    }

    /// <summary>Something of the project without a description. A schema has the error JRPC013 for it.</summary>
    [TestMethod]
    public void MissingDescriptionInTheProject()
    {
        const string source = """
            [assembly: JsonRpcAttachment(typeof(Fd), typeof(FdConverter))]
            [assembly: JsonRpcAttachment(typeof(Microsoft.Win32.SafeHandles.SafeFileHandle), typeof(FdConverter))]
            [JsonRpcContract("test", 1, Json = typeof(Json), MaxAttachments = 1)]
            public interface ITest
            {
                Task<State> GetAsync(int first, CancellationToken cancellationToken);
                /// <summary>Has no result, so it needs no description of one. The compiler knows the token.</summary>
                Task SetAsync(CancellationToken cancellationToken);
                /// <summary>Opens it.</summary>
                /// <returns>It.</returns>
                Task<IThing> OpenAsync(CancellationToken cancellationToken);
                /// <summary>The same type again.</summary>
                /// <returns> </returns>
                Task<State?> GetAgainAsync(CancellationToken cancellationToken);
            }
            public sealed record State(int Position, Kind Kind, DayOfWeek Day) { public int Size { get; set; } }
            /// <remarks>No summary.</remarks>
            public enum Kind { One }
            [JsonRpcObject] public interface IThing : IAsyncDisposable { /** <summary>A.</summary> */ Task SetAsync(Fd fd, CancellationToken cancellationToken); }
            public sealed class Fd;
            public sealed class FdConverter : JsonConverter<Fd>
            {
                public override Fd? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => null;
                public override void Write(Utf8JsonWriter writer, Fd value, JsonSerializerOptions options) { }
            }
            [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
            [JsonSerializable(typeof(State))]
            public sealed partial class Json : JsonSerializerContext;
            """;

        const string end = " for the description of the contract";
        CollectionAssert.AreEquivalent(new[]
        {
            "ITest: 'ITest' needs a <summary>" + end,
            "GetAsync: 'ITest.GetAsync' needs a <summary>" + end,
            "GetAsync: 'ITest.GetAsync' needs a <param name=\"first\">" + end,
            "GetAsync: 'ITest.GetAsync' needs a <returns>" + end,
            "GetAgainAsync: 'ITest.GetAgainAsync' needs a <returns>" + end,
            "State: 'State' needs a <summary>" + end,
            "Position: 'State' needs a <param name=\"Position\">" + end,
            "Kind: 'State' needs a <param name=\"Kind\">" + end,
            "Day: 'State' needs a <param name=\"Day\">" + end,
            "Size: 'State.Size' needs a <summary>" + end,
            "Kind: 'Kind' needs a <summary>" + end,
            "One: 'Kind.One' needs a <summary>" + end,
            "IThing: 'IThing' needs a <summary>" + end,
            "SetAsync: 'IThing.SetAsync' needs a <param name=\"fd\">" + end,
            "Fd: 'Fd' needs a <summary>" + end,
        }, GeneratorHost.GetMessages(GeneratorHost.Compile(source)));
    }

    /// <summary>Something of a library that its documentation file does not describe either. The place is the method that uses it.</summary>
    [TestMethod]
    public void MissingDescriptionInALibrary()
    {
        const string end = ": it is in 'Library', whose project must also set GenerateDocumentationFile";
        var compilation = GeneratorHost.Compile(Contract).AddReferences(s_library);

        Assert.IsEmpty(GeneratorHost.GetMessages(compilation, File(s_documentation)));

        CollectionAssert.AreEquivalent(new[]
        {
            "GetAsync: 'Kind.Two' needs a <summary> for the description of the contract" + end,
            "GetNearAsync: 'Base.Value' needs a <summary> for the description of the contract" + end,
        }, GeneratorHost.GetMessages(compilation, File(s_documentation.Replace("F:Far.Kind.Two", "F:Far.Kind.Second").Replace("P:Far.Base`1.Value", "P:Far.Base`1.Old"))));

        var all = GeneratorHost.GetMessages(compilation);
        Assert.HasCount(35, all);
        Assert.IsTrue(all.All(static message => message.EndsWith(end, StringComparison.Ordinal)));
        Assert.Contains("OpenAsync: 'IThing.MoveAsync' needs a <param name=\"distances\"> for the description of the contract" + end, all);
        CollectionAssert.AreEqual(all, GeneratorHost.GetMessages(compilation, File("<doc><mem")));
    }

    /// <summary>The message never stops a build that worked before, but a project can make an error of it.</summary>
    [TestMethod]
    public void SeverityOfAMissingDescription()
    {
        var compilation = GeneratorHost.Compile("[JsonRpcContract(\"test\", 1)] public interface ITest { }");
        Assert.AreEqual(DiagnosticSeverity.Info, GetSeverity(compilation.Options));
        Assert.AreEqual(DiagnosticSeverity.Info, GetSeverity(compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error)));
        Assert.AreEqual(DiagnosticSeverity.Error, GetSeverity(compilation.Options.WithSpecificDiagnosticOptions([new("JRPC017", ReportDiagnostic.Error)])));
        Assert.IsNull(GetSeverity(compilation.Options.WithSpecificDiagnosticOptions([new("JRPC017", ReportDiagnostic.Suppress)])));

        DiagnosticSeverity? GetSeverity(Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions options) =>
            GeneratorHost.CreateDriver().RunGenerators(compilation.WithOptions(options)).GetRunResult().Diagnostics.SingleOrDefault()?.Severity;
    }

    /// <summary>Gives the element of a member, as <c>XmlDocumentationProvider</c> of an IDE does.</summary>
    private sealed class IdeDocumentation(string text) : DocumentationProvider
    {
        private readonly Dictionary<string, string> _members = XElement.Parse(text).Descendants("member").ToDictionary(static member => (string)member.Attribute("name")!, static member => member.ToString());

        protected override string GetDocumentationForSymbol(string documentationMemberID, CultureInfo preferredCulture, CancellationToken cancellationToken = default) => _members.GetValueOrDefault(documentationMemberID, "");

        public override bool Equals(object? obj) => ReferenceEquals(this, obj);

        public override int GetHashCode() => 0;
    }
}
