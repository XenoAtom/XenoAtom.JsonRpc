// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Buffers;
using System.Text.Json;
using XenoAtom.JsonRpc.Generated;

namespace XenoAtom.JsonRpc;

/// <summary>
/// The method <c>rpc.discover</c> of <see href="https://spec.open-rpc.org/#service-discovery-method">OpenRPC</see>, which returns the descriptions of the contracts that a connection serves.
/// </summary>
/// <remarks>
/// <para>With the name of a contract, for example <c>sample.clock</c> or, from version 2 on, <c>sample.clock.v2</c>, or when only one is served, the result is <see cref="JsonRpcContractInfo.Description"/>. Only white space differs, because some transports need a message on one line.</para>
/// <para>Otherwise it is one document with the methods of all contracts, in the order in which they are served. The name of a schema begins with its contract: <c>sample.clock-ClockState</c>. A type name has no hyphen, so two schemas never get the same name.
/// Its <c>x-contracts</c> holds the <c>info</c> of each contract, under the name that the parameter takes.</para>
/// </remarks>
internal sealed class DiscoverMethod() : ServedMethod(s_method)
{
    private const string SchemaReference = "#/components/schemas/";

    private static readonly JsonRpcMethodInfo s_method = new("rpc.discover", JsonRpcMethodFlags.None, "contract") { OptionalParameters = 1 };

    // Only changed before the start of the connection.
    private readonly List<JsonRpcContractInfo> _contracts = [];

    internal void Add(JsonRpcContractInfo contract) => _contracts.Add(contract);

    internal override void Invoke(ref Utf8JsonReader json, JsonRpcCall call)
    {
        uint seen = 0;
        string? name = null;
        while (call.NextParameter(ref json, ref seen, out _)) name = json.GetString();

        call.Return(new ValueTask<JsonElement>(Describe(name)), JsonRpcTypes.JsonElement);
    }

    private JsonElement Describe(string? name)
    {
        if (name is null) return _contracts.Count == 1 ? Parse(_contracts[0]) : Merge();
        foreach (var contract in _contracts)
        {
            if (GetWireName(contract) == name) return Parse(contract);
        }
        throw new JsonRpcException(JsonRpcErrorCodes.InvalidParams, $"The contract is not served. Served are: {JoinNames()}");
    }

    private JsonElement Merge()
    {
        var documents = _contracts.ConvertAll(static contract => (Name: GetWireName(contract), Json: Parse(contract)));
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("openrpc"u8, "1.4.0"u8);
            writer.WriteStartObject("info"u8);
            writer.WriteString("title"u8, JoinNames());
            writer.WriteString("version"u8, string.Join(", ", _contracts.Select(static contract => $"{contract.Version}.{contract.Minor}")));
            writer.WriteEndObject();

            writer.WriteStartArray("methods"u8);
            foreach (var (name, json) in documents)
            {
                if (!json.TryGetProperty("methods"u8, out var methods)) continue;
                foreach (var method in methods.EnumerateArray()) WriteWithPrefix(writer, method, name);
            }
            writer.WriteEndArray();

            writer.WriteStartObject("components"u8);
            writer.WriteStartObject("schemas"u8);
            foreach (var (name, json) in documents)
            {
                if (!json.TryGetProperty("components"u8, out var components) || !components.TryGetProperty("schemas"u8, out var schemas)) continue;
                foreach (var schema in schemas.EnumerateObject())
                {
                    writer.WritePropertyName($"{name}-{schema.Name}");
                    WriteWithPrefix(writer, schema.Value, name);
                }
            }
            writer.WriteEndObject();
            writer.WriteEndObject();

            writer.WriteStartObject("x-contracts"u8);
            foreach (var (name, json) in documents)
            {
                if (!json.TryGetProperty("info"u8, out var info)) continue;
                writer.WritePropertyName(name);
                info.WriteTo(writer);
            }
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        return Parse(buffer.WrittenMemory);
    }

    /// <summary>Copies a part of a description. Its references get the new names of the schemas.</summary>
    private static void WriteWithPrefix(Utf8JsonWriter writer, JsonElement value, string contract)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var member in value.EnumerateObject())
                {
                    writer.WritePropertyName(member.Name);

                    // A member of a contract can have this name too, but its value is a schema and not a string.
                    if (member.NameEquals("$ref"u8) && member.Value.ValueKind == JsonValueKind.String && member.Value.GetString()!.StartsWith(SchemaReference, StringComparison.Ordinal))
                    {
                        writer.WriteStringValue($"{SchemaReference}{contract}-{member.Value.GetString().AsSpan(SchemaReference.Length)}");
                    }
                    else
                    {
                        WriteWithPrefix(writer, member.Value, contract);
                    }
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray()) WriteWithPrefix(writer, item, contract);
                writer.WriteEndArray();
                break;
            default:
                value.WriteTo(writer);
                break;
        }
    }

    private string JoinNames() => string.Join(", ", _contracts.Select(GetWireName));

    /// <summary>Gets what the methods of a contract have before the slash.</summary>
    private static string GetWireName(JsonRpcContractInfo contract) => contract.Version == 1 ? contract.Name : $"{contract.Name}.v{contract.Version}";

    private static JsonElement Parse(JsonRpcContractInfo contract) => JsonElement.Parse(contract.Description);

    private static JsonElement Parse(ReadOnlyMemory<byte> json) => JsonElement.Parse(json.Span);
}
