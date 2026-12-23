// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace XenoAtom.JsonRpc.Generated;

/// <summary>
/// For generated code: how the types of a contract are read and written, without reflection.
/// </summary>
/// <remarks>
/// An unknown member is an error in a request and ignored in an answer. So a request is never half understood, and a client works with a newer service.
/// </remarks>
public static class JsonRpcTypes
{
    // Before the properties below, which use it.
    private static readonly JsonSerializerOptions s_simple = CreateOptions(new SimpleTypes());

    /// <summary>Makes the settings for parameters.</summary>
    /// <param name="context">The context of the contract. Only its settings that the source generator allows have an effect: the others must not change the messages.</param>
    /// <param name="converters">The converters of what the types contain: of the attachments, from <see cref="Enum{T}"/> of the enums, and from <see cref="Memory{T}"/> of each <see cref="ReadOnlyMemory{T}"/>.</param>
    /// <returns>The settings, for <see cref="Get{T}"/>.</returns>
    public static JsonSerializerOptions ForRequests(JsonSerializerContext context, params JsonConverter[] converters) => CreateOptions(context, converters, JsonUnmappedMemberHandling.Disallow);

    /// <summary>Makes the settings for results and the values of streams.</summary>
    /// <param name="context">The context of the contract. Only its settings that the source generator allows have an effect: the others must not change the messages.</param>
    /// <param name="converters">The converters of what the types contain: of the attachments, from <see cref="Enum{T}"/> of the enums, and from <see cref="Memory{T}"/> of each <see cref="ReadOnlyMemory{T}"/>.</param>
    /// <returns>The settings, for <see cref="Get{T}"/>.</returns>
    public static JsonSerializerOptions ForAnswers(JsonSerializerContext context, params JsonConverter[] converters) => CreateOptions(context, converters, JsonUnmappedMemberHandling.Skip);

    /// <summary>Gets how a type is read and written.</summary>
    /// <typeparam name="T">The type. The context of the settings has a <see cref="JsonSerializableAttribute"/> for it.</typeparam>
    /// <param name="options">The settings.</param>
    /// <returns>The type.</returns>
    public static JsonTypeInfo<T> Get<T>(JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return (JsonTypeInfo<T>)options.GetTypeInfo(typeof(T));
    }

    /// <summary>Gets how an attachment is read and written that is a parameter, a result or a value of a stream itself.</summary>
    /// <typeparam name="T">The type of the attachment.</typeparam>
    /// <param name="converter">Its converter.</param>
    /// <returns>The type.</returns>
    public static JsonTypeInfo<T> Attachment<T>(JsonConverter<T> converter)
    {
        ArgumentNullException.ThrowIfNull(converter);
        return Get<T>(CreateOptions(new AttachmentResolver<T>(converter)));
    }

    /// <summary>Gets the converter of an enum for <see cref="ForRequests"/> and <see cref="ForAnswers"/>. It reads and writes only values that the enum has, also for a property or a type with a converter of its own.</summary>
    /// <typeparam name="T">The enum.</typeparam>
    /// <returns>The converter.</returns>
    public static JsonConverter<T> Enum<T>() where T : struct, Enum => new EnumConverter<T>();

    /// <summary>Gets the converter of a <see cref="ReadOnlyMemory{T}"/> for <see cref="ForRequests"/> and <see cref="ForAnswers"/>. Its JSON is the one of <c>T[]</c>, and <see langword="null"/> is an error.</summary>
    /// <typeparam name="T">The type of the elements. The settings know it.</typeparam>
    /// <returns>The converter.</returns>
    public static JsonConverter<ReadOnlyMemory<T>> Memory<T>() => typeof(T) == typeof(byte) ? (JsonConverter<ReadOnlyMemory<T>>)(object)ByteMemoryConverter.Instance : new MemoryConverter<T>();

    /// <summary>Gets how the value type <typeparamref name="T"/> is read and written when it can be <see langword="null"/>.</summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <param name="type">How the value itself is read and written.</param>
    /// <returns>The type.</returns>
    public static JsonTypeInfo<T?> Nullable<T>(JsonTypeInfo<T> type) where T : struct
    {
        ArgumentNullException.ThrowIfNull(type);
        return JsonMetadataServices.CreateValueInfo<T?>(type.Options, JsonMetadataServices.GetNullableConverter(type));
    }

