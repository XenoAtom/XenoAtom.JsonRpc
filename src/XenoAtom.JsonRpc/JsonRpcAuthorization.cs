// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// What <see cref="JsonRpcOptions.Authorize"/> decides about: whether the other side of a connection has a permission.
/// </summary>
public readonly struct JsonRpcAuthorization
{
    internal JsonRpcAuthorization(JsonRpcConnection connection, JsonRpcMethodInfo method, string permission)
    {
        Connection = connection;
        Method = method;
        Permission = permission;
    }

    /// <summary>Gets the connection of the caller. Its <see cref="JsonRpcConnection.State"/> can tell who the caller is.</summary>
    public JsonRpcConnection Connection { get; }

    /// <summary>Gets the method that is called.</summary>
    public JsonRpcMethodInfo Method { get; }

    /// <summary>Gets the permission that the method needs, for example <c>sample.clock/set</c>.</summary>
    public string Permission { get; }
}
