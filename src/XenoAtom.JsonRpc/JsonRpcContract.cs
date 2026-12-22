// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace XenoAtom.JsonRpc;

/// <summary>
/// Finds the generated code of a contract, without reflection.
/// </summary>
/// <typeparam name="T">The interface with the <see cref="JsonRpcContractAttribute"/>.</typeparam>
public static class JsonRpcContract<T> where T : class
{
    private static JsonRpcContractInfo<T>? s_info;

    /// <summary>Gets the contract.</summary>
    /// <exception cref="InvalidOperationException">The interface has no generated code: it has no <see cref="JsonRpcContractAttribute"/>, or its assembly was compiled without the generator.</exception>
    public static JsonRpcContractInfo<T> Info => s_info ?? Find();

    /// <summary>
    /// For generated code, which calls it when its module is loaded.
    /// </summary>
    /// <param name="info">The contract.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void Register(JsonRpcContractInfo<T> info)
    {
        ArgumentNullException.ThrowIfNull(info);
        s_info = info;
    }

    private static JsonRpcContractInfo<T> Find()
    {
        // The runtime runs the initializer of a module when its code first runs, and typeof(T) alone is not that.
        RuntimeHelpers.RunModuleConstructor(typeof(T).Module.ModuleHandle);
        return s_info ?? throw new InvalidOperationException($"The interface {typeof(T)} has no generated code. It needs a [JsonRpcContract], and its project a reference to the package XenoAtom.JsonRpc.");
    }
}
