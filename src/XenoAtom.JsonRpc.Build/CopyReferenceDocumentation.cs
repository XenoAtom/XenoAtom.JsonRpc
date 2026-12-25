// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Collections.Generic;
using System.Linq;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace XenoAtom.JsonRpc.Build;

/// <summary>
/// The MSBuild task of <c>XenoAtom.JsonRpc.targets</c> that copies the documentation files of the references for the source generator. It never fails: without a file, only descriptions are missing.
/// </summary>
public sealed class CopyReferenceDocumentation : Task
{
    /// <summary>Gets or sets the assemblies. The documentation file of each one is beside it.</summary>
    [Required]
    public ITaskItem[] References { get; set; } = [];

    /// <summary>Gets or sets the folder for the copies.</summary>
    [Required]
    public string OutputFolder { get; set; } = "";

    /// <summary>Gets the copies, as additional files for the compiler. The metadata <c>JsonRpcReference</c> is the name of the assembly.</summary>
    [Output]
    public ITaskItem[] Files { get; private set; } = [];

    /// <inheritdoc />
    public override bool Execute()
    {
        var files = new ReferenceDocumentationFolder(OutputFolder, message => Log.LogMessage(MessageImportance.Low, "{0}", message)).Copy(References.Select(static reference => reference.GetMetadata("FullPath")));
        Files = [.. files.Select(static file => new TaskItem(file.Path, new Dictionary<string, string> { ["JsonRpcReference"] = file.Assembly, ["Visible"] = "false" }))];
        return true;
    }
}
