// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Reflection;
using System.Text.Json;
using XenoAtom.JsonRpc.Build;

namespace XenoAtom.JsonRpc.Generators.Tests;

/// <summary>
/// Contracts whose methods return objects with a connection of their own.
/// </summary>
[TestClass]
public sealed class ObjectTests
{
    private const string Token = "CancellationToken cancellationToken";

    /// <summary>A contract, and an attribute for objects as another library can have it.</summary>
    private const string Contract = $$"""
        namespace Shop;

        public sealed class OwnObjectAttribute : JsonRpcObjectAttribute;

        /// <summary>A display.</summary>
        [JsonRpcContract("test.display", 2, Minor = 3, MaxAttachments = 1, Json = typeof(DisplayJson))]
        public interface IDisplay
        {
            /// <summary>Creates a surface.</summary>
            /// <returns>The surface.</returns>
            Task<ISurface> CreateAsync(Size size, CancellationToken cancellationToken = default);
            ValueTask<ISurface?> FindAsync(string name, CancellationToken cancellationToken);
            Task<Outer.IClipboard?> GetClipboardAsync(CancellationToken cancellationToken);
            Task<Size> GetSizeAsync(CancellationToken cancellationToken);
        }

        /// <summary>One surface.</summary>
        [OwnObject]
        public interface ISurface : IAsyncDisposable
        {
            /// <summary>Shows an image.</summary>
            [OneWay] Task PresentAsync(int image, Kind? kind = Kind.Fast, CancellationToken cancellationToken = default);
            [JsonRpcPermission("resize")] ValueTask<Size> ResizeAsync(Size size, CancellationToken cancellationToken);
            IAsyncEnumerable<Kind> ReadAsync(int count, CancellationToken cancellationToken);
            Task<ISurface> CreateChildAsync(CancellationToken cancellationToken);
            Task<Outer.IClipboard> GetClipboardAsync(CancellationToken cancellationToken);
        }

        public static class Outer
        {
            // It has no methods, and its name is one of the generated code.
            [JsonRpcObject] public interface IClipboard : IAsyncDisposable;
        }

        public sealed record Size(int Width, int Height);
        public enum Kind { Fast, Exact }

        {{GeneratorHost.ContextOptions}}
        [JsonSerializable(typeof(Size)), JsonSerializable(typeof(Kind))]
        public sealed partial class DisplayJson : JsonSerializerContext;
        """;

    /// <summary>Services that write what happens, and a program that uses them.</summary>
    private const string Program = """
        namespace Shop;

        public sealed class Display(List<string> log) : IDisplay
        {
            private int _count;

            public Task<ISurface> CreateAsync(Size size, CancellationToken cancellationToken) => Task.FromResult(Create(size));
            public ValueTask<ISurface?> FindAsync(string name, CancellationToken cancellationToken) => new(name == "none" ? null : Create(new Size(1, 1)));
            public Task<Outer.IClipboard?> GetClipboardAsync(CancellationToken cancellationToken) => Task.FromResult<Outer.IClipboard?>(null);
            public Task<Size> GetSizeAsync(CancellationToken cancellationToken) => Task.FromResult(new Size(7, 8));
            public ISurface Create(Size size) => new Surface(this, ++_count, size);
            public void Log(string text) { lock (log) log.Add(text); }
        }

        public sealed class Surface(Display display, int id, Size size) : ISurface, Outer.IClipboard
        {
            public Task PresentAsync(int image, Kind? kind, CancellationToken cancellationToken) { display.Log($"{id} present {image} {kind}"); return Task.CompletedTask; }
            public ValueTask<Size> ResizeAsync(Size other, CancellationToken cancellationToken) { var old = size; size = other; return new(old); }
            public async IAsyncEnumerable<Kind> ReadAsync(int count, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken) { for (var i = 0; i < count; i++) { await Task.Yield(); yield return (Kind)(i % 2); } }
            public Task<ISurface> CreateChildAsync(CancellationToken cancellationToken) => Task.FromResult(display.Create(size));
            public Task<Outer.IClipboard> GetClipboardAsync(CancellationToken cancellationToken) => Task.FromResult<Outer.IClipboard>(this);
            public ValueTask DisposeAsync() { display.Log($"{id} disposed"); return default; }
        }

        public static class Program
        {
            public static async Task<List<string>> RunAsync()
            {
                var log = new List<string>();
                var (one, two) = JsonRpcMemoryTransport.CreatePair(1, static item => item);
                var service = new JsonRpcConnection(one, new JsonRpcOptions { CreateObjectPair = static () => JsonRpcMemoryTransport.CreateObjectPair(1, static item => item) });
                service.Serve<IDisplay>(new Display(log));
                service.Start();
                var connection = new JsonRpcConnection(two, new JsonRpcOptions { OpenObject = JsonRpcMemoryTransport.OpenObject });
                connection.Start();
                var display = connection.GetClient<IDisplay>();

                ISurface child;
                await using (var surface = await display.CreateAsync(new Size(1, 2), default))
                {
                    await surface.PresentAsync(5, cancellationToken: default);
                    await surface.PresentAsync(6, null, default);
                    var old = await surface.ResizeAsync(new Size(3, 4), default);
                    var kinds = new List<Kind>();
                    await foreach (var kind in surface.ReadAsync(3, default)) kinds.Add(kind);
                    child = await surface.CreateChildAsync(default);
                    var size = await child.ResizeAsync(new Size(5, 6), default);
                    await child.PresentAsync(7, Kind.Exact, default);
                    size = await child.ResizeAsync(size, default);
                    lock (log) log.Add($"{old} {size} {string.Join(",", kinds)}");
                    await (await surface.GetClipboardAsync(default)).DisposeAsync();
                }
                var found = await display.FindAsync("a", default);
                var last = $"{found is not null} {await display.FindAsync("none", default) is null} {await display.GetClipboardAsync(default) is null} {await display.GetSizeAsync(default)}";
                lock (log) log.Add(last);
                await connection.CloseAsync();
                await service.Completion;
                return log;
            }
        }
        """;

