// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using Microsoft.CodeAnalysis.CSharp;

namespace XenoAtom.JsonRpc.Generators;

/// <summary>
/// The names on the wire and in the generated code.
/// </summary>
internal static class Names
{
    /// <summary>
    /// Converts a name as <c>JsonNamingPolicy.CamelCase</c> does: <c>GetURL</c> becomes <c>getURL</c>, and <c>IOState</c> becomes <c>ioState</c>.
    /// </summary>
    public static string ToCamelCase(string name)
    {
        if (name.Length == 0 || !char.IsUpper(name[0])) return name;
        var characters = name.ToCharArray();
        for (var i = 0; i < characters.Length; i++)
        {
            // Only the first character, or all upper case characters before the start of the next word.
            if (i == 1 && !char.IsUpper(characters[i])) break;
            if (i > 0 && i + 1 < characters.Length && !char.IsUpper(characters[i + 1])) break;
            characters[i] = char.ToLowerInvariant(characters[i]);
        }

        return new string(characters);
    }

    /// <summary>
    /// Gets the name of a method inside of its contract: without <c>Async</c>, in camelCase.
    /// </summary>
    public static string ToWireName(string method)
    {
        const string suffix = "Async";
        return ToCamelCase(method.Length > suffix.Length && method.EndsWith(suffix, StringComparison.Ordinal) ? method.Substring(0, method.Length - suffix.Length) : method);
    }

    /// <summary>
    /// Gets the name of an interface without its <c>I</c>.
    /// </summary>
    public static string WithoutPrefix(string name) => name.Length > 1 && name[0] == 'I' && char.IsUpper(name[1]) ? name.Substring(1) : name;

    /// <summary>
    /// Checks the name of a contract, of a method inside of it or of a permission. The first one is also the name of a file.
    /// </summary>
    public static bool IsWireName(string? name) =>
        name is { Length: > 0 and <= 128 } && name[0] is not ('.' or '-') &&
        name.All(static c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-' or '.');

    /// <summary>
    /// Gets a C# identifier for a name, with <c>@</c> when it is a keyword.
    /// </summary>
    public static string ToIdentifier(string name) =>
        SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None || SyntaxFacts.GetContextualKeywordKind(name) != SyntaxKind.None ? "@" + name : name;

    /// <summary>
    /// Gets a name that is not used yet, and adds it to the used ones.
    /// </summary>
    public static string MakeUnique(string name, HashSet<string> used)
    {
        var result = name;
        for (var i = 2; !used.Add(result); i++) result = name + "_" + i;
        return result;
    }
}
