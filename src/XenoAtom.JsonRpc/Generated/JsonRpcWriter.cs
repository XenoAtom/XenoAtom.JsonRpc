// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace XenoAtom.JsonRpc.Generated;

/// <summary>
/// For generated code: writes a parameter where <see cref="Utf8JsonWriter"/> has no method for it.
/// </summary>
public static class JsonRpcWriter
{
    /// <summary>Writes a time, in the format of <c>System.Text.Json</c>, for example <c>1.02:03:04.5</c>.</summary>
    /// <param name="json">The writer.</param>
    /// <param name="name">The name of the parameter in UTF-8.</param>
    /// <param name="value">The time.</param>
    public static void WriteTimeSpan(Utf8JsonWriter json, ReadOnlySpan<byte> name, TimeSpan value)
    {
        json.WritePropertyName(name);
        JsonMetadataServices.TimeSpanConverter.Write(json, value, JsonRpcTypes.TimeSpan.Options);
    }

    /// <summary>Writes a value of any other type.</summary>
    /// <typeparam name="T">The type.</typeparam>
    /// <param name="json">The writer.</param>
    /// <param name="name">The name of the parameter in UTF-8.</param>
    /// <param name="value">The value.</param>
    /// <param name="type">Writes the value, from <see cref="JsonRpcTypes.ForRequests"/>.</param>
    public static void Write<T>(Utf8JsonWriter json, ReadOnlySpan<byte> name, T value, JsonTypeInfo<T> type)
    {
        json.WritePropertyName(name);
        JsonSerializer.Serialize(json, value, type);
    }
}
