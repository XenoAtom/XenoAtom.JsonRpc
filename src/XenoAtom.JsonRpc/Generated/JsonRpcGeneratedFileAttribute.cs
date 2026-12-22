// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc.Generated;

/// <summary>
/// For generated code: a file that the build writes from the compiled assembly, such as the description of a contract. A source generator cannot write files itself.
/// </summary>
/// <param name="path">The name of the file, for example <c>sample.clock.openrpc.json</c>.</param>
/// <param name="content">The content.</param>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class JsonRpcGeneratedFileAttribute(string path, string content) : Attribute
{
    /// <summary>Gets the name of the file.</summary>
    public string Path { get; } = path;

    /// <summary>Gets the content.</summary>
    public string Content { get; } = content;

    /// <summary>Gets or sets the hash of what matters in the content, for example <c>sha256:…</c>.</summary>
    public string? Hash { get; set; }
}