    [TestMethod]
    public async Task GeneratedCodeRuns()
    {
        GeneratorHost.GenerateValid(GeneratorHost.Compile(Contract, Program), out var output);
        using var stream = new MemoryStream();
        var result = output.Emit(stream);
        Assert.IsTrue(result.Success, string.Join("\n", result.Diagnostics));
        var program = Assembly.Load(stream.ToArray()).GetType("Shop.Program", throwOnError: true)!;
        var log = await ((Task<List<string>>)program.GetMethod("RunAsync")!.Invoke(null, null)!).WaitAsync(TimeSpan.FromSeconds(30));

        // The clipboard and the first surface are the same instance, and each connection disposes what it serves.
        CollectionAssert.AreEquivalent(
            new[]
            {
                "1 present 5 Fast", "1 present 6 ", "2 present 7 Exact", "Size { Width = 1, Height = 2 } Size { Width = 5, Height = 6 } Fast,Exact,Fast",
                "1 disposed", "1 disposed", "2 disposed", "3 disposed", "True True True Size { Width = 7, Height = 8 }",
            },
            log, string.Join("\n", log));
    }

    [TestMethod]
    public void ParametersCannotHideObjectMetadata()
    {
        GeneratorHost.GenerateValid(GeneratorHost.Compile($$"""
            [JsonRpcContract("test", 1, MaxAttachments = 1)]
            public interface ITest
            {
                Task<IThing> OpenAsync(int Object_thing, int Object_thing_2, {{Token}});
            }
            [JsonRpcObject]
            public interface IThing : IAsyncDisposable
            {
                ValueTask<IThing?> OpenAsync(string Object_thing, {{Token}});
            }
            """));
    }

    [TestMethod]
    public void ObjectMetadataCannotHaveTheNameOfItsContractClass()
    {
        GeneratorHost.GenerateValid(GeneratorHost.Compile($$"""
            [JsonRpcContract("test", 1, MaxAttachments = 1)]
            public interface IObject_thing
            {
                Task<IThingContract> OpenAsync({{Token}});
                Task<IThingContract_2> OpenOtherAsync({{Token}});
            }
            [JsonRpcObject]
            public interface IThingContract : IAsyncDisposable;
            [JsonRpcObject]
            public interface IThingContract_2 : IAsyncDisposable;
            """));
    }

    [TestMethod]
    public void NamesAndFlags()
    {
        var file = GeneratorHost.GenerateValid(GeneratorHost.Compile(Contract)).Single().Value.Replace("global::XenoAtom.JsonRpc.Generated.", "");
        Assert.Contains("new(\"test.display.v2/create\", JsonRpcMethodFlags.Object, \"size\") { MaxAttachments = 1 };", file);
        Assert.Contains("new(\"test.display.v2/find\", JsonRpcMethodFlags.NullableResult | JsonRpcMethodFlags.Object, \"name\") { MaxAttachments = 1 };", file);
        Assert.Contains("new(\"test.display.v2/surface.present\", JsonRpcMethodFlags.OneWay, \"image\", \"kind\") { MaxAttachments = 1, OptionalParameters = 0b10 };", file);

        // A permission is one of the contract, also for a method of an object.
        Assert.Contains("new(\"test.display.v2/surface.resize\", JsonRpcMethodFlags.None, \"size\") { Permission = \"test.display/resize\", MaxAttachments = 1 };", file);

        // Only the contract is registered.
        Assert.AreEqual(1, file.Split("ModuleInitializer").Length - 1);
        Assert.AreEqual(1, file.Split(".Register(new ").Length - 1);
    }

