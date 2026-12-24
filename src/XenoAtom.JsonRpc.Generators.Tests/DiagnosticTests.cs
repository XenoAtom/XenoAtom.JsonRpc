// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc.Generators.Tests;

/// <summary>
/// The errors of contracts and methods. Each test marks the place of its errors.
/// </summary>
[TestClass]
public sealed class DiagnosticTests
{
    private const string Token = "CancellationToken cancellationToken";

    [TestMethod]
    [DataRow("")]
    [DataRow(".clock")]
    [DataRow("-clock")]
    [DataRow(":clock")]
    [DataRow("sample:clock")]
    [DataRow("sample clock")]
    [DataRow("sample/clock")]
    [DataRow("größe")]
    public void InvalidNames(string name)
    {
        GeneratorHost.ExpectErrors($$"""[{|JRPC001:JsonRpcContract("{{name}}", 1)|}] public interface IContract { [{|JRPC001:JsonRpcPermission("{{name}}")|}] Task SetAsync({{Token}}); }""");
    }

    [TestMethod]
    public void LengthOfNames()
    {
        GeneratorHost.GenerateValid(GeneratorHost.Compile($$"""[JsonRpcContract("{{new string('a', 128)}}", 1)] public interface IContract { [JsonRpcPermission("{{new string('b', 128)}}")] Task {{new string('c', 128)}}Async({{Token}}); }"""));
        GeneratorHost.ExpectErrors($$"""[{|JRPC001:JsonRpcContract("{{new string('a', 129)}}", 1)|}] public interface IContract { [{|JRPC001:JsonRpcPermission("{{new string('b', 129)}}")|}] Task {|JRPC001:{{new string('c', 129)}}Async|}({{Token}}); }""");
    }

    [TestMethod]
    public void NameOfAMethodHasOnlyAsciiCharacters()
    {
        GeneratorHost.ExpectErrors($$"""[JsonRpcContract("test", 1)] public interface IContract { Task {|JRPC001:GrößeAsync|}({{Token}}); }""");
    }

    [TestMethod]
    [DataRow("0")]
    [DataRow("-1")]
    [DataRow("1, Minor = -1")]
    public void InvalidVersions(string version)
    {
        GeneratorHost.ExpectErrors($$"""[{|JRPC001:JsonRpcContract("test", {{version}})|}] public interface IContract { }""");
    }

    [TestMethod]
    public void DerivedAttributeNeedsTheNamesOfTheParameters()
    {
        var messages = GeneratorHost.ExpectErrors($$"""
            [{|JRPC001:MyContract("test")|}] public interface IContract { [{|JRPC001:MyPermission("set")|}] Task SetAsync({{Token}}); }
            public sealed class MyContractAttribute(string name) : JsonRpcContractAttribute(name, 1);
            public sealed class MyPermissionAttribute(string text) : JsonRpcPermissionAttribute(text);
            """);
        Assert.Contains("'version'", messages[0]);
        Assert.Contains("'name'", messages[1]);
    }

    /// <summary>The first class is the attribute of Melody. The errors of a contract come where it uses an attribute.</summary>
    [TestMethod]
    [DataRow("public sealed class MyContractAttribute(string name, int version) : JsonRpcContractAttribute(name, version);")]
    [DataRow("public sealed class MyContractAttribute(int version, string name) : JsonRpcContractAttribute(version: (version), name: name!) { public string Team { get; set; } = name; }")]
    [DataRow("public class MyContractAttribute : JsonRpcContractAttribute { public MyContractAttribute(string name) : this(name, 1) { } public MyContractAttribute(string name, int version) : base(name, version) => Team = name; public string Team { get; set; } }")]
    [DataRow("public class MyContractAttribute(string name, Versions version) : JsonRpcContractAttribute(name, (int)version); public enum Versions { One = 1 }")]
    [DataRow("public abstract class BaseAttribute(string name, int version) : JsonRpcContractAttribute(name, version); public sealed class MyContractAttribute(string name, int version, string team) : BaseAttribute(name, version) { public string Team => team; }")]
    [DataRow("public sealed class MyPermissionAttribute(string text, string name) : JsonRpcPermissionAttribute(name) { public string Text { get; } = text; public string Version { get; set; } = text + name; }")]
    [DataRow("public sealed class OtherAttribute(string name, int version) : Attribute { public string Name => name + version; }")]
    [DataRow("public class Named(string name) { public string Name => name; } public sealed class OtherAttribute(string name) : Named(name + 1);")]
    public void DerivedAttributeThatPassesItsParameters(string source)
    {
        GeneratorHost.ExpectErrors(source);
    }

