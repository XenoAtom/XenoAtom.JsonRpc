// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Reflection;
using System.Text;
using System.Text.Json;
using XenoAtom.JsonRpc.Generated;

namespace XenoAtom.JsonRpc.Generators.Tests;

/// <summary>
/// The answer of <c>rpc.discover</c> of a connection that serves generated contracts.
/// </summary>
[TestClass]
public sealed class DiscoverTests
{
    // The three contracts have types with the same names, and the first and the last one are two versions of one contract. The contexts need different names for the generator of System.Text.Json.
    private const string Source = $$"""
        namespace One
        {
            /// <summary>The first.</summary>
            [JsonRpcContract("test.one", 1, Minor = 2, Json = typeof(OneJson))]
            public interface IOne
            {
                Task<List<State>> GetAsync(State state, Kind kind = Kind.B, CancellationToken cancellationToken = default);
                [JsonRpcPermission("set")] Task SetAsync(Other.State state, CancellationToken cancellationToken);
            }
            /// <summary>A state.</summary>
            public sealed record State(Kind Kind, [property: JsonPropertyName("$ref")] string Reference, Dictionary<string, Other.State?> Others);
            public enum Kind { A, B }
            {{GeneratorHost.ContextOptions}}
            [JsonSerializable(typeof(List<State>)), JsonSerializable(typeof(State)), JsonSerializable(typeof(Kind)), JsonSerializable(typeof(Other.State), TypeInfoPropertyName = "OtherState")] public sealed partial class OneJson : JsonSerializerContext;
        }
        namespace One.Other { public sealed record State(int Value); }
        namespace Two
        {
            [JsonRpcContract("test.one-two", 1, MaxAttachments = 1, Json = typeof(TwoJson))]
            public interface ITwo { IAsyncEnumerable<Shape> WatchAsync(CancellationToken cancellationToken); }
            [JsonDerivedType(typeof(State), "state")] public abstract record Shape;
            public sealed record State(Kind Kind) : Shape;
            public enum Kind { C }
            {{GeneratorHost.ContextOptions}}
            [JsonSerializable(typeof(Shape))] public sealed partial class TwoJson : JsonSerializerContext;
        }
        namespace Three
        {
            [JsonRpcContract("test.one", 2, Json = typeof(ThreeJson))]
            public interface IOne { Task SetAsync(State state, CancellationToken cancellationToken); }
            public sealed record State(double Value);
            {{GeneratorHost.ContextOptions}}
            [JsonSerializable(typeof(State))] public sealed partial class ThreeJson : JsonSerializerContext;
        }
        """;

    private static readonly string[] s_names = ["test.one", "test.one-two", "test.one.v2"];
    private static readonly Lazy<Assembly> s_assembly = new(Load);

    [TestMethod]
    public async Task ReturnsExactlyTheDescription()
    {
        var files = s_assembly.Value.GetCustomAttributes<JsonRpcGeneratedFileAttribute>().ToDictionary(static file => file.Path, static file => OpenRpcTests.Parse(file.Content));
        Assert.HasCount(3, files);
        foreach (var name in s_names)
        {
            var file = files[name + ".openrpc.json"];
            OpenRpcTests.AssertSame(file, await DiscoverAsync(name, s_names));
            OpenRpcTests.AssertSame(file, await DiscoverAsync(null, name));
        }
    }

