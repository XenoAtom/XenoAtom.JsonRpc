// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc.Generators;

/// <param name="Json">The document.</param>
/// <param name="Hash">The hash of the document without the text of its documentation.</param>
internal readonly record struct ContractDescription(string Json, string Hash);

/// <summary>
/// Writes the public description of a contract, an OpenRPC document.
/// </summary>
internal static class OpenRpcWriter
{
    /// <summary>
    /// Writes the description of a contract. It is empty until step 10 of the plan.
    /// </summary>
    public static ContractDescription Write(ContractModel contract) => new("{}", "sha256:" + new string('0', 64));
}
