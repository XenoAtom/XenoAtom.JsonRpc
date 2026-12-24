// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.IO;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace XenoAtom.JsonRpc.Build;

/// <summary>
/// The MSBuild task of <c>XenoAtom.JsonRpc.targets</c>: writes the files that the source generators put into an assembly, and compares contracts and schemas with the published ones.
/// </summary>
public sealed class WriteJsonRpcFiles : Task
{
    /// <summary>Gets or sets the compiled assembly.</summary>
    [Required]
    public string Assembly { get; set; } = "";

    /// <summary>Gets or sets the folder for the files. Other files in it are deleted.</summary>
    [Required]
    public string OutputFolder { get; set; } = "";

    /// <summary>Gets or sets the folder with the published contracts and schemas.</summary>
    [Required]
    public string ContractsFolder { get; set; } = "";

    /// <summary>Gets or sets whether to write the published contracts and schemas.</summary>
    public bool UpdateContracts { get; set; }

    /// <inheritdoc />
    public override bool Execute()
    {
        try
        {
            new GeneratedFileWriter(
                OutputFolder,
                ContractsFolder,
                UpdateContracts,
                (file, error) => Log.LogError(null, error.Code, null, file, error.Line, 0, 0, 0, "{0}", error.Message),
                file => Log.LogMessage(MessageImportance.High, "Published {0}", file)).Write(GeneratedFile.Read(Assembly));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            Log.LogErrorFromException(exception);
        }

        return !Log.HasLoggedErrors;
    }
}
