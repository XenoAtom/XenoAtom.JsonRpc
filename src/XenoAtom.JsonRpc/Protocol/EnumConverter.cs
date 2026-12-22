// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace XenoAtom.JsonRpc;

/// <summary>A converter of an enum, whatever its type is.</summary>
internal interface IEnumConverter
{
    /// <summary>Takes the place of the converter that a property of this enum has from an attribute.</summary>
    void Replace(JsonPropertyInfo property);
}

/// <summary>
/// Reads and writes an enum exactly as the description of a contract says, except that the case of a name does not matter when it is read.
/// </summary>
/// <remarks>
/// <para><see cref="JsonStringEnumConverter{TEnum}"/> knows the names and writes them, but it also accepts numbers, and lists for an enum without <see cref="FlagsAttribute"/>. So a side could get a value that the enum does not have.</para>
/// <para>With <see cref="FlagsAttribute"/> a value is a list of names with <c>, </c> between them. No flag at all is the number 0 when the enum has no name for it.</para>
/// </remarks>
internal sealed class EnumConverter<T> : JsonConverter<T>, IEnumConverter where T : struct, Enum
{
    private static readonly bool s_isFlags = typeof(T).IsDefined(typeof(FlagsAttribute), inherit: false);

    /// <summary>Whether no flag at all is the number 0.</summary>
    private static readonly bool s_hasNumber = s_isFlags && !Enum.IsDefined(default(T));

    /// <summary>The values that are not 0, the highest first, because they can combine others.</summary>
    private static readonly T[] s_flags = s_isFlags ? [.. Enum.GetValues<T>().Where(static value => GetBits(value) != 0).Distinct().OrderByDescending(GetBits)] : [];

    /// <summary>Whether two values share a bit, and none contains the other. System.Text.Json has no names for a list of them.</summary>
    private static readonly bool s_hasOverlaps = s_flags.Any(static one => s_flags.Any(two => (GetBits(one) & GetBits(two)) is var common && common != 0 && common != GetBits(one) && common != GetBits(two)));

    private static readonly JsonSerializerOptions s_options = new();

    /// <summary>Reads and writes names, and refuses numbers.</summary>
    private readonly JsonConverter<T> _names = CreateNames(allowNumbers: false);

    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number)
        {
            return s_hasNumber && reader.TryGetInt64(out var number) && number == 0 ? default : throw CreateReadException();
        }
        if (reader.TokenType == JsonTokenType.String) CheckText(ref reader);
        return _names.Read(ref reader, typeToConvert, options);
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
    {
        if (IsNumber(value)) writer.WriteNumberValue(0);
        else if (GetOverlappingNames(value) is { } names) writer.WriteStringValue(names);
        else _names.Write(writer, value, options);
    }

    public override T ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (s_hasNumber && reader.ValueTextEquals("0"u8)) return default;
        CheckText(ref reader);
        return _names.ReadAsPropertyName(ref reader, typeToConvert, options);
    }

    public override void WriteAsPropertyName(Utf8JsonWriter writer, [DisallowNull] T value, JsonSerializerOptions options)
    {
        if (IsNumber(value)) writer.WritePropertyName("0"u8);
        else if (GetOverlappingNames(value) is { } names) writer.WritePropertyName(names);
        else _names.WriteAsPropertyName(writer, value, options);
    }

    void IEnumConverter.Replace(JsonPropertyInfo property)
    {
        if (property.CustomConverter is null) return;
        if (property.PropertyType == typeof(T)) property.CustomConverter = this;
        else if (property.PropertyType == typeof(T?)) property.CustomConverter = JsonMetadataServices.GetNullableConverter(JsonMetadataServices.CreateValueInfo<T>(property.Options, this));
    }

    /// <summary>Checks that the text is one name, or a list with <c>, </c> between the names when the enum has flags. Whether the names exist is checked later.</summary>
    private static void CheckText(ref Utf8JsonReader reader)
    {
        // A text has never more characters than bytes.
        var length = reader.HasValueSequence ? checked((int)reader.ValueSequence.Length) : reader.ValueSpan.Length;
        var rented = length > 256 ? ArrayPool<char>.Shared.Rent(length) : null;
        try
        {
            var text = rented ?? stackalloc char[256];
            if (!IsList(text[..reader.CopyString(text)])) throw CreateReadException();
        }
        finally
        {
            if (rented is not null) ArrayPool<char>.Shared.Return(rented);
        }
    }

    private static bool IsList(ReadOnlySpan<char> text)
    {
        // The source generator refuses names with a comma, and with white space around them.
        while (true)
        {
            var comma = text.IndexOf(',');
            var name = comma < 0 ? text : text[..comma];
            if (name.IsEmpty || char.IsWhiteSpace(name[0]) || char.IsWhiteSpace(name[^1])) return false;
            if (comma < 0) return true;
            if (!s_isFlags || comma + 1 == text.Length || text[comma + 1] != ' ') return false;
            text = text[(comma + 2)..];
        }
    }

    /// <summary>Checks that a value can be written.</summary>
    /// <returns>Whether it is written as the number 0.</returns>
    /// <exception cref="JsonException">The enum does not have the value.</exception>
    private static bool IsNumber(T value)
    {
        if (Enum.IsDefined(value)) return false;
        var bits = GetBits(value);
        if (bits == 0 && s_hasNumber) return true;
        foreach (var flag in s_flags)
        {
            if ((GetBits(flag) & ~GetBits(value)) == 0) bits &= ~GetBits(flag);
        }
        return bits == 0 && s_isFlags ? false : throw new JsonException($"The enum {typeof(T).Name} does not have the value {value:D}.");
    }

    /// <summary>Gets the names of a value for which System.Text.Json would write a number, or <see langword="null"/>.</summary>
    private static string? GetOverlappingNames(T value)
    {
        if (!s_hasOverlaps) return null;
        var converter = CreateNames(allowNumbers: true);
        if (GetName(converter, value) is not null) return null;

        var names = "";
        var rest = GetBits(value);
        foreach (var flag in s_flags)
        {
            var bits = GetBits(flag);
            if ((bits & rest) == 0 || (bits & ~GetBits(value)) != 0) continue;
            rest &= ~bits;
            names = names.Length == 0 ? GetName(converter, flag)! : $"{GetName(converter, flag)}, {names}";
        }
        return names;
    }

    private static string? GetName(JsonConverter<T> converter, T value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer)) converter.Write(writer, value, s_options);
        var reader = new Utf8JsonReader(buffer.WrittenSpan);
        reader.Read();
        return reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
    }

    private static JsonConverter<T> CreateNames(bool allowNumbers) => (JsonConverter<T>)new JsonStringEnumConverter<T>(namingPolicy: null, allowNumbers).CreateConverter(typeof(T), s_options);

    private static ulong GetBits(T value) => Unsafe.SizeOf<T>() switch
    {
        1 => Unsafe.BitCast<T, byte>(value),
        2 => Unsafe.BitCast<T, ushort>(value),
        4 => Unsafe.BitCast<T, uint>(value),
        _ => Unsafe.BitCast<T, ulong>(value),
    };

    private static JsonException CreateReadException() => new($"The JSON is not a value of the enum {typeof(T).Name}.");
}
