// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace XenoAtom.JsonRpc.Generators;

/// <summary>
/// The XML documentation of a symbol, as text.
/// </summary>
internal sealed class Documentation
{
    private readonly XElement? _root;

    private Documentation(XElement? root) => _root = root;

    /// <summary>Gets the text of the <c>summary</c>, or an empty text.</summary>
    public string Summary => GetText(_root?.Element("summary"));

    /// <summary>Gets the text of <c>returns</c>, or an empty text.</summary>
    public string Returns => GetText(_root?.Element("returns"));

    /// <summary>Gets the text of a <c>param</c>, or an empty text.</summary>
    public string GetParameter(string name) => GetText(_root?.Elements("param").FirstOrDefault(element => (string?)element.Attribute("name") == name));

    public static Documentation Of(ISymbol symbol, CancellationToken cancellationToken)
    {
        var xml = symbol.GetDocumentationCommentXml(cancellationToken: cancellationToken);
        if (string.IsNullOrEmpty(xml)) xml = ReadComments(symbol, cancellationToken);
        if (string.IsNullOrEmpty(xml)) return new Documentation(null);
        try
        {
            return new Documentation(XElement.Parse(xml, LoadOptions.PreserveWhitespace));
        }
        catch (XmlException)
        {
            // Half typed. The compiler reports it when the project writes its documentation.
            return new Documentation(null);
        }
    }

    // A project without GenerateDocumentationFile has its documentation as normal comments.
    private static string? ReadComments(ISymbol symbol, CancellationToken cancellationToken)
    {
        StringBuilder? builder = null;
        foreach (var reference in symbol.DeclaringSyntaxReferences)
        {
            foreach (var trivia in reference.GetSyntax(cancellationToken).GetLeadingTrivia())
            {
                if (!trivia.IsKind(SyntaxKind.SingleLineCommentTrivia)) continue;
                var text = trivia.ToString();
                if (text.StartsWith("///", StringComparison.Ordinal)) (builder ??= new StringBuilder("<doc>")).Append(text, 3, text.Length - 3).Append('\n');
            }
        }

        return builder?.Append("</doc>").ToString();
    }

    private static string GetText(XElement? element)
    {
        if (element is null) return "";
        var builder = new StringBuilder();
        Append(builder, element);
        return string.Join(" ", builder.ToString().Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
    }

    private static void Append(StringBuilder builder, XElement element)
    {
        foreach (var node in element.Nodes())
        {
            if (node is XText text) builder.Append(text.Value);
            else if (node is XElement { IsEmpty: true } reference) builder.Append(GetName(reference));
            else if (node is XElement { Name.LocalName: "para" or "item" } block) Append(builder.Append(' '), block);
            else if (node is XElement child) Append(builder, child);
        }
    }

    // <see langword="null"/>, <paramref name="time"/>, <see cref="M:Sample.IClock.SetTimeAsync(System.DateTimeOffset)"/>, <see href="https://…"/>, <br/>
    private static string GetName(XElement element)
    {
        var name = (string?)element.Attribute("langword") ?? (string?)element.Attribute("name") ?? (string?)element.Attribute("href");
        if (name is not null) return name;
        if ((string?)element.Attribute("cref") is not { } reference) return " ";

        // The compiler writes the number of type parameters, List`1. A project without a documentation file has what is in the source, List{T}.
        reference = Regex.Replace(reference, @"`+[0-9]+|\{[^{}]*\}", "");
        var end = reference.IndexOf('(');
        if (end >= 0) reference = reference.Substring(0, end);
        return reference.Substring(reference.LastIndexOfAny(['.', ':']) + 1);
    }
}