    [TestMethod]
    [DataRow("public sealed class MyContractAttribute(string name, int version) : JsonRpcContractAttribute({|JRPC001:\"acme.\" + name|}, version);")]
    [DataRow("public sealed class MyContractAttribute(string name, int version) : JsonRpcContractAttribute({|JRPC001:version: 2|}, {|JRPC001:name: name.Trim()|});")]
    [DataRow("public sealed class MyContractAttribute(string name, string version) : JsonRpcContractAttribute({|JRPC001:version|}, {|JRPC001:name.Length|});")]
    [DataRow("public sealed class MyContract(string name, int version) : JsonRpcContractAttribute({|JRPC001:$\"acme.{name}\"|}, version);")]
    [DataRow("public sealed class MyContractAttribute : JsonRpcContractAttribute { public MyContractAttribute(string name, int version) : base({|JRPC001:name += \"a\"|}, version) { } }")]
    [DataRow("public sealed class MyContractAttribute : JsonRpcContractAttribute { public MyContractAttribute(string name, int version) : base(name, version) { } public MyContractAttribute(string name, bool isNew) : this({|JRPC001:name + \"a\"|}, 1) { } }")]
    [DataRow("public abstract class BaseAttribute(string team) : JsonRpcContractAttribute(\"acme.\" + team, 1); public sealed class MyContractAttribute({|JRPC001:string name|}, {|JRPC001:int version|}) : BaseAttribute(name) { public int V => version; }")]
    [DataRow("public abstract class BaseAttribute() : JsonRpcContractAttribute(\"acme\", 1); public sealed class MyContractAttribute : BaseAttribute { public MyContractAttribute({|JRPC001:string name|}, {|JRPC001:int version|}) { } }")]
    [DataRow("public class BaseAttribute<T>(string name, int version) : JsonRpcContractAttribute(name, version); public sealed class MyContract(string name, int version) : BaseAttribute<int>({|JRPC001:name + 1|}, version);")]
    [DataRow("public sealed class MyPermissionAttribute(string name) : JsonRpcPermissionAttribute({|JRPC001:\"acme.\" + name|});")]
    public void DerivedAttributeThatChangesItsParameters(string source)
    {
        var messages = GeneratorHost.ExpectErrors(source);
        foreach (var message in messages) Assert.Contains("unchanged", message);
    }

    [TestMethod]
    public void DerivedAttributeThatSetsAProperty()
    {
        var messages = GeneratorHost.ExpectErrors("""
            public sealed class MyContractAttribute : JsonRpcContractAttribute
            {
                public MyContractAttribute(string name, int version) : base(name, version)
                {
                    {|JRPC001:Minor = 2|};
                    if (version > 1) {|JRPC001:this.Json = typeof(string)|};
                    {|JRPC001:MaxAttachments += 1|};
                    Team = name;
                }

                public string Team { get; set; }
            }
            """);
        Assert.Contains("'Minor'", messages[0]);
        Assert.Contains("'Json'", messages[1]);
        Assert.Contains("'MaxAttachments'", messages[2]);
    }

    [TestMethod]
    public void DerivedAttributeConstructorsInAnotherPartialDeclaration()
    {
        var messages = GeneratorHost.ExpectErrors("""
            public sealed partial class MyContractAttribute : JsonRpcContractAttribute;
            """, """
            public sealed partial class MyContractAttribute
            {
                public MyContractAttribute(string name, int version) : base({|JRPC001:"prefix." + name|}, version)
                {
                    {|JRPC001:Minor = 2|};
                    {|JRPC001:MaxAttachments++|};
                }
            }
            """);
        Assert.Contains("unchanged", messages[0]);
        Assert.Contains("'Minor'", messages[1]);
        Assert.Contains("'MaxAttachments'", messages[2]);
    }

