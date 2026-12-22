// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace XenoAtom.JsonRpc.Generated;

/// <summary>
/// For generated code: reads the value of a parameter where <see cref="Utf8JsonReader"/> has no method for it. A parameter that can be <see langword="null"/> is checked by the generated code before.
/// </summary>
public static class JsonRpcReader
{
    /// <summary>Reads a text.</summary>
    /// <param name="json">The reader, on the value.</param>
    /// <returns>The text.</returns>
    /// <exception cref="JsonException">The value is <c>null</c>.</exception>
    public static string GetString(ref Utf8JsonReader json) => json.GetString() ?? throw NullValue();

    /// <summary>Reads bytes in Base64.</summary>
    /// <param name="json">The reader, on the value.</param>
    /// <returns>The bytes.</returns>
    /// <exception cref="JsonException">The value is <c>null</c>.</exception>
    public static byte[] GetBytes(ref Utf8JsonReader json) => json.TokenType == JsonTokenType.Null ? throw NullValue() : json.GetBytesFromBase64();

    /// <summary>Reads a time, in the format of <c>System.Text.Json</c>, for example <c>1.02:03:04.5</c>.</summary>
    /// <param name="json">The reader, on the value.</param>
    /// <returns>The time.</returns>
    /// <exception cref="JsonException">The value has another format.</exception>
    public static TimeSpan GetTimeSpan(ref Utf8JsonReader json) => JsonMetadataServices.TimeSpanConverter.Read(ref json, typeof(TimeSpan), JsonRpcTypes.TimeSpan.Options);

    /// <summary>Reads a value of any other type.</summary>
    /// <typeparam name="T">The type.</typeparam>
    /// <param name="json">The reader, on the value.</param>
    /// <param name="type">Reads the value, from <see cref="JsonRpcTypes.ForRequests"/>.</param>
    /// <returns>The value.</returns>
    /// <exception cref="JsonException">The value is <c>null</c> or does not fit the type.</exception>
    public static T Get<T>(ref Utf8JsonReader json, JsonTypeInfo<T> type) => JsonSerializer.Deserialize(ref json, type) ?? throw NullValue();

    private static JsonException NullValue() => new("The value is null.");
}
