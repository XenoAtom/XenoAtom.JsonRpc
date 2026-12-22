// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace XenoAtom.JsonRpc.Build;

/// <summary>
/// A file that a source generator put into an assembly with a <c>[JsonRpcGeneratedFile]</c>.
/// </summary>
internal sealed class GeneratedFile(string path, string content)
{
    private const string AttributeNamespace = "XenoAtom.JsonRpc.Generated";
    private const string AttributeName = "JsonRpcGeneratedFileAttribute";

    public string Path { get; } = path;

    public string Content { get; } = content;

    /// <summary>
    /// Gets the files of an assembly. It is only read and never loaded, so it can be for any platform, and nothing keeps it open.
    /// </summary>
    public static List<GeneratedFile> Read(string assembly)
    {
        var result = new List<GeneratedFile>();
        using var stream = new FileStream(assembly, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var file = new PEReader(stream);
        var metadata = file.GetMetadataReader();
        foreach (var handle in metadata.GetAssemblyDefinition().GetCustomAttributes())
        {
            var attribute = metadata.GetCustomAttribute(handle);
            if (!IsGeneratedFile(metadata, attribute.Constructor)) continue;

            // ECMA-335 II.23.3: a prolog, the arguments of the constructor, then the properties, which are not needed here
            var value = metadata.GetBlobReader(attribute.Value);
            if (value.ReadUInt16() == 1 && value.ReadSerializedString() is { } path && value.ReadSerializedString() is { } content) result.Add(new GeneratedFile(path, content));
        }

        return result;
    }

    private static bool IsGeneratedFile(MetadataReader metadata, EntityHandle constructor)
    {
        if (constructor.Kind != HandleKind.MemberReference) return false;
        var type = metadata.GetMemberReference((MemberReferenceHandle)constructor).Parent;
        if (type.Kind != HandleKind.TypeReference) return false;
        var reference = metadata.GetTypeReference((TypeReferenceHandle)type);
        return metadata.StringComparer.Equals(reference.Name, AttributeName) && metadata.StringComparer.Equals(reference.Namespace, AttributeNamespace);
    }
}