    [TestMethod]
    [DataRow("using Base = XenoAtom.JsonRpc.JsonRpcContractAttribute; public sealed class MyContractAttribute(string name, int version) : Base({|JRPC001:\"prefix.\" + name|}, version);")]
    [DataRow("namespace Acme { public class BaseAttribute<T>(string name, int version) : JsonRpcContractAttribute(name, version); } public sealed class MyContract(string name, int version) : Acme.BaseAttribute<int>({|JRPC001:\"prefix.\" + name|}, version);")]
    public void DerivedAttributeBaseCanBeAliasedOrQualified(string source)
    {
        Assert.Contains("unchanged", GeneratorHost.ExpectErrors(source).Single());
    }

    [TestMethod]
    public void TwoMethodsWithTheSameName()
    {
        GeneratorHost.ExpectErrors($$"""
            [JsonRpcContract("test", 1)]
            public interface IContract
            {
                Task GetAsync({{Token}});
                Task {|JRPC002:Get|}({{Token}});
                Task {|JRPC002:GetAsync|}(int id, {{Token}});
                Task Url({{Token}});
                Task {|JRPC002:URL|}({{Token}});
            }
            """);
    }

    /// <summary>Their descriptions would have the same file name, on Windows also when only upper and lower case differ.</summary>
    [TestMethod]
    [DataRow("sample.clock", 2, "sample.clock", 2)]
    [DataRow("sample.clock", 1, "Sample.Clock", 1)]
    [DataRow("sample.clock", 2, "sample.clock.v2", 1)]
    public void ContractsWithTheSameName(string name, int version, string otherName, int otherVersion)
    {
        var messages = GeneratorHost.ExpectErrors(
            $$"""namespace A { [JsonRpcContract("{{name}}", {{version}})] public interface {|JRPC002:IFirst|} { Task SetAsync({{Token}}); } }""",
            $$"""public static class Outer { [JsonRpcContract("{{otherName}}", {{otherVersion}})] internal interface {|JRPC002:@event|} { } }""");

        Assert.Contains(version == 1 ? $"'{name}'" : $"'{name}.v{version}'", messages[0]);
    }

    [TestMethod]
    public void VersionsOfAContractAreSeveralContracts()
    {
        Assert.HasCount(2, GeneratorHost.GenerateValid(GeneratorHost.Compile("""[JsonRpcContract("sample.clock", 1)] public interface IOne { } [JsonRpcContract("sample.clock", 2)] public interface ITwo { }""")));
    }

    [TestMethod]
    public void WhatIsNotPossibleInAContract()
    {
        GeneratorHost.ExpectErrors($$"""
            [JsonRpcContract("test", 1)]
            public unsafe interface IContract
            {
                int {|JRPC003:Property|} { get; }
                int {|JRPC003:this|}[int index] { get; }
                event Action {|JRPC003:Event|};
                Task {|JRPC003:GenericAsync|}<T>({{Token}});
                Task RefAsync(ref int {|JRPC003:value|}, {{Token}});
                Task OutAsync(out int {|JRPC003:value|}, {{Token}});
                Task InAsync(in int {|JRPC003:value|}, {{Token}});
                void {|JRPC003:Nothing|}({{Token}});
                int {|JRPC003:Number|}({{Token}});
                Task<int>[] {|JRPC003:Tasks|}({{Token}});
                ref Task {|JRPC003:RefTask|}({{Token}});
                static Task {|JRPC003:StaticAsync|}({{Token}}) => Task.CompletedTask;
                static abstract Task {|JRPC003:StaticAbstractAsync|}({{Token}});
                Task {|JRPC003:BodyAsync|}({{Token}}) => Task.CompletedTask;
                protected Task {|JRPC003:ProtectedAsync|}({{Token}});
                Task {|JRPC003:ManyAsync|}({{string.Join(", ", Enumerable.Range(0, 33).Select(static i => $"int p{i}"))}}, {{Token}});
                Task DefaultAsync(string {|JRPC003:text|} = null!, {{Token}} = default);
                [Deadline(0)] Task {|JRPC003:ZeroAsync|}({{Token}});
                [Deadline(double.NaN)] Task {|JRPC003:NaNAsync|}({{Token}});
                [Deadline(1e300)] Task {|JRPC003:EndlessAsync|}({{Token}});
                [JsonRpcPermission("one"), OtherPermission("two")] Task {|JRPC003:PermissionsAsync|}({{Token}});
            }
            public sealed class OtherPermissionAttribute(string name) : JsonRpcPermissionAttribute(name);
            """);
    }

