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

    /// <summary>Keep the sources of each assembly separate so an edit that uses another assembly does not read this file again.</summary>
    public static EquatableArray<DescriptionSource> ForAssembly(EquatableArray<DescriptionSource> sources, string assembly) =>
        // The case of the file name can differ from that of the assembly.
        sources.Where(source => string.Equals(source.Assembly, assembly, StringComparison.OrdinalIgnoreCase)).ToEquatableArray();

    /// <summary>
    /// Finds the texts of descriptions.
    /// </summary>
    /// <remarks>
    /// Another build can have left an old file, or half of one. So a text that is not there is no error, and a mistake only ends the reading.
    /// </remarks>
    /// <param name="file">The file.</param>
    /// <param name="sources">The descriptions needed from this file.</param>
    /// <param name="cancellationToken">Ends the reading.</param>
    public static IEnumerable<(DescriptionSource Source, string Text)> Read(AdditionalText file, EquatableArray<DescriptionSource> sources, CancellationToken cancellationToken)
    {
        if (sources.Count == 0 || file.GetText(cancellationToken) is not { } text) return [];
        var missing = sources.GroupBy(static source => source.Id, StringComparer.Ordinal).ToDictionary(static group => group.Key, static group => group.ToArray(), StringComparer.Ordinal);
        var result = new List<(DescriptionSource, string)>();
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

    /// <summary>Indexes the texts once for all contracts and their diagnostics. The first file with a text wins.</summary>
    public static IReadOnlyDictionary<DescriptionSource, string> Index(EquatableArray<(DescriptionSource Source, string Text)> descriptions)
    {
        var texts = new Dictionary<DescriptionSource, string>();
        foreach (var (source, text) in descriptions)
        {
            if (!texts.ContainsKey(source)) texts.Add(source, text);
        }

        return texts;
    }
}
