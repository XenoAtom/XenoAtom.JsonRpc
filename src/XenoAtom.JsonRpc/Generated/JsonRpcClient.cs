// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc.Generated;

/// <summary>
/// For generated code: the base class of the client of a contract or an object.
/// </summary>
public abstract class JsonRpcClient
{
    /// <summary>
    /// Creates a client.
    /// </summary>
    /// <param name="provider">Gives the connection for each call.</param>
    protected JsonRpcClient(IJsonRpcConnectionProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        Provider = provider;
    }

    internal IJsonRpcConnectionProvider Provider { get; }

    /// <summary>
    /// Begins a call. The caller writes the parameters into <see cref="JsonRpcRequest.Json"/>, by name and in their order, then calls one of the methods of the request.
    /// </summary>
    /// <param name="method">The method.</param>
    /// <param name="cancellationToken">The token of the caller.</param>
    /// <returns>The request. When a call is not possible, for example because a limit is reached, the task of the request fails and not this method.</returns>
    protected JsonRpcRequest Begin(JsonRpcMethodInfo method, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(method);
        return new JsonRpcRequest(Provider, method, cancellationToken);
    }

    /// <summary>
    /// Ends the object of this client: closes the connection that exists only for it.
    /// </summary>
    /// <returns>The task of <see cref="JsonRpcConnection.CloseAsync"/>.</returns>
    /// <exception cref="InvalidOperationException">The client is not the one of an object.</exception>
    protected ValueTask CloseAsync() => (Provider as JsonRpcConnection ?? throw new InvalidOperationException("The client has no connection of its own.")).CloseAsync();
}
