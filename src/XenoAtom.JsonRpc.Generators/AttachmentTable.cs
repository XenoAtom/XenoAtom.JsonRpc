// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;

namespace XenoAtom.JsonRpc.Generators;

/// <summary>
/// The types with a <c>[assembly: JsonRpcAttachment]</c>, in the project and in the assemblies that it references.
/// </summary>
internal sealed class AttachmentTable
{
    // All contracts of a compilation use one table. It is gone with its compilation.
    private static readonly ConditionalWeakTable<Compilation, AttachmentTable> s_tables = new();

    private readonly Dictionary<ITypeSymbol, AttributeData> _attributes = new(SymbolEqualityComparer.Default);

    private AttachmentTable(Compilation compilation)
    {
        Add(compilation.Assembly);
        foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
        {
            // Most assemblies are those of .NET. Reading the attributes of all of them would take much longer than this check.
            if (assembly.Modules.Any(static module => module.ReferencedAssemblies.Any(static reference => reference.Name == "XenoAtom.JsonRpc"))) Add(assembly);
        }
    }

    public static AttachmentTable Get(Compilation compilation) => s_tables.GetValue(compilation, static key => new AttachmentTable(key));

    /// <summary>
    /// Gets the attribute of an attachment.
    /// </summary>
    public bool TryGet(ITypeSymbol type, out AttributeData attribute) => _attributes.TryGetValue(type, out attribute!);

    private void Add(IAssemblySymbol assembly)
    {
        foreach (var attribute in Attributes.FindAll(assembly, "JsonRpcAttachmentAttribute"))
        {
            // The first one counts, so a project can replace the converter of a library.
            if (Attributes.GetArgument(attribute, 0) is ITypeSymbol type && !_attributes.ContainsKey(type)) _attributes.Add(type, attribute);
        }
    }
}
