// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace XenoAtom.JsonRpc.Generators.Tests;

/// <summary>
/// The models, from which the description of a contract is written too.
/// </summary>
[TestClass]
public sealed class ModelTests
{
    private const string Source = """
        /// <summary>A clock,
        /// with a <see cref="State"/>.</summary>
        [JsonRpcContract("sample.clock", 1, Json = typeof(ClockJson))]
        public interface IClock
        {
            /// <summary>Gets <see cref="State.Now"/> for <paramref name="kind"/>, or <see langword="null"/>.</summary>
            /// <param name="kind">Which &lt;one&gt;.</param>
            /// <returns>The <c>state</c>.</returns>
            [MyPermission("Reads the clock", "get", Ask = true, Kinds = new[] { Kind.Two })]
            Task<State?> GetAsync(Kind kind = Kind.Two, List<string?>? names = null, double limit = double.NaN, string text = "a\"b", CancellationToken cancellationToken = default);
            Task SetAsync(Part part, Dictionary<string, Shared> values, CancellationToken cancellationToken);
        }
        /// <summary>The state.</summary>
        /// <param name="Now">The time.</param>
        public sealed record State(DateTimeOffset Now, [property: JsonPropertyName("max")] int? Maximum = 10, Kind Kind = Kind.Two)
        {
            /// <summary>A text.</summary>
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Text { get; set; }
            public required Shared Shared { get; init; }
        }
        public sealed record Shared(int[] Values);
        /// <summary>The kind.</summary>
        [Flags] public enum Kind { One, /** <summary>Not read.</summary> */ [JsonStringEnumMemberName("2nd")] Two }
        [JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
        [JsonDerivedType(typeof(Text), "text"), JsonDerivedType(typeof(Image), 2)]
        public abstract class Part { public int Id { get; set; } }
        public sealed class Text : Part { public string Value { get; set; } = ""; }
        public sealed class Image : Part;
        public sealed class MyPermissionAttribute(string text, string name) : JsonRpcPermissionAttribute(name) { public string Text { get; } = text; public bool Ask { get; set; } public Kind[] Kinds { get; set; } = []; }

        [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
        [JsonSerializable(typeof(State)), JsonSerializable(typeof(Kind)), JsonSerializable(typeof(List<string>)), JsonSerializable(typeof(Part)), JsonSerializable(typeof(Dictionary<string, Shared>))]
        public sealed partial class ClockJson : JsonSerializerContext;
        """;

    private static ContractModel GetModel(DocumentationMode documentation)
    {
        var compilation = GeneratorHost.Compile([Source], documentation);
        GeneratorHost.GenerateValid(compilation);
        var result = GeneratorHost.CreateDriver().RunGenerators(compilation).GetRunResult().Results[0];
        return (ContractModel)result.TrackedSteps[JsonRpcGenerator.ContractStep].Single().Outputs.Single().Value;
    }

    /// <summary>A project without a documentation file has its documentation only as normal comments.</summary>
    [TestMethod]
    [DataRow(DocumentationMode.None)]
    [DataRow(DocumentationMode.Parse)]
    public void Documentation(DocumentationMode documentation)
    {
        var contract = GetModel(documentation);
        var method = contract.Methods[0];

        Assert.AreEqual("A clock, with a State.", contract.Documentation);
        Assert.AreEqual("Gets Now for kind, or null.", method.Documentation);
        Assert.AreEqual("The state.", method.ResultDocumentation);
        Assert.AreEqual("Which <one>.", method.Parameters[0].Documentation);
        Assert.AreEqual("", method.Parameters[1].Documentation);
        var state = GetType(contract, "State");
        Assert.AreEqual("The state.", state.Documentation);
        Assert.AreEqual("The time.", state.Properties.Single(static property => property.Name == "Now").Documentation);
        Assert.AreEqual("A text.", state.Properties.Single(static property => property.Name == "Text").Documentation);
        Assert.AreEqual("The kind.", GetType(contract, "Kind").Documentation);
    }

    /// <summary>The compiler resolves the names only when the project writes its documentation, and the text is the same.</summary>
    [TestMethod]
    [DataRow(DocumentationMode.None)]
    [DataRow(DocumentationMode.Parse)]
    [DataRow(DocumentationMode.Diagnose)]
    public void DocumentationNamesGenericTypes(DocumentationMode documentation)
    {
        const string source = """
            /// <summary><see cref="List{T}"/>, <see cref="Dictionary{TKey, TValue}.Add(TKey, TValue)"/>, <see cref="Dictionary{TKey, TValue}.Enumerator"/>, <see cref="Array.IndexOf{T}(T[], T)"/>, <see cref="System.Int32"/>.</summary>
            [JsonRpcContract("test", 1)] public interface ITest { }
            """;
        var result = GeneratorHost.CreateDriver().RunGenerators(GeneratorHost.Compile([source], documentation)).GetRunResult().Results[0];
        var contract = (ContractModel)result.TrackedSteps[JsonRpcGenerator.ContractStep].Single().Outputs.Single().Value;

        Assert.AreEqual("List, Add, Enumerator, IndexOf, Int32.", contract.Documentation);
    }