    [TestMethod]
    public async Task MergesTheDescriptions()
    {
        var merged = await DiscoverAsync(null, s_names);
        CollectionAssert.AreEqual(Array.Empty<string>(), OpenRpcTests.CreateOpenRpcValidator().Validate(merged));
        OpenRpcTests.AssertJson("""{"title":"test.one, test.one-two, test.one.v2","version":"1.2, 1.0, 2.0"}""", merged.GetProperty("info"));
        CollectionAssert.AreEqual(
            new[] { "test.one-Kind", "test.one-One.Other.State", "test.one-One.State", "test.one-two-Kind", "test.one-two-Shape", "test.one.v2-State" },
            merged.GetProperty("components").GetProperty("schemas").EnumerateObject().Select(static schema => schema.Name).ToArray());

        // Taken apart again, it is what each contract says.
        var methods = merged.GetProperty("methods").EnumerateArray().ToArray();
        var count = 0;
        foreach (var name in s_names)
        {
            var single = await DiscoverAsync(name, s_names);
            OpenRpcTests.AssertSame(single.GetProperty("info"), merged.GetProperty("x-contracts").GetProperty(name));
            foreach (var method in single.GetProperty("methods").EnumerateArray()) AssertSamePart(method, methods[count++], name);
            foreach (var schema in single.GetProperty("components").GetProperty("schemas").EnumerateObject())
            {
                AssertSamePart(schema.Value, merged.GetProperty("components").GetProperty("schemas").GetProperty($"{name}-{schema.Name}"), name);
            }
        }
        Assert.HasCount(count, methods);
        Assert.AreEqual(3, merged.GetProperty("x-contracts").EnumerateObject().Count());
    }

    [TestMethod]
    public async Task TooLargeDescriptionIsExhausted()
    {
        var options = new JsonRpcOptions { MaxMessageBytes = 1024 };
        var answer = await CallAsync("test.one", s_names, options);
        Assert.AreEqual(JsonRpcErrorCodes.Exhausted, answer.GetProperty("error").GetProperty("code").GetInt32(), answer.GetRawText());

        // The connection goes on.
        Assert.IsTrue((await CallAsync("test.one.v2", s_names, options)).TryGetProperty("result", out _));
    }

    /// <summary>Compares after each reference of the merged document has lost its prefix. Each one must have it.</summary>
    private static void AssertSamePart(JsonElement expected, JsonElement actual, string contract)
    {
        const string start = "\"$ref\":\"#/components/schemas/";
        var text = actual.GetRawText();
        Assert.AreEqual(text.Split(start).Length, text.Split($"{start}{contract}-").Length, text);
        OpenRpcTests.AssertSame(expected, OpenRpcTests.Parse(text.Replace($"{start}{contract}-", start)));
    }

    private static async Task<JsonElement> DiscoverAsync(string? contract, params string[] served)
    {
        var answer = await CallAsync(contract, served, null);
        Assert.IsTrue(answer.TryGetProperty("result", out var result), answer.GetRawText());
        return result;
    }

    private static async Task<JsonElement> CallAsync(string? contract, string[] served, JsonRpcOptions? options)
    {
        var (one, two) = JsonRpcMemoryTransport.CreatePair();
        await using var connection = new JsonRpcConnection(one, options);
        foreach (var name in served)
        {
            var type = s_assembly.Value.GetType(name switch { "test.one" => "One.IOne", "test.one-two" => "Two.ITwo", _ => "Three.IOne" }, throwOnError: true)!;
            var service = typeof(DispatchProxy).GetMethod(nameof(DispatchProxy.Create), 2, [])!.MakeGenericMethod(type, typeof(NoService)).Invoke(null, null);
            var info = (JsonRpcContractInfo)typeof(JsonRpcContract<>).MakeGenericType(type).GetProperty("Info")!.GetValue(null)!;
            connection.Serve(info, service!);
        }
        connection.Start();

        await using var transport = two;
        var answer = transport.ReceiveAsync(int.MaxValue, default);
        await transport.SendAsync(new JsonRpcMessage(Encoding.UTF8.GetBytes($$"""{"jsonrpc":"2.0","id":1,"method":"rpc.discover","params":[{{JsonSerializer.Serialize(contract)}}]}""")), default);
        var message = await answer;
        Assert.IsNotNull(message);
        Assert.DoesNotContain((byte)'\n', message.Value.Json.ToArray());
        return OpenRpcTests.Parse(Encoding.UTF8.GetString(message.Value.Json.Span));
    }

    private static Assembly Load()
    {
        GeneratorHost.GenerateValid(GeneratorHost.Compile(Source), out var output);
        using var stream = new MemoryStream();
        Assert.IsTrue(output.Emit(stream).Success);
        return Assembly.Load(stream.ToArray());
    }

    /// <summary>A service whose methods are not called.</summary>
    public class NoService : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => throw new NotSupportedException();
    }
}