    [TestMethod]
    public void DefaultValueThatTheEnumDoesNotHave()
    {
        var errors = GeneratorHost.ExpectErrors($$"""
            [JsonRpcContract("test", 1, Json = typeof(Json))]
            public interface IContract
            {
                Task OneAsync(Kind {|JRPC003:kind|} = (Kind)7, Kind? {|JRPC003:optional|} = (Kind)7, Kind {|JRPC003:zero|} = default, Kind? none = null, Kind one = Kind.One, {{Token}} = default);
                Task FlagsAsync(Access {|JRPC003:access|} = (Access)9, Access none = 0, Access both = Access.A | Access.B, {{Token}} = default);
            }
            public enum Kind { One = 1, Two }
            [Flags] public enum Access { A = 3, B = 6 }
            [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
            [JsonSerializable(typeof(Kind)), JsonSerializable(typeof(Access))]
            public sealed partial class Json : JsonSerializerContext;
            """);
        Assert.Contains("does not have its default value", errors[0]);
    }

    [TestMethod]
    [DataRow("[JsonRpcContract(\"test\", 1)] public interface {|JRPC003:IContract|}<T> { }")]
    [DataRow("public class Outer<T> { [JsonRpcContract(\"test\", 1)] public interface {|JRPC003:IContract|} { } }")]
    [DataRow("[JsonRpcContract(\"test\", 1)] public interface {|JRPC003:IContract|} : IDisposable { }")]
    [DataRow("public class Outer { [JsonRpcContract(\"test\", 1)] private interface {|JRPC003:IContract|} { } }")]
    [DataRow("public class Outer { private class Inner { [JsonRpcContract(\"test\", 1)] public interface {|JRPC003:IContract|} { } } }")]
    [DataRow("[JsonRpcContract(\"test\", 1)] file interface {|JRPC003:IContract|} { }")]
    [DataRow("[JsonRpcContract(\"test\", 1, MaxAttachments = -1)] public interface {|JRPC003:IContract|} { }")]
    [DataRow("[JsonRpcContract(\"test\", 1), Other(\"test\", 1)] public interface {|JRPC003:IContract|} { } public class OtherAttribute(string name, int version) : JsonRpcContractAttribute(name, version);")]
    public void InterfacesThatCannotBeAContract(string source) => GeneratorHost.ExpectErrors(source);

    [TestMethod]
    public void CancellationTokenIsLastAndRequired()
    {
        GeneratorHost.ExpectErrors($$"""
            [JsonRpcContract("test", 1)]
            public interface IContract
            {
                Task {|JRPC004:NoneAsync|}();
                Task {|JRPC004:MissingAsync|}(int id);
                Task {|JRPC004:FirstAsync|}(CancellationToken {|JRPC004:first|}, int id);
                Task TwoAsync(CancellationToken {|JRPC004:first|}, CancellationToken second);
                Task {|JRPC004:NullableAsync|}(CancellationToken? {|JRPC005:token|});
            }
            """);
    }

    [TestMethod]
    public void OneWayHasNoResult()
    {
        GeneratorHost.ExpectErrors($$"""
            [JsonRpcContract("test", 1)]
            public interface IContract
            {
                [OneWay] Task<int> {|JRPC010:TaskAsync|}({{Token}});
                [OneWay] ValueTask<int> {|JRPC010:ValueTaskAsync|}({{Token}});
                [OneWay] IAsyncEnumerable<int> {|JRPC010:StreamAsync|}({{Token}});
                [OneWay] Task ValidAsync({{Token}});
            }
            """);
    }

