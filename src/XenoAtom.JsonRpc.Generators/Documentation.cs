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

    /// <summary>The assembly and the id of a symbol whose text is only in the documentation file of a reference, or null.</summary>
    private readonly (string Assembly, string Id)? _reference;

    /// <param name="root">The element with the elements of the documentation, or null when there is none.</param>
    public Documentation(XElement? root) => _root = root;

    private Documentation(string assembly, string id) => _reference = (assembly, id);

    /// <summary>Gets the text of the <c>summary</c>.</summary>
    public Description Summary => Get("summary");

    /// <summary>Gets the text of <c>returns</c>.</summary>
    public Description Returns => Get("returns");

    /// <summary>Gets the text of a <c>param</c>.</summary>
    public Description GetParameter(string name) => Get("param", name);

    /// <summary>Gets the text of an element, or an empty text.</summary>
    /// <param name="name">The name of the element.</param>
    /// <param name="parameter">The name of the parameter of a <c>param</c>, or an empty text.</param>
    public string GetText(string name, string parameter = "") => GetText(_root?.Elements(name).FirstOrDefault(element => parameter.Length == 0 || (string?)element.Attribute("name") == parameter));

    public static Documentation Of(ISymbol symbol, CancellationToken cancellationToken)
    {
        // The definition, because a documentation file describes List<T> and not List<int>
        symbol = symbol.OriginalDefinition;
        var xml = symbol.GetDocumentationCommentXml(cancellationToken: cancellationToken);
        if (string.IsNullOrEmpty(xml)) xml = ReadComments(symbol, cancellationToken);
        if (string.IsNullOrEmpty(xml))
        {
            // An IDE gives the comments of a reference to the compiler. A build does not.
            var isCompiled = symbol.Locations.Any(static location => location.IsInMetadata);
            return isCompiled && symbol.GetDocumentationCommentId() is { } id ? new Documentation(symbol.ContainingAssembly.Name, id) : new Documentation(null);
        }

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

    private Description Get(string name, string parameter = "") =>
        _reference is var (assembly, id) ? new Description("", new EquatableArray<DescriptionSource>([new DescriptionSource(assembly, id, name, parameter)])) : GetText(name, parameter);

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
