// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using XenoAtom.JsonRpc.Generated;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>
/// No side gets a value that the enum of a contract does not have.
/// </summary>
[TestClass]
public sealed partial class EnumTests
{
    private static readonly string[] s_wrong = ["42", "\"42\"", "1", "\"1\"", "\"Meter, Inch\"", "\"Meter,Inch\"", "\"Inch,\"", "\" Inch\"", "\"Inch \"", "\"\"", "\"Yard\"", "true"];

    /// <summary>The members of <see cref="Box"/> and the elements of its lists, around a value.</summary>
    private static readonly string[] s_boxes =
    [
        """{"plain":X}""", """{"optional":X}""", """{"converted":X}""", """{"convertedOptional":X}""", """{"parameter":X}""", """{"list":["Meter",X]}""", """{"values":{"a":X}}""", """{"own":X}""", """{"ownOptional":X}""",
    ];

    [TestMethod]
    public async Task WrongValuesInARequest()
    {
        var service = new Units();
        var (connection, serviceConnection) = Connect(service);
        await using var one = connection;
        await using var two = serviceConnection;
        var client = new JsonRpcDynamicClient(connection);
        foreach (var value in s_wrong)
        {
            await ExpectInvalidAsync("setUnit", value);
            await ExpectInvalidAsync("setOptional", value);
            foreach (var box in s_boxes) await ExpectInvalidAsync("setBox", box.Replace("X", value));
        }
        Assert.IsEmpty(service.Values);

        // The case of a name does not matter.
        foreach (var value in new[] { "\"Inch\"", "\"inch\"", "\"\\u0049NCH\"" })
        {
            await CallAsync("setUnit", value);
            await CallAsync("setOptional", value);
            Assert.AreEqual(Unit.Inch, service.Values[^1]);
            Assert.AreEqual(Unit.Inch, service.Values[^2]);
        }
        await CallAsync("setOptional", "null");
        Assert.IsNull(service.Values[^1]);
        foreach (var box in s_boxes) await CallAsync("setBox", box.Replace("X", "\"Inch\""));
        Assert.AreEqual(new Box(Unit.Meter) { ConvertedOptional = Unit.Inch }, service.Values[^6]);

        Task ExpectInvalidAsync(string method, string value) => Expect.ErrorAsync(JsonRpcErrorCodes.InvalidParams, CallAsync(method, value));

        Task CallAsync(string method, string value) => client.CallAsync(new("test.units/" + method), JsonElement.Parse($"[{value}]"), default);
    }

