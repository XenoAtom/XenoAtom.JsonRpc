// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace XenoAtom.JsonRpc;

/// <summary>
/// Reads names and texts of messages whose UTF-8 or escaped characters can be wrong: <see cref="Utf8JsonReader"/> finds this only when it makes a text, and throws.
/// </summary>
internal static class Utf8Text
{
    /// <summary>Compares the text or the name on which the reader is.</summary>
    internal static bool EqualsText(ref Utf8JsonReader reader, ReadOnlySpan<byte> text) => reader.ValueIsEscaped ? EqualsEscaped(ref reader, text) : reader.ValueSpan.SequenceEqual(text);

    /// <summary>Gets the text or the name on which the reader is, or <see langword="null"/> when its characters are wrong.</summary>
    internal static string? GetText(ref Utf8JsonReader reader)
    {
        try
        {
            return reader.GetString();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static bool EqualsEscaped(ref Utf8JsonReader reader, ReadOnlySpan<byte> text)
    {
        try
        {
            return reader.ValueTextEquals(text);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Compares UTF-8 names, so that a method is found without making a text.</summary>
    internal sealed class Comparer : IEqualityComparer<byte[]>, IAlternateEqualityComparer<ReadOnlySpan<byte>, byte[]>
    {
        internal static readonly Comparer Instance = new();

        public bool Equals(byte[]? x, byte[]? y) => x.AsSpan().SequenceEqual(y);

        public bool Equals(ReadOnlySpan<byte> alternate, byte[] other) => alternate.SequenceEqual(other);

        public int GetHashCode([DisallowNull] byte[] obj) => GetHashCode(obj.AsSpan());

        public int GetHashCode(ReadOnlySpan<byte> alternate)
        {
            var hash = new HashCode();
            hash.AddBytes(alternate);
            return hash.ToHashCode();
        }

        public byte[] Create(ReadOnlySpan<byte> alternate) => alternate.ToArray();
    }
}
