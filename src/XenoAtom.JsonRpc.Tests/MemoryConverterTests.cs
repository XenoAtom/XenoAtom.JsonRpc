// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using XenoAtom.JsonRpc.Generated;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>
/// The converter of a <see cref="ReadOnlyMemory{T}"/> alone, with elements and settings that <see cref="ReadOnlyMemoryTests"/> does not use.
/// </summary>
[TestClass]
public sealed partial class MemoryConverterTests
{
    [TestMethod]
    public void ConverterCombinationsKeepTheArrayJson()
    {
        var converters = new JsonConverter[]
        {
            JsonRpcTypes.Memory<int?>(),
            JsonRpcTypes.Memory<DayOfWeek?>(),
            JsonRpcTypes.Memory<ReadOnlyMemory<int?>?>(),
            JsonRpcTypes.Memory<List<TypesTests.Shape?>>(),
            JsonRpcTypes.Enum<DayOfWeek>(),
        };
        foreach (var options in new[]
        {
            JsonRpcTypes.ForRequests(ConverterJson.Default, converters),
            JsonRpcTypes.ForAnswers(ConverterJson.Default, converters),
        })
        {
            Check<int?>([null, 1, -3], options);
            Check<DayOfWeek?>([null, DayOfWeek.Friday], options);
            Check<ReadOnlyMemory<int?>?>([null, default(ReadOnlyMemory<int?>), new int?[] { null, 3 }], options);
            Check<List<TypesTests.Shape?>>([[new TypesTests.Circle(3), null], []], options);
            Check<int?>(Enumerable.Range(0, 100_001).Select(static n => n % 17 == 0 ? (int?)null : n).ToArray(), options);
        }

        static void Check<T>(T[] values, JsonSerializerOptions options)
        {
            var arrayJson = JsonSerializer.Serialize(values, JsonRpcTypes.Get<T[]>(options));
            var memoryType = JsonRpcTypes.Get<ReadOnlyMemory<T>>(options);
            Assert.AreEqual(arrayJson, JsonSerializer.Serialize((ReadOnlyMemory<T>)values, memoryType));
            Assert.AreEqual(arrayJson, JsonSerializer.Serialize(JsonSerializer.Deserialize(arrayJson, memoryType), memoryType));
        }
    }

    [TestMethod]
    public void ConverterDoesNotMixRequestAndAnswerOptions()
    {
        var converter = JsonRpcTypes.Memory<TypesTests.Shape>();
        const string json = """[{"radius":3,"other":true,"$type":"circle"},null]""";
        for (var i = 0; i < 3; i++)
        {
            var request = JsonRpcTypes.Get<ReadOnlyMemory<TypesTests.Shape>>(JsonRpcTypes.ForRequests(ConverterJson.Default, converter));
            var answer = JsonRpcTypes.Get<ReadOnlyMemory<TypesTests.Shape>>(JsonRpcTypes.ForAnswers(ConverterJson.Default, converter));
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(json, request));
            var values = JsonSerializer.Deserialize(json, answer);
            Assert.AreEqual(new TypesTests.Circle(3), values.Span[0]);
            Assert.IsNull(values.Span[1]);
        }
    }

    [TestMethod]
    public void DeepMemoriesKeepTheArrayJsonAndReadLimit()
    {
        // The resolver is only the test's way of constructing 24 different closed memory types.
        var options = new JsonSerializerOptions { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
        var memoryFactory = typeof(JsonRpcTypes).GetMethod(nameof(JsonRpcTypes.Memory))!;
        var type = typeof(int);
        object value = 7;
        for (var depth = 1; depth <= 24; depth++)
        {
            options.Converters.Add((JsonConverter)memoryFactory.MakeGenericMethod(type).Invoke(null, null)!);
            var array = Array.CreateInstance(type, 1);
            array.SetValue(value, 0);
            type = typeof(ReadOnlyMemory<>).MakeGenericType(type);
            value = Activator.CreateInstance(type, array)!;
        }
        var expected = new string('[', 24) + "7" + new string(']', 24);
        Assert.AreEqual(expected, JsonSerializer.Serialize(value, type, options));
        Assert.AreEqual(expected, JsonSerializer.Serialize(JsonSerializer.Deserialize(expected, type, options), type, options));
        var limited = new JsonSerializerOptions(options) { MaxDepth = 23 };
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(expected, type, limited));
    }

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
    [JsonSerializable(typeof(int?[])), JsonSerializable(typeof(ReadOnlyMemory<int?>))]
    [JsonSerializable(typeof(DayOfWeek?[])), JsonSerializable(typeof(ReadOnlyMemory<DayOfWeek?>))]
    [JsonSerializable(typeof(ReadOnlyMemory<int?>?[])), JsonSerializable(typeof(ReadOnlyMemory<ReadOnlyMemory<int?>?>))]
    [JsonSerializable(typeof(List<TypesTests.Shape>[])), JsonSerializable(typeof(ReadOnlyMemory<List<TypesTests.Shape>>))]
    [JsonSerializable(typeof(ReadOnlyMemory<TypesTests.Shape>))]
    private sealed partial class ConverterJson : JsonSerializerContext;
}