    [TestMethod]
    public void ObjectOfAnotherProject()
    {
        var library = GeneratorHost.CompileLibrary("[JsonRpcObject] public interface IThing : IAsyncDisposable { Task<int> GetAsync(CancellationToken cancellationToken); } [JsonRpcObject] public interface IBroken : IAsyncDisposable { Task<object> GetAsync(CancellationToken cancellationToken); } [JsonRpcObject] public interface IWithoutBase { }");
        var file = GeneratorHost.GenerateValid(GeneratorHost.Compile($$"""[JsonRpcContract("test", 1, MaxAttachments = 1)] public interface ITest { Task<IThing> GetAsync({{Token}}); }""").AddReferences(library)).Single().Value;
        Assert.Contains("\"test/thing.get\"", file);

        // Its errors are at the method that returns it.
        GeneratorHost.ExpectErrors([library], $$"""[JsonRpcContract("test", 1, MaxAttachments = 1)] public interface ITest { Task<IBroken> {|JRPC005:OneAsync|}({{Token}}); Task<IWithoutBase> {|JRPC011:TwoAsync|}({{Token}}); }""");
    }

    [TestMethod]
    public void OnlyAMethodCanReturnAnObject()
    {
        var errors = GeneratorHost.ExpectErrors($$"""
            [JsonRpcContract("test", 1, MaxAttachments = 1, Json = typeof(Json))]
            public interface ITest
            {
                Task SetAsync(IThing {|JRPC011:thing|}, List<IThing?> {|JRPC011:things|}, {{Token}});
                Task<IThing[]> {|JRPC011:ArrayAsync|}({{Token}});
                Task<Dictionary<string, IThing>> {|JRPC011:DictionaryAsync|}({{Token}});
                IAsyncEnumerable<IThing> {|JRPC011:StreamAsync|}({{Token}});
                Task<Holder> GetAsync({{Token}});
                IThing {|JRPC003:Open|}({{Token}});
                [OneWay] Task<IThing> {|JRPC010:NotifyAsync|}({{Token}});
            }
            [JsonRpcObject] public interface IThing : IAsyncDisposable { }
            public sealed class Holder { public IThing? {|JRPC011:Thing|} { get; set; } }
            {{GeneratorHost.ContextOptions}}
            [JsonSerializable(typeof(Holder))]
            public sealed partial class Json : JsonSerializerContext;
            """);
        Assert.AreEqual("'IThing' is an object with a connection of its own: only a method can return it, as Task<T> or ValueTask<T>", errors[0]);
    }

    [TestMethod]
    [DataRow("[JsonRpcObject] public interface {|JRPC011:IThing|} { }", "Task<IThing> GetAsync")]
    [DataRow("[JsonRpcObject] public interface {|JRPC011:IThing|} : IDisposable { }", "Task<IThing> GetAsync")]
    [DataRow("[JsonRpcObject] public interface {|JRPC011:IThing|} : IAsyncDisposable, IDisposable { }", "Task<IThing> GetAsync")]
    [DataRow("public interface IBase : IAsyncDisposable { } [JsonRpcObject] public interface {|JRPC011:IThing|} : IBase { }", "Task<IThing> GetAsync")]
    [DataRow("[JsonRpcObject] public interface {|JRPC011:IThing|}<T> : IAsyncDisposable { }", "Task<IThing<int>> GetAsync")]
    [DataRow("[JsonRpcObject] public interface {|JRPC011:IThing|}<T> : IAsyncDisposable { Task<IThing<List<T>>> GetAsync(CancellationToken cancellationToken); }", "Task<IThing<int>> GetAsync")]
    [DataRow("public interface IThing : IAsyncDisposable { }", "Task<IThing> {|JRPC005:GetAsync|}")]
    [DataRow("[JsonRpcObject] public interface IThing : IAsyncDisposable { } namespace Other { [JsonRpcObject] public interface {|JRPC011:Thing|} : IAsyncDisposable { } }", "Task<IThing> OneAsync(CancellationToken cancellationToken); Task<Other.Thing> GetAsync")]
    [DataRow("[JsonRpcObject] public interface IThing : IAsyncDisposable { int {|JRPC003:Size|} { get; } Task {|JRPC004:RunAsync|}(); Task<object> {|JRPC005:GetAsync|}(CancellationToken token); Task {|JRPC002:GetAsync|}(int id, CancellationToken token); }", "Task<IThing> GetAsync")]
    public void ObjectsThatAreNotPossible(string types, string method)
        => GeneratorHost.ExpectErrors($$"""[JsonRpcContract("test", 1, MaxAttachments = 1)] public interface ITest { {{method}}({{Token}}); } {{types}}""");

