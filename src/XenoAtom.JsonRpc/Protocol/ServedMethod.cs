// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text.Json;
using XenoAtom.JsonRpc.Generated;

namespace XenoAtom.JsonRpc;

/// <summary>A method that a connection offers to the other side.</summary>
internal abstract class ServedMethod(JsonRpcMethodInfo method)
{
    internal JsonRpcMethodInfo Method { get; } = method;

    internal abstract void Invoke(ref Utf8JsonReader json, JsonRpcCall call);
}

internal sealed class ServedMethod<T>(JsonRpcContractInfo<T> contract, int index, T service) : ServedMethod(contract.Methods[index]) where T : class
{
    internal override void Invoke(ref Utf8JsonReader json, JsonRpcCall call) => contract.Invoke(service, index, ref json, call);
}
