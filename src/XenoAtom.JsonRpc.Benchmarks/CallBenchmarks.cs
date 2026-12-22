// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text.Json;
using BenchmarkDotNet.Attributes;
using XenoAtom.JsonRpc.Generated;

namespace XenoAtom.JsonRpc.Benchmarks;

/// <summary>A call with five values and its answer: the messages alone, and complete over the memory transport.</summary>
[MemoryDiagnoser]
public class CallBenchmarks
{
    private static readonly DateTimeOffset s_time = new(2026, 12, 22, 18, 0, 0, TimeSpan.Zero);
    private IFiveValues _client = null!;

    [GlobalSetup]
    public void Setup()
    {
        JsonRpcContract<IFiveValues>.Register(new FiveValuesContract());
        var (one, two) = JsonRpcMemoryTransport.CreatePair();
        var service = new JsonRpcConnection(one);
        service.Serve<IFiveValues>(new FiveValuesService());
        service.Start();
        var client = new JsonRpcConnection(two);
        client.Start();
        _client = client.GetClient<IFiveValues>();
    }

    /// <summary>Writes the call and the answer, finds their members, and reads the values and the result.</summary>
    [Benchmark]
    public int Messages()
    {
        var writer = MessageWriter.BeginCall(FiveValuesContract.Set);
        FiveValuesContract.Write(writer.Json, 7, "living room", true, 21.5, s_time);
        var call = writer.EndCall(FiveValuesContract.Set).WithId(12345);
        var json = call.Memory.Span;
        Envelope.TryRead(json, 32, isInGroup: false, out var envelope);
        var sum = ReadValues(json[envelope.Params]);
        var id = envelope.Id;
        call.Release();

        var answer = MessageWriter.WriteResult(id, sum, JsonRpcTypes.Int32, null);
        json = answer.Memory.Span;
        Envelope.TryRead(json, 32, isInGroup: false, out envelope);
        var result = JsonSerializer.Deserialize(json[envelope.Result], JsonRpcTypes.Int32);
        answer.Release();
        return result;
    }

    [Benchmark]
    public Task<int> Call() => _client.SetAsync(7, "living room", true, 21.5, s_time, default);

    private static int ReadValues(ReadOnlySpan<byte> parameters)
    {
        var reader = new Utf8JsonReader(parameters);
        var sum = 0;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.PropertyName) continue;
            switch (reader.TokenType)
            {
                case JsonTokenType.Number: sum += (int)reader.GetDouble(); break;
                case JsonTokenType.String when reader.ValueSpan[0] == (byte)'2': sum += reader.GetDateTimeOffset().Day; break;
                case JsonTokenType.String: sum += reader.GetString()!.Length; break;
            }
        }
        return sum;
    }
}
