// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// Makes a type an attachment: an object that cannot be JSON, such as a file descriptor. The library that has the type declares it once, for all contracts that use it.
/// </summary>
/// <param name="type">The type of the attachment. It implements <see cref="IDisposable"/>.</param>
/// <param name="converter">Its <see cref="System.Text.Json.Serialization.JsonConverter{T}"/>, with a public constructor without parameters. It calls <see cref="JsonRpcAttachments"/>.</param>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class JsonRpcAttachmentAttribute(Type type, Type converter) : Attribute
{
    /// <summary>Gets the type of the attachment.</summary>
    public Type Type { get; } = type;

    /// <summary>Gets the type of its converter.</summary>
    public Type Converter { get; } = converter;
}