    /// <summary>Gets how <see cref="bool"/> is read and written.</summary>
    public static JsonTypeInfo<bool> Boolean { get; } = Get<bool>(s_simple);

    /// <summary>Gets how <see cref="byte"/> is read and written.</summary>
    public static JsonTypeInfo<byte> Byte { get; } = Get<byte>(s_simple);

    /// <summary>Gets how <see cref="sbyte"/> is read and written.</summary>
    public static JsonTypeInfo<sbyte> SByte { get; } = Get<sbyte>(s_simple);

    /// <summary>Gets how <see cref="short"/> is read and written.</summary>
    public static JsonTypeInfo<short> Int16 { get; } = Get<short>(s_simple);

    /// <summary>Gets how <see cref="ushort"/> is read and written.</summary>
    public static JsonTypeInfo<ushort> UInt16 { get; } = Get<ushort>(s_simple);

    /// <summary>Gets how <see cref="int"/> is read and written.</summary>
    public static JsonTypeInfo<int> Int32 { get; } = Get<int>(s_simple);

    /// <summary>Gets how <see cref="uint"/> is read and written.</summary>
    public static JsonTypeInfo<uint> UInt32 { get; } = Get<uint>(s_simple);

    /// <summary>Gets how <see cref="long"/> is read and written.</summary>
    public static JsonTypeInfo<long> Int64 { get; } = Get<long>(s_simple);

    /// <summary>Gets how <see cref="ulong"/> is read and written.</summary>
    public static JsonTypeInfo<ulong> UInt64 { get; } = Get<ulong>(s_simple);

    /// <summary>Gets how <see cref="float"/> is read and written.</summary>
    public static JsonTypeInfo<float> Single { get; } = Get<float>(s_simple);

    /// <summary>Gets how <see cref="double"/> is read and written.</summary>
    public static JsonTypeInfo<double> Double { get; } = Get<double>(s_simple);

    /// <summary>Gets how <see cref="decimal"/> is read and written.</summary>
    public static JsonTypeInfo<decimal> Decimal { get; } = Get<decimal>(s_simple);

    /// <summary>Gets how <see cref="string"/> is read and written.</summary>
    public static JsonTypeInfo<string> String { get; } = Get<string>(s_simple);

    /// <summary>Gets how <see cref="System.Guid"/> is read and written.</summary>
    public static JsonTypeInfo<Guid> Guid { get; } = Get<Guid>(s_simple);

    /// <summary>Gets how <see cref="System.DateTime"/> is read and written.</summary>
    public static JsonTypeInfo<DateTime> DateTime { get; } = Get<DateTime>(s_simple);

    /// <summary>Gets how <see cref="System.DateTimeOffset"/> is read and written.</summary>
    public static JsonTypeInfo<DateTimeOffset> DateTimeOffset { get; } = Get<DateTimeOffset>(s_simple);

    /// <summary>Gets how <see cref="System.TimeSpan"/> is read and written.</summary>
    public static JsonTypeInfo<TimeSpan> TimeSpan { get; } = Get<TimeSpan>(s_simple);

    /// <summary>Gets how <c>byte[]</c> is read and written, in Base64.</summary>
    public static JsonTypeInfo<byte[]> Bytes { get; } = Get<byte[]>(s_simple);

    /// <summary>Gets how a <see cref="ReadOnlyMemory{T}"/> of bytes is read and written, in Base64.</summary>
    public static JsonTypeInfo<ReadOnlyMemory<byte>> ByteMemory { get; } = Get<ReadOnlyMemory<byte>>(s_simple);

    /// <summary>Gets how the answer of <see cref="DiscoverMethod"/> is written.</summary>
    internal static JsonTypeInfo<JsonElement> JsonElement { get; } = Get<JsonElement>(s_simple);

    private static JsonSerializerOptions CreateOptions(IJsonTypeInfoResolver resolver)
    {
        var options = new JsonSerializerOptions { TypeInfoResolver = resolver };
        options.MakeReadOnly();
        return options;
    }

