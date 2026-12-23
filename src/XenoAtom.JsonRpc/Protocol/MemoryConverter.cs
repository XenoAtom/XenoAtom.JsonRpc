// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace XenoAtom.JsonRpc;

/// <summary>
/// Reads and writes a <see cref="ReadOnlyMemory{T}"/> as the array <c>T[]</c>. The memory that it reads belongs to the receiver alone.
/// </summary>
/// <remarks>The converter of System.Text.Json reads null as an empty memory, but a null that the type does not allow is an error in a contract.</remarks>
internal sealed class MemoryConverter<T> : JsonConverter<ReadOnlyMemory<T>>
{
    public override ReadOnlyMemory<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("The JSON is not an array.");
        var converter = GetElementConverter(options);
        T[] items = [];
        var count = 0;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            // As in an array: a null is an element of each type that can be null.
            var item = reader.TokenType == JsonTokenType.Null && default(T) is null && !converter.HandleNull ? default : converter.Read(ref reader, typeof(T), options);
            if (count == items.Length) Array.Resize(ref items, Math.Max(4, checked(count * 2)));
            items[count++] = item!;
        }
        return items.AsMemory(0, count);
    }

    public override void Write(Utf8JsonWriter writer, ReadOnlyMemory<T> value, JsonSerializerOptions options)
    {
        var converter = GetElementConverter(options);
        writer.WriteStartArray();
        foreach (var item in value.Span)
        {
            if (item is null && !converter.HandleNull) writer.WriteNullValue();
            else converter.Write(writer, item, options);
        }
        writer.WriteEndArray();
    }

    // Not kept in a field: one instance is used with the settings for requests and with those for answers.
    private static JsonConverter<T> GetElementConverter(JsonSerializerOptions options) => (JsonConverter<T>)options.GetTypeInfo(typeof(T)).Converter;
}

/// <summary>
/// Reads and writes a <see cref="ReadOnlyMemory{T}"/> of bytes in Base64, as <c>byte[]</c>.
/// </summary>
internal sealed class ByteMemoryConverter : JsonConverter<ReadOnlyMemory<byte>>
{
    public static ByteMemoryConverter Instance { get; } = new();

    public override ReadOnlyMemory<byte> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => reader.TokenType == JsonTokenType.String ? reader.GetBytesFromBase64() : throw new JsonException("The JSON is not a text in Base64.");

    public override void Write(Utf8JsonWriter writer, ReadOnlyMemory<byte> value, JsonSerializerOptions options) => writer.WriteBase64StringValue(value.Span);
}
