// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// Gives a client its connection. The client asks for each call, so a provider can return a new connection after the other side has started again.
/// </summary>
public interface IJsonRpcConnectionProvider
{
    /// <summary>
    /// Gets the connection for the next call. It must not wait. Any thread can call it.
    /// </summary>
    /// <returns>A connection. When it has ended, the provider is asked once more, and then the call fails with <see cref="JsonRpcErrorCodes.Unavailable"/>, or with the reason with which the other side has closed the connection. <see cref="JsonRpcConnection.Closed"/> tells early that a new one is needed.</returns>
    /// <remarks>After a failure to send, the connection reads for up to one second what the other side sent before. When the provider still returns this connection, the call is not sent. It waits for that time and then gets the reason of the other side, if there is one.</remarks>
    /// <exception cref="JsonRpcException">There is no connection. The call fails with this exception.</exception>
    JsonRpcConnection GetConnection();
}
