// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.IO;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace XenoAtom.JsonRpc.Build;

/// <summary>
/// The MSBuild task of <c>XenoAtom.JsonRpc.targets</c> that reports published contracts and schemas which the project does not have any more.
/// </summary>
public sealed class FindRemovedContracts : Task
{
    /// <summary>Gets or sets the files in the folder of the published contracts that belong to no contract and no schema of the project.</summary>
    [Required]
    public ITaskItem[] Files { get; set; } = [];

    /// <inheritdoc />
    public override bool Execute()
    {
        foreach (var file in Files)
        {
            var path = file.GetMetadata("FullPath");
            try
            {
                var (name, content) = (Path.GetFileName(path), File.ReadAllText(path));
                if ((PublishedContract.CheckRemoved(name, content) ?? PublishedSchema.CheckRemoved(name, content)) is { } error) Log.LogError(null, error.Code, null, path, error.Line, 0, 0, 0, "{0}", error.Message);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Log.LogErrorFromException(exception);
            }
        }

        return !Log.HasLoggedErrors;
    }
}