    [TestMethod]
    public void MissingSerializableGivesTheExactLine()
    {
        var (_, diagnostics, files) = GeneratorHost.Generate(GeneratorHost.Compile($$"""
            using Sample.Types;
            namespace Sample
            {
                [JsonRpcContract("test", 1, Json = typeof(Contexts.ClockJson))]
                public interface IContract
                {
                    Task<ClockState> GetAsync(ClockState state, Kind? kind, Kind other, {{Token}});
                    Task<Dictionary<string, ClockState?>> ListAsync(List<ClockState?> states, Outer.Item[] items, {{Token}});
                }
            }
            namespace Sample.Types
            {
                public sealed record ClockState(int Value);
                public enum Kind { One }
                public static class Outer { public sealed record Item(int Value); }
            }
            namespace Contexts
            {
                using Sample.Types;
                {{GeneratorHost.ContextOptions}}
                [JsonSerializable(typeof(int))]
                public sealed partial class ClockJson : JsonSerializerContext;
            }
            """));

        string[] types = ["ClockState", "Kind", "Dictionary<string, ClockState>", "List<ClockState>", "Outer.Item[]"];
        Assert.IsEmpty(files);
        Assert.HasCount(types.Length, diagnostics, string.Join("\n", diagnostics.Select(static diagnostic => diagnostic.ToString())));
        foreach (var type in types)
        {
            var diagnostic = diagnostics.SingleOrDefault(diagnostic => diagnostic.GetMessage().Contains($"add [JsonSerializable(typeof({type}))] to 'Contexts.ClockJson'", StringComparison.Ordinal));
            Assert.IsNotNull(diagnostic, string.Join("\n", diagnostics.Select(static diagnostic => diagnostic.ToString())));
            Assert.AreEqual("JRPC007", diagnostic.Id);
            Assert.AreEqual(21, diagnostic.Location.GetLineSpan().StartLinePosition.Line);
        }
    }

    [TestMethod]
    public void MissingContextIsNamedInTheMessage()
    {
        var messages = GeneratorHost.ExpectErrors($$"""
            [{|JRPC007:JsonRpcContract("test", 1)|}]
            public interface IContract { Task<List<State>> GetAsync(State? state, {{Token}}); }
            public sealed record State(int Value);
            """);
        Assert.Contains("set Json = typeof(...)", messages[0]);
        Assert.Contains("[JsonSerializable(typeof(State))]", messages[0]);
        Assert.Contains("[JsonSerializable(typeof(System.Collections.Generic.List<State>))]", messages[0]);
    }

    [TestMethod]
    [DataRow("public class Json { }")]
    [DataRow("public class Outer { private sealed partial class Json : JsonSerializerContext; }", "Outer.Json")]
    public void ContextMustBeUsable(string context, string name = "Json")
    {
        // The accessibility is also an error of the compiler
        GeneratorHost.ExpectErrors($$"""[{|JRPC007:JsonRpcContract("test", 1, Json = typeof({{name}}))|}] public interface IContract { Task SetAsync(State state, {{Token}}); } public sealed record State(int Value); {{context}}""");
    }

    [TestMethod]
    [DataRow("", "CamelCase")]
    [DataRow("[JsonSourceGenerationOptions(UseStringEnumConverter = true)]", "CamelCase")]
    [DataRow("[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, UseStringEnumConverter = true)]", "CamelCase")]
    [DataRow("[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]", "UseStringEnumConverter")]
    [DataRow("[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true, IncludeFields = true)]", "IncludeFields")]
    [DataRow("[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true, IgnoreReadOnlyProperties = true)]", "IgnoreReadOnlyProperties")]
    [DataRow("[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]", "DefaultIgnoreCondition")]
    [DataRow("[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true, GenerationMode = JsonSourceGenerationMode.Serialization)]", "GenerationMode")]
    public void SettingsOfTheContext(string options, string expected)
    {
        // Without any settings, an enum would be a second error
        var type = options.Length == 0 ? "int" : "Kind";
        var source = $$"""
            [JsonRpcContract("test", 1, Json = typeof(Json))]
            public interface IContract { Task SetAsync(State state, {{Token}}); }
            public sealed record State({{type}} Kind);
            public enum Kind { One }
            {{options}}
            [JsonSerializable(typeof(State))]
            public sealed partial class {|JRPC008:Json|} : JsonSerializerContext;
            """;
        Assert.Contains(expected, GeneratorHost.ExpectErrors(source).Single());
    }

    [TestMethod]
    public void SettingsOfTheContextThatAreAccepted()
    {
        GeneratorHost.GenerateValid(GeneratorHost.Compile($$"""
            [JsonRpcContract("test", 1, Json = typeof(Json))]
            public interface IContract { Task SetAsync(State state, {{Token}}); }
            public sealed record State(Kind Kind);
            [JsonConverter(typeof(JsonStringEnumConverter<Kind>))] public enum Kind { One }
            [JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
            [JsonSerializable(typeof(State))]
            public sealed partial class Json : JsonSerializerContext;
            """));
    }