    private static JsonSerializerOptions CreateOptions(JsonSerializerContext context, JsonConverter[] converters, JsonUnmappedMemberHandling unknownMembers)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(converters);
        var enums = converters.OfType<IEnumConverter>().ToArray();
        var options = new JsonSerializerOptions(context.Options)
        {
            // A converter of the settings is used before the one of a type, but not before the one of a property.
            TypeInfoResolver = enums.Length == 0 ? context : context.WithAddedModifier(type =>
            {
                foreach (var property in type.Properties)
                {
                    foreach (var converter in enums) converter.Replace(property);
                }
            }),
            // ContextChecker of the source generator accepts these settings in a context, because they are set here.
            UnmappedMemberHandling = unknownMembers,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            AllowDuplicateProperties = false,
            // JsonSerializerDefaults.Web would accept "5" for a number, and names in another case.
            NumberHandling = JsonNumberHandling.Strict,
            PropertyNameCaseInsensitive = false,
            // The members of a JSON object have no order, so the discriminator of a derived type can come last. Types without one are read as before.
            AllowOutOfOrderMetadataProperties = true,
        };
        foreach (var converter in converters) options.Converters.Add(converter);
        options.MakeReadOnly();
        return options;
    }

    /// <summary>Knows the types that need no context.</summary>
    private sealed class SimpleTypes : IJsonTypeInfoResolver
    {
        public JsonTypeInfo? GetTypeInfo(Type type, JsonSerializerOptions options)
        {
            if (type == typeof(bool)) return JsonMetadataServices.CreateValueInfo<bool>(options, JsonMetadataServices.BooleanConverter);
            if (type == typeof(byte)) return JsonMetadataServices.CreateValueInfo<byte>(options, JsonMetadataServices.ByteConverter);
            if (type == typeof(sbyte)) return JsonMetadataServices.CreateValueInfo<sbyte>(options, JsonMetadataServices.SByteConverter);
            if (type == typeof(short)) return JsonMetadataServices.CreateValueInfo<short>(options, JsonMetadataServices.Int16Converter);
            if (type == typeof(ushort)) return JsonMetadataServices.CreateValueInfo<ushort>(options, JsonMetadataServices.UInt16Converter);
            if (type == typeof(int)) return JsonMetadataServices.CreateValueInfo<int>(options, JsonMetadataServices.Int32Converter);
            if (type == typeof(uint)) return JsonMetadataServices.CreateValueInfo<uint>(options, JsonMetadataServices.UInt32Converter);
            if (type == typeof(long)) return JsonMetadataServices.CreateValueInfo<long>(options, JsonMetadataServices.Int64Converter);
            if (type == typeof(ulong)) return JsonMetadataServices.CreateValueInfo<ulong>(options, JsonMetadataServices.UInt64Converter);
            if (type == typeof(float)) return JsonMetadataServices.CreateValueInfo<float>(options, JsonMetadataServices.SingleConverter);
            if (type == typeof(double)) return JsonMetadataServices.CreateValueInfo<double>(options, JsonMetadataServices.DoubleConverter);
            if (type == typeof(decimal)) return JsonMetadataServices.CreateValueInfo<decimal>(options, JsonMetadataServices.DecimalConverter);
            if (type == typeof(string)) return JsonMetadataServices.CreateValueInfo<string>(options, JsonMetadataServices.StringConverter);
            if (type == typeof(Guid)) return JsonMetadataServices.CreateValueInfo<Guid>(options, JsonMetadataServices.GuidConverter);
            if (type == typeof(DateTime)) return JsonMetadataServices.CreateValueInfo<DateTime>(options, JsonMetadataServices.DateTimeConverter);
            if (type == typeof(DateTimeOffset)) return JsonMetadataServices.CreateValueInfo<DateTimeOffset>(options, JsonMetadataServices.DateTimeOffsetConverter);
            if (type == typeof(TimeSpan)) return JsonMetadataServices.CreateValueInfo<TimeSpan>(options, JsonMetadataServices.TimeSpanConverter);
            if (type == typeof(byte[])) return JsonMetadataServices.CreateValueInfo<byte[]>(options, JsonMetadataServices.ByteArrayConverter);
            if (type == typeof(ReadOnlyMemory<byte>)) return JsonMetadataServices.CreateValueInfo<ReadOnlyMemory<byte>>(options, ByteMemoryConverter.Instance);
            if (type == typeof(JsonElement)) return JsonMetadataServices.CreateValueInfo<JsonElement>(options, JsonMetadataServices.JsonElementConverter);
            return null;
        }
    }

    private sealed class AttachmentResolver<T>(JsonConverter<T> converter) : IJsonTypeInfoResolver
    {
        public JsonTypeInfo? GetTypeInfo(Type type, JsonSerializerOptions options) => type == typeof(T) ? JsonMetadataServices.CreateValueInfo<T>(options, converter) : null;
    }
}
