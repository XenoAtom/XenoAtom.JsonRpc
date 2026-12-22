// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text;

namespace XenoAtom.JsonRpc.Generators;

/// <summary>
/// Writes JSON with two spaces for each level and <c>\n</c> at the end of each line, the same on each computer. The generator has no <c>System.Text.Json</c> that it could use.
/// </summary>
internal sealed class JsonText
{
    private readonly StringBuilder _text = new();
    private int _level;
    private bool _isEmpty = true;

    public void StartObject(string? name = null) => Start(name, '{');

    public void EndObject() => End('}');

    public void StartArray(string name) => Start(name, '[');

    public void EndArray() => End(']');

    /// <summary>Writes a value that is JSON already.</summary>
    /// <param name="name">The name of the member, or null in an array.</param>
    /// <param name="json">The value.</param>
    public void Write(string? name, string json)
    {
        StartValue(name);
        _text.Append(json);
    }

    /// <summary>Writes a list of texts, each on a line of its own.</summary>
    public void WriteArray(string name, IEnumerable<string> values)
    {
        StartArray(name);
        foreach (var value in values) Write(null, Literals.ToJson(value));
        EndArray();
    }

    /// <summary>Gets the text, with a line break at its end.</summary>
    public override string ToString() => _text + "\n";

    private void Start(string? name, char bracket)
    {
        StartValue(name);
        _text.Append(bracket);
        _level++;
        _isEmpty = true;
    }

    private void End(char bracket)
    {
        _level--;
        if (!_isEmpty) NewLine();
        _text.Append(bracket);
        _isEmpty = false;
    }

    private void StartValue(string? name)
    {
        if (!_isEmpty) _text.Append(',');
        if (_level > 0) NewLine();
        _isEmpty = false;
        if (name is not null) _text.Append(Literals.ToJson(name)).Append(": ");
    }

    private void NewLine() => _text.Append('\n').Append(' ', _level * 2);
}
