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
    /// <summary>Makes the settings for parameters.</summary>
    /// <param name="context">The context of the contract. Its own settings are kept.</param>
    /// <param name="attachments">The converters of the attachments that the types contain.</param>
    /// <returns>The settings, for <see cref="Get{T}"/>.</returns>
    public static JsonSerializerOptions ForRequests(JsonSerializerContext context, params JsonConverter[] attachments) => throw new NotImplementedException();

    /// <summary>Makes the settings for results and the values of streams.</summary>
    /// <param name="context">The context of the contract. Its own settings are kept.</param>
    /// <param name="attachments">The converters of the attachments that the types contain.</param>
    /// <returns>The settings, for <see cref="Get{T}"/>.</returns>
    public static JsonSerializerOptions ForAnswers(JsonSerializerContext context, params JsonConverter[] attachments) => throw new NotImplementedException();

    /// <summary>Gets how a type is read and written.</summary>
    /// <typeparam name="T">The type. The context of the settings has a <see cref="JsonSerializableAttribute"/> for it.</typeparam>
    /// <param name="options">The settings.</param>
    /// <returns>The type.</returns>
    public static JsonTypeInfo<T> Get<T>(JsonSerializerOptions options) => throw new NotImplementedException();

    /// <summary>Gets how an attachment is read and written that is a parameter, a result or a value of a stream itself.</summary>
    /// <typeparam name="T">The type of the attachment.</typeparam>
    /// <param name="converter">Its converter.</param>
    /// <returns>The type.</returns>
    public static JsonTypeInfo<T> Attachment<T>(JsonConverter<T> converter) => throw new NotImplementedException();

    /// <summary>Gets how the value type <typeparamref name="T"/> is read and written when it can be <see langword="null"/>.</summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <param name="type">How the value itself is read and written.</param>
    /// <returns>The type.</returns>
    public static JsonTypeInfo<T?> Nullable<T>(JsonTypeInfo<T> type) where T : struct => throw new NotImplementedException();

    /// <summary>Gets how <see cref="bool"/> is read and written.</summary>
    public static JsonTypeInfo<bool> Boolean => throw new NotImplementedException();

    /// <summary>Gets how <see cref="byte"/> is read and written.</summary>
    public static JsonTypeInfo<byte> Byte => throw new NotImplementedException();

    /// <summary>Gets how <see cref="sbyte"/> is read and written.</summary>
    public static JsonTypeInfo<sbyte> SByte => throw new NotImplementedException();

    /// <summary>Gets how <see cref="short"/> is read and written.</summary>
    public static JsonTypeInfo<short> Int16 => throw new NotImplementedException();

    /// <summary>Gets how <see cref="ushort"/> is read and written.</summary>
    public static JsonTypeInfo<ushort> UInt16 => throw new NotImplementedException();

    /// <summary>Gets how <see cref="int"/> is read and written.</summary>
    public static JsonTypeInfo<int> Int32 => throw new NotImplementedException();

    /// <summary>Gets how <see cref="uint"/> is read and written.</summary>
    public static JsonTypeInfo<uint> UInt32 => throw new NotImplementedException();

    /// <summary>Gets how <see cref="long"/> is read and written.</summary>
    public static JsonTypeInfo<long> Int64 => throw new NotImplementedException();

    /// <summary>Gets how <see cref="ulong"/> is read and written.</summary>
    public static JsonTypeInfo<ulong> UInt64 => throw new NotImplementedException();

    /// <summary>Gets how <see cref="float"/> is read and written.</summary>
    public static JsonTypeInfo<float> Single => throw new NotImplementedException();

    /// <summary>Gets how <see cref="double"/> is read and written.</summary>
    public static JsonTypeInfo<double> Double => throw new NotImplementedException();

    /// <summary>Gets how <see cref="decimal"/> is read and written.</summary>
    public static JsonTypeInfo<decimal> Decimal => throw new NotImplementedException();

    /// <summary>Gets how <see cref="string"/> is read and written.</summary>
    public static JsonTypeInfo<string> String => throw new NotImplementedException();

    /// <summary>Gets how <see cref="System.Guid"/> is read and written.</summary>
    public static JsonTypeInfo<Guid> Guid => throw new NotImplementedException();

    /// <summary>Gets how <see cref="System.DateTime"/> is read and written.</summary>
    public static JsonTypeInfo<DateTime> DateTime => throw new NotImplementedException();

    /// <summary>Gets how <see cref="System.DateTimeOffset"/> is read and written.</summary>
    public static JsonTypeInfo<DateTimeOffset> DateTimeOffset => throw new NotImplementedException();

    /// <summary>Gets how <see cref="System.TimeSpan"/> is read and written.</summary>
    public static JsonTypeInfo<TimeSpan> TimeSpan => throw new NotImplementedException();

    /// <summary>Gets how <c>byte[]</c>, in Base64 is read and written.</summary>
    public static JsonTypeInfo<byte[]> Bytes => throw new NotImplementedException();
}