    [TestMethod]
    public void AttachmentsNeedMaxAttachments()
    {
        GeneratorHost.ExpectErrors($$"""
            [assembly: JsonRpcAttachment(typeof(Fd), typeof(FdConverter))]
            [JsonRpcContract("test", 1, Json = typeof(Json))]
            public interface IContract
            {
                Task SetAsync(Fd {|JRPC009:file|}, {{Token}});
                Task<Entry> GetAsync({{Token}});
            }
            public sealed class Entry { public Fd? {|JRPC009:File|} { get; set; } }
            public sealed class Fd : IDisposable { public void Dispose() { } }
            public sealed class FdConverter : JsonConverter<Fd>
            {
                public override Fd? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => null;
                public override void Write(Utf8JsonWriter writer, Fd value, JsonSerializerOptions options) { }
            }
            {{GeneratorHost.ContextOptions}}
            [JsonSerializable(typeof(Entry))]
            public sealed partial class Json : JsonSerializerContext;
            """);
    }

    [TestMethod]
    [DataRow("public class FdConverter { }")]
    [DataRow("public abstract class FdConverter : JsonConverter<Fd> { }")]
    [DataRow("public abstract class Base<T> : JsonConverter<T> { public override T? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => default; public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) { } } public class FdConverter(int value) : Base<Fd> { public int Value => value; }")]
    [DataRow("public abstract class Base<T> : JsonConverter<T> { public override T? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => default; public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) { } } public class FdConverter : Base<string> { }")]
    public void ConverterOfAnAttachmentMustFit(string converter)
    {
        GeneratorHost.ExpectErrors($$"""
            [assembly: {|JRPC009:JsonRpcAttachment(typeof(Fd), typeof(FdConverter))|}]
            [JsonRpcContract("test", 1, MaxAttachments = 1)]
            public interface IContract { Task SetAsync(Fd one, Fd two, {{Token}}); }
            public sealed class Fd : IDisposable { public void Dispose() { } }
            {{converter}}
            """);
    }

    [TestMethod]
    public void ErrorOfTwoContractsIsReportedOnce()
    {
        GeneratorHost.ExpectErrors($$"""
            [JsonRpcContract("one", 1, Json = typeof(Json))] public interface IOne { Task SetAsync(State state, {{Token}}); }
            [JsonRpcContract("two", 1, Json = typeof(Json))] public interface ITwo { Task SetAsync(State state, {{Token}}); }
            public sealed class State { public object {|JRPC005:Value|} { get; set; } = ""; }
            {{GeneratorHost.ContextOptions}}
            [JsonSerializable(typeof(State))]
            public sealed partial class Json : JsonSerializerContext;
            """);
    }

    /// <summary>An IDE gives the source of another project that it has open, so the context has syntax that does not belong to this one.</summary>
    [TestMethod]
    public void ContextOfAProjectThatIsOpen()
    {
        var library = GeneratorHost.Generate(GeneratorHost.Compile(GeneratorHost.ContextOptions + " [JsonSerializable(typeof(int))] public sealed partial class FarJson : JsonSerializerContext;").WithAssemblyName("Library")).Output;

        var message = GeneratorHost.ExpectErrors([library.ToMetadataReference()], $$"""[{|JRPC007:JsonRpcContract("test", 1, Json = typeof(FarJson))|}] public interface IContract { Task SetAsync(State state, {{Token}}); } public sealed record State(int Value);""").Single();

        Assert.Contains("add [JsonSerializable(typeof(State))] to 'FarJson'", message);
    }

    [TestMethod]
    public void OtherContractsAreStillGenerated()
    {
        var (_, diagnostics, files) = GeneratorHost.Generate(GeneratorHost.Compile($$"""
            [JsonRpcContract("one", 1)] public interface IOne { Task SetAsync(object state, {{Token}}); }
            [JsonRpcContract("two", 1)] public interface ITwo { Task SetAsync(int state, {{Token}}); }
            """));
        Assert.HasCount(1, diagnostics);
        CollectionAssert.AreEqual(new[] { "ITwo.g.cs" }, files.Keys);
    }
}