    [TestMethod]
    public void Methods()
    {
        var contract = GetModel(DocumentationMode.Parse);
        var method = contract.Methods[0];

        Assert.AreEqual(("GetAsync", "get", "sample.clock/get", ReturnKind.TaskWithResult), (method.Name, method.ShortWireName, method.WireName, method.Return));
        Assert.AreEqual(new TypeReference(TypeShape.Object, "global::State", false, true, null), method.Result);
        Assert.AreEqual(new PermissionModel("sample.clock/get", new[] { new ArgumentModel("text", "\"Reads the clock\""), new ArgumentModel("ask", "true"), new ArgumentModel("kinds", "[\"Two\"]") }.ToEquatableArray()), method.Permission);
        Assert.AreEqual(new ParameterModel("kind", new TypeReference(TypeShape.Enum, "global::Kind", true, false, null), new DefaultValue("(global::Kind)(1)", "\"2nd\""), "Which <one>."), method.Parameters[0]);
        Assert.AreEqual(new ParameterModel("names", new TypeReference(TypeShape.List, "global::System.Collections.Generic.List<string?>", false, true, new TypeReference(TypeShape.String, "string", false, true, null)), new DefaultValue("null", "null"), ""), method.Parameters[1]);
        Assert.AreEqual(new DefaultValue("double.NaN", null), method.Parameters[2].Default);
        Assert.AreEqual("\"a\\\"b\"", method.Parameters[3].Default!.Json);
        Assert.IsNull(contract.Methods[1].Parameters[0].Default);
    }

    [TestMethod]
    public void Types()
    {
        var contract = GetModel(DocumentationMode.Parse);

        CollectionAssert.AreEqual(new[] { "Image", "Kind", "Part", "Shared", "State", "Text" }, contract.Types.Select(static type => type.Name).ToArray());
        CollectionAssert.AreEqual(
            new[] { TypeUsage.Request, TypeUsage.Request | TypeUsage.Answer, TypeUsage.Request, TypeUsage.Request | TypeUsage.Answer, TypeUsage.Answer, TypeUsage.Request },
            contract.Types.Select(static type => type.Usage).ToArray());

        var state = GetType(contract, "State").Properties.ToDictionary(static property => property.Name);
        Assert.AreEqual(("now", true, false, null), Describe(state["Now"]));
        Assert.AreEqual(("max", false, false, "10"), Describe(state["Maximum"]));
        Assert.AreEqual(("kind", false, false, "\"2nd\""), Describe(state["Kind"]));
        Assert.AreEqual(("text", false, true, null), Describe(state["Text"]));
        Assert.AreEqual(("shared", true, false, null), Describe(state["Shared"]));
        Assert.IsTrue(state["Maximum"].Type.CanBeNull);

        var kind = GetType(contract, "Kind");
        Assert.IsTrue(kind.IsFlags);
        CollectionAssert.AreEqual(new[] { "One", "2nd" }, kind.Values.Select(static value => value.JsonName).ToArray());

        var part = GetType(contract, "Part");
        Assert.AreEqual("kind", part.Discriminator);
        CollectionAssert.AreEqual(new[] { new DerivedTypeModel("global::Text", "\"text\""), new DerivedTypeModel("global::Image", "2") }, part.DerivedTypes.ToArray());
        CollectionAssert.AreEqual(new[] { "value", "id" }, GetType(contract, "Text").Properties.Select(static property => property.JsonName).ToArray());

        static (string, bool, bool, string?) Describe(PropertyModel property) => (property.JsonName, property.IsRequired, property.CanBeOmitted, property.DefaultJson);
    }

    [TestMethod]
    public void EqualContractsAreEqual()
    {
        var (first, second) = (GetModel(DocumentationMode.Parse), GetModel(DocumentationMode.Parse));

        Assert.AreNotSame(first, second);
        Assert.AreEqual(first, second);
        Assert.AreEqual(first.GetHashCode(), second.GetHashCode());
        Assert.AreNotEqual(first, first with { Types = first.Types.Skip(1).ToEquatableArray() });
    }

    private static TypeDefinition GetType(ContractModel contract, string name) => contract.Types.Single(type => type.Name == name);
}
