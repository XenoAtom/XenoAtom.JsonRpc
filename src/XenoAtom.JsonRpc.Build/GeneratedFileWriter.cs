// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace XenoAtom.JsonRpc.Build;

/// <summary>
/// Writes the files of an assembly, and compares the descriptions of contracts and the schemas of records with the published ones. The MSBuild task only calls it, so the tests need no MSBuild.
/// </summary>
/// <param name="outputFolder">The folder for all files. It belongs to this class: other files in it are deleted.</param>
/// <param name="contractsFolder">The folder with the published contracts and schemas. It does not need to exist.</param>
/// <param name="updateContracts">Whether to publish them.</param>
/// <param name="reportError">Is called with the path of a published file and its error.</param>
/// <param name="reportPublished">Is called with the path of each published file that was written.</param>
internal sealed class GeneratedFileWriter(string outputFolder, string contractsFolder, bool updateContracts, Action<string, ContractError> reportError, Action<string> reportPublished)
{
    private const string ContractExtension = ".openrpc.json";

    private static readonly UTF8Encoding s_encoding = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// Writes the files. Those that have the right content already are not touched.
    /// </summary>
    public void Write(IReadOnlyCollection<GeneratedFile> files)
    {
        outputFolder = Path.GetFullPath(outputFolder);
        contractsFolder = Path.GetFullPath(contractsFolder);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            var path = GetPath(outputFolder, file.Path);
            if (path is null)
            {
                reportError(outputFolder, new ContractError(ContractError.Unreadable, $"'{file.Path}' of a [JsonRpcGeneratedFile] is not the name of a file inside of a folder.", 0));
                continue;
            }

            paths.Add(path);
            if (!File.Exists(path) || File.ReadAllText(path) != file.Content) WriteFile(path, file.Content);
            var isSchema = PublishedSchema.IsSchema(file.Path, file.Content);
            if (isSchema || file.Path.EndsWith(ContractExtension, StringComparison.OrdinalIgnoreCase)) Publish(GetPath(contractsFolder, file.Path)!, file.Content, isSchema);
        }

        if (!Directory.Exists(outputFolder)) return;
        foreach (var path in Directory.GetFiles(outputFolder, "*", SearchOption.AllDirectories).Where(path => !paths.Contains(path))) File.Delete(path);
    }

    /// <summary>Compares a contract or a schema with the published one, and publishes it when this is asked and possible.</summary>
    private void Publish(string path, string content, bool isSchema)
    {
        // The builds for several target frameworks run at the same time, and each of them can publish the file. The first one writes it, and the others compare theirs with it.
        // Compared with the lock too, so nobody sees half of a file.
        using var mutex = updateContracts ? new Mutex(false, GetMutexName(path)) : null;
        var hasMutex = false;
        try
        {
            if (mutex is not null)
            {
                try
                {
                    hasMutex = mutex.WaitOne(TimeSpan.FromMinutes(1));
                }
                catch (AbandonedMutexException)
                {
                    hasMutex = true; // Another build was stopped
                }
            }

            string? published = File.Exists(path) ? File.ReadAllText(path) : null;
            if (published is not null)
            {
                var errors = isSchema ? PublishedSchema.Check(published, content) : PublishedContract.Check(published, content);

                // A contract needs a higher minor version. A schema has none: who asks for an update has seen the changes.
                if (isSchema && updateContracts) errors.RemoveAll(static error => error.Code == ContractError.NotPublished);
                foreach (var error in errors) reportError(path, error);

                // Never over a published file that something still needs. Git can have changed the line breaks.
                if (errors.Count > 0 || !updateContracts || published.Replace("\r\n", "\n") == content) return;
            }

            if (!updateContracts) return;
            WriteFile(path, content);
            reportPublished(path);
        }
        finally
        {
            if (hasMutex) mutex!.ReleaseMutex();
        }
    }

    private static string GetMutexName(string path)
    {
        // FNV-1a, because the hash of a string is another one in each process
        var hash = 14695981039346656037UL;
        foreach (var c in path.ToUpperInvariant()) hash = unchecked((hash ^ c) * 1099511628211UL);
        return $"XenoAtom.JsonRpc.{hash:x16}";
    }

    private static void WriteFile(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, s_encoding);
    }

    /// <summary>Gets the full path of a file, or null when it is outside of the folder.</summary>
    private static string? GetPath(string folder, string name)
    {
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return null;
        var prefix = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(Path.Combine(folder, name));
        return path.StartsWith(prefix, StringComparison.Ordinal) && path.Length > prefix.Length ? path : null;
    }
}
