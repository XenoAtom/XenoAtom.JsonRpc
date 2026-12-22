// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text.Json;
using XenoAtom.JsonRpc.Generated;

namespace XenoAtom.JsonRpc.Benchmarks;

/// <summary>A method with five values. Its code is what the generator writes, so that the messages can also be measured alone.</summary>
internal interface IFiveValues
{
    Task<int> SetAsync(int id, string name, bool isEnabled, double value, DateTimeOffset time, CancellationToken cancellationToken);
}

internal sealed class FiveValuesService : IFiveValues
{
    public Task<int> SetAsync(int id, string name, bool isEnabled, double value, DateTimeOffset time, CancellationToken cancellationToken) => Task.FromResult(id);
}

internal sealed class FiveValuesContract : JsonRpcContractInfo<IFiveValues>
{
    internal static readonly JsonRpcMethodInfo Set = new("sample.values/set", JsonRpcMethodFlags.None, "id", "name", "isEnabled", "value", "time");

    internal FiveValuesContract() : base("sample.values", 1, 0, "")
    {
    }

    public override IReadOnlyList<JsonRpcMethodInfo> Methods { get; } = [Set];

    public override string Description => "{}";

    public override IFiveValues CreateClient(IJsonRpcConnectionProvider provider) => new Client(provider);

    public override void Invoke(IFiveValues service, int method, ref Utf8JsonReader json, JsonRpcCall call)
    {
        int id = default;
        string name = default!;
        bool isEnabled = default;
        double value = default;
        DateTimeOffset time = default;
        uint seen = 0;
        while (call.NextParameter(ref json, ref seen, out var index))
        {
            switch (index)
            {
                case 0: id = json.GetInt32(); break;
                case 1: name = JsonRpcReader.GetString(ref json); break;
                case 2: isEnabled = json.GetBoolean(); break;
                case 3: value = json.GetDouble(); break;
                case 4: time = json.GetDateTimeOffset(); break;
            }
        }
        call.Return(service.SetAsync(id, name, isEnabled, value, time, call.CancellationToken), JsonRpcTypes.Int32);
    }

    internal static void Write(Utf8JsonWriter json, int id, string name, bool isEnabled, double value, DateTimeOffset time)
    {
        json.WriteNumber("id"u8, id);
        json.WriteString("name"u8, name);
        json.WriteBoolean("isEnabled"u8, isEnabled);
        json.WriteNumber("value"u8, value);
        json.WriteString("time"u8, time);
    }

    private sealed class Client(IJsonRpcConnectionProvider provider) : JsonRpcClient(provider), IFiveValues
    {
        public Task<int> SetAsync(int id, string name, bool isEnabled, double value, DateTimeOffset time, CancellationToken cancellationToken)
        {
            var request = Begin(Set, cancellationToken);
            Write(request.Json, id, name, isEnabled, value, time);
            return request.SendAsync(JsonRpcTypes.Int32);
        }
    }
}
