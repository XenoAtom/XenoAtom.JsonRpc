// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc.Generators;

/// <summary>
/// The text that describes a type, a member or a parameter in a document.
/// </summary>
/// <param name="Text">The text in the source, or an empty text.</param>
/// <param name="Sources">The places in documentation files of references that can have a text. The first one that has it comes before <paramref name="Text"/>.</param>
internal sealed record Description(string Text, EquatableArray<DescriptionSource> Sources = default)
{
    public static implicit operator Description(string text) => new(text);

    /// <summary>Gets a description with this text, or with another one when this one has none.</summary>
    public Description Or(Description other)
    {
        if (Text.Length > 0) return this;
        if (Sources.Count == 0) return other;
        return new Description(other.Text, Sources.Concat(other.Sources).ToEquatableArray());
    }

    /// <summary>Takes the text of the first source that has one.</summary>
    public Description Fill(IReadOnlyDictionary<DescriptionSource, string> texts)
    {
        foreach (var source in Sources)
        {
            if (texts.TryGetValue(source, out var text)) return text;
        }

        return Sources.Count == 0 ? this : Text;
    }
}

/// <summary>
/// A place in the documentation file of a reference.
/// </summary>
/// <param name="Assembly">The name of the assembly.</param>
/// <param name="Id">The id of the member, for example <c>P:Sample.ClockState.Now</c>.</param>
/// <param name="Element">The name of the element: <c>summary</c>, <c>returns</c> or <c>param</c>.</param>
/// <param name="Parameter">The name of the parameter, or an empty text.</param>
internal sealed record DescriptionSource(string Assembly, string Id, string Element, string Parameter);

/// <summary>
/// Something without a description in the source. It is reported when no documentation file has one either.
/// </summary>
/// <param name="Diagnostic">What to report.</param>
/// <param name="Sources">The places that can still have a text.</param>
internal sealed record MissingDescription(DiagnosticModel Diagnostic, EquatableArray<DescriptionSource> Sources);