    [TestMethod]
    public void ObjectNeedsAttachments()
    {
        var errors = GeneratorHost.ExpectErrors($$"""[JsonRpcContract("test", 1)] public interface ITest { Task<IThing> {|JRPC011:GetAsync|}({{Token}}); } [JsonRpcObject] public interface IThing : IAsyncDisposable { }""");
        Assert.AreEqual("'IThing' is an object with a connection of its own: its connection arrives as an attachment, so the contract 'test' needs a MaxAttachments above 0", errors[0]);
    }

    [TestMethod]
    public void Description()
    {
        var description = OpenRpcTests.Parse(OpenRpcTests.Describe(Contract).Json);
        CollectionAssert.AreEqual(Array.Empty<string>(), OpenRpcTests.CreateOpenRpcValidator().Validate(description));

        // Those of an object come after those of the contract, in the order in which methods return the objects.
        CollectionAssert.AreEqual(
            new[] { "create", "find", "getClipboard", "getSize", "surface.present", "surface.resize", "surface.read", "surface.createChild", "surface.getClipboard" },
            description.GetProperty("methods").EnumerateArray().Select(static method => method.GetProperty("name").GetString()!["test.display.v2/".Length..]).ToArray());

        OpenRpcTests.AssertJson("""{"description":"One surface.","type":"object","properties":{"$object":{"type":"integer","minimum":0}},"required":["$object"],"x-object":"test.display.v2/surface"}""",
            description.GetProperty("components").GetProperty("schemas").GetProperty("ISurface"));
        OpenRpcTests.AssertJson("""{"name":"test.display.v2/create","description":"Creates a surface.","paramStructure":"either","params":[{"name":"size","required":true,"schema":{"$ref":"#/components/schemas/Size"}}],"result":{"name":"result","description":"The surface.","schema":{"$ref":"#/components/schemas/ISurface"}}}""",
            description.GetProperty("methods")[0]);
        OpenRpcTests.AssertJson("""{"anyOf":[{"$ref":"#/components/schemas/ISurface"},{"type":"null"}]}""", description.GetProperty("methods")[1].GetProperty("result").GetProperty("schema"));
        OpenRpcTests.AssertJson("""{"name":"test.display.v2/surface.createChild","paramStructure":"either","params":[],"result":{"name":"result","schema":{"$ref":"#/components/schemas/ISurface"}},"x-object":"test.display.v2/surface"}""",
            description.GetProperty("methods")[7]);
    }

    [TestMethod]
    [DataRow("[OneWay] Task PresentAsync", "Task PresentAsync", "breaking: the method 'test.display.v2/surface.present' is a call and was a notification")]
    [DataRow("Task<ISurface> CreateChildAsync(CancellationToken cancellationToken);", "", "breaking: the method 'test.display.v2/surface.createChild' is gone")]
    [DataRow("Task<ISurface> CreateChildAsync", "Task NewAsync(CancellationToken cancellationToken); Task<ISurface> CreateChildAsync", "compatible: the method 'test.display.v2/surface.new' is new")]
    [DataRow("int image", "string image", "breaking: the parameter 'image' of 'test.display.v2/surface.present' has the type 'string' and had 'integer, minimum -2147483648, maximum 2147483647'")]
    [DataRow("Task<ISurface> CreateAsync", "Task<ISurface?> CreateAsync", "breaking: the result of 'test.display.v2/create' can be null and could not")]
    [DataRow("Task<ISurface> CreateAsync", "Task<Size> CreateAsync", "breaking: the type 'Size' is an object and was an object with a connection of its own")]
    [DataRow("Task<ISurface> CreateAsync", "Task<Outer.IClipboard> CreateAsync", "compatible: the type 'ISurface' is 'IClipboard' now", "breaking: the object 'test.display.v2/clipboard' was 'test.display.v2/surface'")]
    [DataRow("MaxAttachments = 1", "MaxAttachments = 2", "compatible: MaxAttachments is 2 and was 1")]
    [DataRow("One surface.", "A surface.")]
    public void ChangesOfAnObject(string text, string replacement, params string[] expected)
    {
        Assert.Contains(text, Contract);
        using var published = JsonDocument.Parse(OpenRpcTests.Describe(Contract).Json);
        using var current = JsonDocument.Parse(OpenRpcTests.Describe(Contract.Replace(text, replacement)).Json);
        CollectionAssert.AreEquivalent(expected, ContractComparer.Compare(published.RootElement, current.RootElement).Select(static change => (change.IsBreaking ? "breaking: " : "compatible: ") + change.Text).ToArray());
    }
}
