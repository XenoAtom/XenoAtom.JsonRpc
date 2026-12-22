// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// An unexpected exception of a service, for <see cref="JsonRpcOptions.OnFailure"/>.
/// </summary>
public readonly struct JsonRpcFailure
{
    internal JsonRpcFailure(JsonRpcConnection connection, JsonRpcMethodInfo? method, string reference, Exception exception)
    {
        Connection = connection;
        Method = method;
        Reference = reference;
        Exception = exception;
    }

    /// <summary>Gets the connection of the caller.</summary>
    public JsonRpcConnection Connection { get; }

    /// <summary>Gets the method that failed, or <see langword="null"/> when the failure is not one of a method.</summary>
    public JsonRpcMethodInfo? Method { get; }

    /// <summary>Gets the random reference that the caller got as <see cref="JsonRpcException.Reference"/>.</summary>
    public string Reference { get; }

    /// <summary>Gets the exception. The caller did not get it.</summary>
    public Exception Exception { get; }
}
