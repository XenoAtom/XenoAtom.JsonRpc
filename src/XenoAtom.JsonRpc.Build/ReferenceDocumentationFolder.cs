// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.IO;

namespace XenoAtom.JsonRpc.Build;

/// <summary>
/// A folder with copies of the documentation files of references. The MSBuild task only calls it, so the tests need no MSBuild.
/// </summary>
/// <param name="folder">The folder.</param>
/// <param name="log">Is called with a message for each file that cannot be copied.</param>
internal sealed class ReferenceDocumentationFolder(string folder, Action<string> log)
{
    private const string Extension = ".xmldoc";

    /// <summary>
    /// Copies the files whose content has changed, and does not touch the others.
    /// </summary>
    /// <param name="assemblies">The full paths of the assemblies.</param>
    /// <returns>The copies and the names of their assemblies. An assembly without a documentation file has none.</returns>
    public List<(string Path, string Assembly)> Copy(IEnumerable<string> assemblies)
    {
        var result = new List<(string, string)>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var assembly in assemblies)
        {
            var name = Path.GetFileNameWithoutExtension(assembly);
            var source = Path.ChangeExtension(assembly, ".xml");
            var copy = Path.Combine(folder, name + Extension);
            try
            {
                // Two references with the same name are possible with an alias. The compiler could not tell their files apart.
                if (!File.Exists(source) || !names.Add(name)) continue;
                CopyFile(source, copy);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Another build can write the file just now. The copy of the last build is better than nothing.
                log($"Cannot copy '{source}': {exception.Message}");
                if (!CanRead(copy)) continue;
            }

            result.Add((copy, name));
        }

        return result;
    }

    private static bool CanRead(string copy)
    {
        try
        {
            using var stream = File.OpenRead(copy);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void CopyFile(string source, string copy)
    {
        var content = File.ReadAllBytes(source);
        if (File.Exists(copy) && content.AsSpan().SequenceEqual(File.ReadAllBytes(copy))) return;
        Directory.CreateDirectory(folder);
        // A design-time build can update the copy while another compiler still reads it.
        var temporary = Path.Combine(folder, Path.GetRandomFileName());
        try
        {
            File.WriteAllBytes(temporary, content);
            if (File.Exists(copy)) File.Replace(temporary, copy, null);
            else File.Move(temporary, copy);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
