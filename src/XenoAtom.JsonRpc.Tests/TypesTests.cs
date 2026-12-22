// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text.Json;
using System.Text.Json.Serialization;
using XenoAtom.JsonRpc.Generated;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>
/// The settings for the types of a contract, which are the same whatever its context says.
/// </summary>
[TestClass]
public sealed partial class TypesTests
{
    private static readonly JsonSerializerContext[] s_contexts = [CamelCaseJson.Default, WebJson.Default, LooseJson.Default];

    private static IEnumerable<JsonSerializerOptions> Options => s_contexts.SelectMany(static context => new[] { JsonRpcTypes.ForRequests(context), JsonRpcTypes.ForAnswers(context) });

    [TestMethod]
    [DataRow("""{"count":"5"}""")]
    [DataRow("""{"Count":5}""")]
    [DataRow("""{"count":5,"count":6}""")]
    [DataRow("""{"count":null}""")]
    [DataRow("""{}""")]
    public void OnlyTheJsonOfTheContractIsRead(string json)
    {
        foreach (var options in Options) Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Deserialize(json, JsonRpcTypes.Get<Item>(options)), json);
    }

    [TestMethod]
    public void ContextDoesNotChangeTheJson()
    {
        foreach (var options in Options) Assert.AreEqual("""{"count":5}""", JsonSerializer.Serialize(new Item(5), JsonRpcTypes.Get<Item>(options)));
    }

    [TestMethod]
    public void UnknownMemberIsOnlyAnErrorInARequest()
    {
        foreach (var context in s_contexts)
        {
            Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Deserialize("""{"count":5,"other":1}""", JsonRpcTypes.Get<Item>(JsonRpcTypes.ForRequests(context))));
            Assert.AreEqual(new Item(5), JsonSerializer.Deserialize("""{"count":5,"other":1}""", JsonRpcTypes.Get<Item>(JsonRpcTypes.ForAnswers(context))));
        }
    }

    /// <summary>The members of a JSON object have no order.</summary>
    [TestMethod]
    [DataRow("""{"$type":"circle","radius":1}""")]
    [DataRow("""{"radius":1,"$type":"circle"}""")]
    public void DiscriminatorCanBeAnywhere(string json)
    {
        foreach (var options in Options) Assert.AreEqual(new Circle(1), JsonSerializer.Deserialize(json, JsonRpcTypes.Get<Shape>(options)));
    }

    [TestMethod]
    public void DiscriminatorIsNeeded()
    {
        foreach (var options in Options) Assert.Throws<Exception>(() => JsonSerializer.Deserialize("""{"radius":1}""", JsonRpcTypes.Get<Shape>(options)));
    }

    public sealed record Item(int Count);

    [JsonDerivedType(typeof(Circle), "circle")]
    public abstract record Shape;

    public sealed record Circle(double Radius) : Shape;

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(Item)), JsonSerializable(typeof(Shape))]
    private sealed partial class CamelCaseJson : JsonSerializerContext;

    [JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
    [JsonSerializable(typeof(Item)), JsonSerializable(typeof(Shape))]
    private sealed partial class WebJson : JsonSerializerContext;

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, NumberHandling = JsonNumberHandling.WriteAsString | JsonNumberHandling.AllowReadingFromString, PropertyNameCaseInsensitive = true)]
    [JsonSerializable(typeof(Item)), JsonSerializable(typeof(Shape))]
    private sealed partial class LooseJson : JsonSerializerContext;
}