    [TestMethod]
    public async Task WrongValuesInAnAnswer()
    {
        var (connection, peer) = Peer.Connect();
        await using var closing = connection;
        var client = connection.GetClient<IUnits>();
        var id = 0;
        var answer = "";
        peer.OnMessage = message =>
        {
            id++;
            _ = peer.SendAsync($$"""{"jsonrpc":"2.0","id":{{id}},"result":{{answer}}}""");
        };
        foreach (var value in s_wrong)
        {
            answer = value;
            await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, client.GetUnitAsync(default));
            await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, client.GetOptionalAsync(default));
            answer = $$"""{"values":["Inch",{{value}}]}""";
            await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, ReadAsync(client.WatchAsync(default)));
            foreach (var box in s_boxes)
            {
                answer = box.Replace("X", value);
                Assert.Contains("cannot be read", (await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, client.GetBoxAsync(default))).Message);
            }
        }

        answer = "\"inch\"";
        Assert.AreEqual(Unit.Inch, await client.GetUnitAsync(default));
        answer = """{"values":["Inch","meter"]}""";
        CollectionAssert.AreEqual(new[] { Unit.Inch, Unit.Meter }, await ReadAsync(client.WatchAsync(default)));
    }

    [TestMethod]
    public async Task ServiceThatReturnsAWrongValue()
    {
        const Unit wrong = (Unit)42;
        var failures = new List<JsonRpcFailure>();
        var service = new Units();
        var (connection, serviceConnection) = Connect(service, new JsonRpcOptions { OnFailure = failures.Add });
        await using var one = connection;
        await using var two = serviceConnection;
        var client = connection.GetClient<IUnits>();

        service.Unit = wrong;
        await ExpectFailureAsync(() => client.GetUnitAsync(default));
        await ExpectFailureAsync(() => client.GetOptionalAsync(default));
        await ExpectFailureAsync(() => ReadAsync(client.WatchAsync(default)));
        foreach (var box in GetWrongBoxes(wrong))
        {
            service.Box = box;
            await ExpectFailureAsync(() => client.GetBoxAsync(default));
        }

        async Task ExpectFailureAsync(Func<Task> call)
        {
            var count = failures.Count;
            var error = await Expect.ErrorAsync(JsonRpcErrorCodes.InternalError, call());
            Assert.HasCount(count + 1, failures);
            Assert.AreEqual(failures[count].Reference, error.Reference);
            Assert.Contains("42", failures[count].Exception.Message);
        }
    }

    [TestMethod]
    public async Task ClientThatPassesAWrongValueSendsNothing()
    {
        const Unit wrong = (Unit)42;
        var (connection, peer) = Peer.Connect();
        await using var closing = connection;
        var client = connection.GetClient<IUnits>();
        await Assert.ThrowsExactlyAsync<JsonException>(async () => await client.SetUnitAsync(wrong, default));
        await Assert.ThrowsExactlyAsync<JsonException>(async () => await client.SetOptionalAsync(wrong, default));
        foreach (var box in GetWrongBoxes(wrong)) await Assert.ThrowsExactlyAsync<JsonException>(async () => await client.SetBoxAsync(box, default));
        Assert.IsEmpty(peer.Received);

        // The next message is complete.
        var next = client.SetUnitAsync(Unit.Inch, default);
        Assert.AreEqual("""{"jsonrpc":"2.0","id":1,"method":"test.units/setUnit","params":{"unit":"Inch"}}""", peer.Take());
        Assert.IsFalse(next.IsCompleted);
    }

    [TestMethod]
    [DataRow("\"Read, Write\"", Rights.Read | Rights.Write)]
    [DataRow("\"write, READ\"", Rights.Read | Rights.Write)]
    [DataRow("\"Read, Read\"", Rights.Read)]
    [DataRow("\"All\"", Rights.All)]
    [DataRow("0", (Rights)0)]
    [DataRow("8", null)]
    [DataRow("1", null)]
    [DataRow("-0.5", null)]
    [DataRow("\"0\"", null)]
    [DataRow("\"8\"", null)]
    [DataRow("\"Read, 8\"", null)]
    [DataRow("\"Read,Write\"", null)]
    [DataRow("\"Read,  Write\"", null)]
    [DataRow("\"Read , Write\"", null)]
    [DataRow("\"Read, Write, \"", null)]
    [DataRow("\"Read, Write,\"", null)]
    [DataRow("\", Read\"", null)]
    [DataRow("\"\"", null)]
    public void Flags(string json, Rights? expected) => AssertRead(json, expected);

    [TestMethod]
    public void FlagsWithANameForZero()
    {
        AssertRead<Access>("\"None\"", Access.None);
        AssertRead<Access>("\"None, Read\"", Access.Read);
        AssertRead<Access>("0", null);
        Assert.AreEqual("\"None\"", Write(Access.None, Get<Access>()));
    }

    [TestMethod]
    public void LongListOfFlags()
    {
        var text = string.Join(", ", Enumerable.Repeat("Write", 200));
        AssertRead<Rights>($"\"{text}\"", Rights.Write);
        AssertRead<Rights>($"\"{text},\"", null);
    }

    /// <summary>System.Text.Json writes the number 7 for them, although it reads the list.</summary>
    [TestMethod]
    public void FlagsThatOverlap()
    {
        foreach (var (value, json) in new[] { (Overlap.A | Overlap.B, "\"A, B\""), (Overlap.A, "\"A\""), (Overlap.A | Overlap.C, "\"A, C\""), (Overlap.A | Overlap.B | Overlap.C, "\"A, B, C\"") })
        {
            Assert.AreEqual(json, Write(value, Get<Overlap>()));
            AssertRead<Overlap>(json, value);
        }
        Assert.ThrowsExactly<JsonException>(() => Write((Overlap)4, Get<Overlap>()));
    }

    [TestMethod]
    public void ValidValuesAreWrittenAsBefore()
    {
        AssertSame<Unit>(0, 1);
        AssertSame<Own>(0, 1);
        AssertSame<Rights>(0, 1, 2, 3, 4, 5, 6, 7);
        AssertSame<Access>(0, 1, 2, 3, 4, 5, 6, 7);
        AssertSame<Overlap>(0, 3, 6, 8, 11, 14);
        AssertSame<Named>(-1, 0, long.MinValue);
        AssertWrong<Unit>(2, -1);
        AssertWrong<Rights>(8, 9, -1);
        AssertWrong<Access>(8, 15);
        AssertWrong<Named>(1, 2);

        static void AssertSame<T>(params long[] values) where T : struct, Enum
        {
            foreach (var value in values)
            {
                var item = (T)Enum.ToObject(typeof(T), value);
                var before = Write(item, JsonRpcTypes.Get<T>(JsonRpcTypes.ForAnswers(UnitsJson.Default)));
                Assert.AreEqual(before, Write(item, Get<T>()));
                Assert.AreEqual(item, JsonSerializer.Deserialize(before, Get<T>()));
            }
        }

        static void AssertWrong<T>(params long[] values) where T : struct, Enum
        {
            foreach (var value in values) Assert.ThrowsExactly<JsonException>(() => Write((T)Enum.ToObject(typeof(T), value), Get<T>()));
        }
    }

    [TestMethod]
    public void KeysOfADictionary()
    {
        // The generator allows only string, but the settings do not depend on it.
        var options = JsonRpcTypes.ForRequests(UnitsJson.Default, JsonRpcTypes.Enum<Unit>(), JsonRpcTypes.Enum<Rights>(), JsonRpcTypes.Enum<Overlap>());
        var units = JsonRpcTypes.Get<Dictionary<Unit, int>>(options);
        Assert.AreEqual(1, JsonSerializer.Deserialize("""{"inch":1}""", units)![Unit.Inch]);
        foreach (var key in new[] { "42", "1", "Meter, Inch", " Inch", "", "Yard" }) Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Deserialize($$"""{"{{key}}":1}""", units), key);
        Assert.AreEqual("""{"Inch":1}""", Write(new() { [Unit.Inch] = 1 }, units));
        Assert.ThrowsExactly<JsonException>(() => Write(new() { [(Unit)42] = 1 }, units));

        var rights = JsonRpcTypes.Get<Dictionary<Rights, int>>(options);
        foreach (var (key, json) in new[] { (default, """{"0":1}"""), (Rights.Read | Rights.Write, """{"Read, Write":1}""") })
        {
            Assert.AreEqual(json, Write(new() { [key] = 1 }, rights));
            Assert.AreEqual(1, JsonSerializer.Deserialize(json, rights)![key]);
        }
        Assert.ThrowsExactly<JsonException>(() => Write(new() { [(Rights)8] = 1 }, rights));
        Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Deserialize("""{"8":1}""", rights));
        Assert.AreEqual("""{"A, B":1}""", Write(new() { [Overlap.A | Overlap.B] = 1 }, JsonRpcTypes.Get<Dictionary<Overlap, int>>(options)));
    }

    /// <summary>Code of the generator of version 0.1.0 passes no converters of enums.</summary>
    [TestMethod]
    public void WithoutConvertersItIsAsBefore()
    {
        foreach (var options in new[] { JsonRpcTypes.ForRequests(UnitsJson.Default), JsonRpcTypes.ForAnswers(UnitsJson.Default) })
        {
            Assert.AreEqual((Unit)42, JsonSerializer.Deserialize("42", JsonRpcTypes.Get<Unit>(options)));
            Assert.AreEqual(Unit.Inch, JsonSerializer.Deserialize("""{"converted":1}""", JsonRpcTypes.Get<Box>(options))!.Converted);
            Assert.AreEqual("42", Write((Unit)42, JsonRpcTypes.Get<Unit>(options)));
        }
    }

    private static Box[] GetWrongBoxes(Unit wrong) =>
    [
        new(Unit.Meter) { Plain = wrong }, new(Unit.Meter) { Optional = wrong }, new(Unit.Meter) { Converted = wrong }, new(Unit.Meter) { ConvertedOptional = wrong }, new(wrong),
        new(Unit.Meter) { List = [Unit.Meter, wrong] }, new(Unit.Meter) { Values = new() { ["a"] = wrong } }, new(Unit.Meter) { Own = (Own)42 }, new(Unit.Meter) { OwnOptional = (Own)42 },
    ];

    private static JsonTypeInfo<T> Get<T>() where T : struct, Enum => JsonRpcTypes.Get<T>(JsonRpcTypes.ForAnswers(UnitsJson.Default, JsonRpcTypes.Enum<T>()));

    private static void AssertRead<T>(string json, T? expected) where T : struct, Enum
    {
        if (expected is { } value) Assert.AreEqual(value, JsonSerializer.Deserialize(json, Get<T>()), json);
        else Assert.ThrowsExactly<JsonException>(() => JsonSerializer.Deserialize(json, Get<T>()), json);
    }

    /// <summary>Writes with the settings of the messages.</summary>
    private static string Write<T>(T value, JsonTypeInfo<T> type)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })) JsonSerializer.Serialize(writer, value, type);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static async Task<Unit[]> ReadAsync(IAsyncEnumerable<Unit> values)
    {
        var all = new List<Unit>();
        await foreach (var value in values) all.Add(value);
        return [.. all];
    }

    private static (JsonRpcConnection Client, JsonRpcConnection Service) Connect(Units service, JsonRpcOptions? options = null)
    {
        var (one, two) = JsonRpcMemoryTransport.CreatePair();
        var serviceConnection = new JsonRpcConnection(one, options);
        serviceConnection.Serve<IUnits>(service);
        serviceConnection.Start();
        var connection = new JsonRpcConnection(two);
        connection.Start();
        return (connection, serviceConnection);
    }

    [JsonRpcContract("test.units", 1, Json = typeof(UnitsJson))]
    internal interface IUnits
    {
        Task SetUnitAsync(Unit unit, CancellationToken cancellationToken);

        Task SetOptionalAsync(Unit? unit, CancellationToken cancellationToken);

        Task SetBoxAsync(Box box, CancellationToken cancellationToken);

        Task<Unit> GetUnitAsync(CancellationToken cancellationToken);

        Task<Unit?> GetOptionalAsync(CancellationToken cancellationToken);

        Task<Box> GetBoxAsync(CancellationToken cancellationToken);

        IAsyncEnumerable<Unit> WatchAsync(CancellationToken cancellationToken);
    }

    internal enum Unit { Meter, Inch }

    [JsonConverter(typeof(JsonStringEnumConverter<Own>))]
    internal enum Own { Meter, Inch }

    [Flags]
    public enum Rights { Read = 1, Write = 2, Execute = 4, All = 7 }

    [Flags]
    internal enum Access : byte { None, Read, Write, ReadWrite, Execute }

    [Flags]
    internal enum Overlap : ulong { A = 3, B = 6, C = 8 }

    internal enum Named : long { [JsonStringEnumMemberName("é <1>")] Accent = -1, Zero = 0, Null = 0, Lowest = long.MinValue }

    internal sealed record Box([property: JsonConverter(typeof(JsonStringEnumConverter<Unit>))] Unit Parameter = Unit.Meter)
    {
        public Unit Plain { get; set; }

        public Unit? Optional { get; set; }

        [JsonConverter(typeof(JsonStringEnumConverter<Unit>))]
        public Unit Converted { get; set; }

        [JsonConverter(typeof(JsonStringEnumConverter<Unit>))]
        public Unit? ConvertedOptional { get; set; }

        public List<Unit>? List { get; set; }

        public Dictionary<string, Unit>? Values { get; set; }

        public Own Own { get; set; }

        public Own? OwnOptional { get; set; }
    }

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
    [JsonSerializable(typeof(Unit)), JsonSerializable(typeof(Unit?)), JsonSerializable(typeof(Box)), JsonSerializable(typeof(Own)), JsonSerializable(typeof(Rights)), JsonSerializable(typeof(Access)), JsonSerializable(typeof(Overlap)), JsonSerializable(typeof(Named))]
    [JsonSerializable(typeof(Dictionary<Unit, int>)), JsonSerializable(typeof(Dictionary<Rights, int>)), JsonSerializable(typeof(Dictionary<Overlap, int>))]
    internal sealed partial class UnitsJson : JsonSerializerContext;

    private sealed class Units : IUnits
    {
        public List<object?> Values { get; } = [];

        public Unit Unit { get; set; }

        public Box Box { get; set; } = new();

        public Task SetUnitAsync(Unit unit, CancellationToken cancellationToken) => Add(unit);

        public Task SetOptionalAsync(Unit? unit, CancellationToken cancellationToken) => Add(unit);

        public Task SetBoxAsync(Box box, CancellationToken cancellationToken) => Add(box);

        public Task<Unit> GetUnitAsync(CancellationToken cancellationToken) => Task.FromResult(Unit);

        public Task<Unit?> GetOptionalAsync(CancellationToken cancellationToken) => Task.FromResult<Unit?>(Unit);

        public Task<Box> GetBoxAsync(CancellationToken cancellationToken) => Task.FromResult(Box);

        public async IAsyncEnumerable<Unit> WatchAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            yield return Unit;
            await Task.CompletedTask;
        }

        private Task Add(object? value)
        {
            Values.Add(value);
            return Task.CompletedTask;
        }
    }
}
