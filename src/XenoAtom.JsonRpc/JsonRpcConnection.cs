// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// One connection between two sides. Each side can serve contracts and call those of the other one.
/// </summary>
/// <remarks>
/// <para>A connection has no thread of its own. Messages are read where the transport receives them, or on <see cref="JsonRpcOptions.Context"/>. Calls can be made from any thread.</para>
/// <para>The calls of the other side start in the order in which they arrive, and can overlap at an <c>await</c>. Each call ends exactly once: with its result, an error, its cancellation, its deadline or the end of the connection.</para>
/// </remarks>
public sealed class JsonRpcConnection : IJsonRpcConnectionProvider, IAsyncDisposable
{
    /// <summary>
    /// Creates a connection. It reads nothing before <see cref="Start"/>.
    /// </summary>
    /// <param name="transport">The transport. The connection owns it and disposes it.</param>
    /// <param name="options">The settings, or <see langword="null"/> for the default ones.</param>
    public JsonRpcConnection(IJsonRpcTransport transport, JsonRpcOptions? options = null)
    {
        throw new NotImplementedException();
    }

    /// <summary>Gets the connection of the caller, in a method of a service and in what it awaits. Elsewhere it is <see langword="null"/>.</summary>
    public static JsonRpcConnection? Current => throw new NotImplementedException();

    /// <summary>Gets <see cref="JsonRpcOptions.State"/>.</summary>
    public object? State => throw new NotImplementedException();

    /// <summary>
    /// Gets a task that ends when the connection has ended and none of its service methods runs anymore.
    /// It fails with a <see cref="JsonRpcException"/> when there is a reason: the one that the other side sent, a message that is not allowed, or an exception of the transport.
    /// </summary>
    public Task Completion => throw new NotImplementedException();

    /// <summary>
    /// Offers a contract to the other side. The connection does not dispose the service.
    /// </summary>
    /// <typeparam name="T">The interface with the <see cref="JsonRpcContractAttribute"/>.</typeparam>
    /// <param name="service">The object that does the work. Several connections can share it.</param>
    /// <exception cref="InvalidOperationException">The connection has started, it already serves this contract, or the interface has no generated code.</exception>
    public void Serve<T>(T service) where T : class => throw new NotImplementedException();

    /// <summary>
    /// Gets a client for a contract of the other side. Its calls go through this connection.
    /// </summary>
    /// <typeparam name="T">The interface with the <see cref="JsonRpcContractAttribute"/>.</typeparam>
    /// <returns>The client. The library does not check that the other side serves the contract: a call fails with <see cref="JsonRpcErrorCodes.MethodNotFound"/> when it does not.</returns>
    /// <remarks><see cref="JsonRpcContractInfo{T}.CreateClient"/> creates a client that can change its connection.</remarks>
    /// <exception cref="InvalidOperationException">The interface has no generated code.</exception>
    public T GetClient<T>() where T : class => throw new NotImplementedException();

    /// <summary>
    /// Starts to read messages. Calls that were made before are sent now.
    /// </summary>
    /// <exception cref="InvalidOperationException">The connection has already started or ended.</exception>
    public void Start() => throw new NotImplementedException();

    /// <summary>
    /// Ends the connection. Open calls fail with <see cref="JsonRpcErrorCodes.Unavailable"/>, and the methods of services that still run are cancelled.
    /// </summary>
    /// <param name="reason">What to tell the other side, or <see langword="null"/>. Its <see cref="Completion"/> fails with this reason.</param>
    /// <returns>
    /// A task that ends when the transport is closed. It does not wait for the methods of services, so such a method can close its own connection: use <see cref="Completion"/> to wait for them. Closing twice does nothing.
    /// </returns>
    public ValueTask CloseAsync(JsonRpcException? reason = null) => throw new NotImplementedException();

    /// <summary>
    /// Ends the connection as <see cref="CloseAsync"/> does without a reason.
    /// </summary>
    /// <returns>A task that ends when the transport is closed.</returns>
    public ValueTask DisposeAsync() => CloseAsync();

    JsonRpcConnection IJsonRpcConnectionProvider.GetConnection() => this;
}
