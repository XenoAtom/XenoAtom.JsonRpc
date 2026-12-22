// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using Microsoft.CodeAnalysis;

namespace XenoAtom.JsonRpc.Generators;

/// <summary>
/// Writes the client, the service side and the description of each interface with a <c>[JsonRpcContract]</c>.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class JsonRpcGenerator : IIncrementalGenerator
{
    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
    }
}
