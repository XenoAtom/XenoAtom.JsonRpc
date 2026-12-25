// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace XenoAtom.JsonRpc.Generators;

/// <summary>
/// Reads the documentation files of references. The targets of the package pass them as additional files, because the compiler knows no comments of a type that is already compiled.
/// </summary>
internal static class ReferenceDocumentation
{
    /// <summary>The metadata of these additional files. It has the name of the assembly.</summary>
    private const string AssemblyMetadata = "build_metadata.AdditionalFiles.JsonRpcReference";

    /// <summary>Gets the name of the assembly that a file describes, or an empty text for any other additional file.</summary>
    public static string GetAssembly(AdditionalText file, AnalyzerConfigOptionsProvider options) => options.GetOptions(file).TryGetValue(AssemblyMetadata, out var assembly) ? assembly : "";

    /// <summary>
    /// Finds the texts of descriptions.
    /// </summary>
    /// <remarks>
    /// Another build can have left an old file, or half of one. So a text that is not there is no error, and a mistake only ends the reading.
    /// </remarks>
    /// <param name="file">The file.</param>
    /// <param name="assembly">The name of its assembly.</param>
    /// <param name="sources">The places of all descriptions, also those of other assemblies. The file is only read when it can have one of them.</param>
    /// <param name="cancellationToken">Ends the reading.</param>
    public static IEnumerable<(DescriptionSource Source, string Text)> Read(AdditionalText file, string assembly, EquatableArray<DescriptionSource> sources, CancellationToken cancellationToken)
    {
        // Not all file systems know upper and lower case, so the name of a file can differ from the one of the assembly
        var missing = sources.Where(source => string.Equals(source.Assembly, assembly, StringComparison.OrdinalIgnoreCase)).GroupBy(static source => source.Id, StringComparer.Ordinal).ToDictionary(static group => group.Key, static group => group.ToArray(), StringComparer.Ordinal);
        var result = new List<(DescriptionSource, string)>();
        if (missing.Count == 0 || file.GetText(cancellationToken) is not { } text) return result;
        try
        {
            using var reader = XmlReader.Create(new StringReader(text.ToString()));
            reader.Read();
            while (!reader.EOF && missing.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "member")
                {
                    reader.Read();
                }
                else if (reader.GetAttribute("name") is { } id && missing.TryGetValue(id, out var places))
                {
                    // Not XNode.ReadFrom, which also reads the start of the next element: a mistake there would lose this one
                    using var member = reader.ReadSubtree();
                    var documentation = new Documentation(XElement.Load(member, LoadOptions.PreserveWhitespace));
                    result.AddRange(places.Select(place => (place, documentation.GetText(place.Element, place.Parameter))).Where(static item => item.Item2.Length > 0));
                    missing.Remove(id);
                }
                else
                {
                    reader.Skip();
                }
            }
        }
        catch (XmlException)
        {
            // What was read before the mistake is good
        }

        return result;
    }
}
