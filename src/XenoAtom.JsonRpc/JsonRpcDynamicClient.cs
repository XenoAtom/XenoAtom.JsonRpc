// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text.Json;
using XenoAtom.JsonRpc.Generated;

namespace XenoAtom.JsonRpc;

/// <summary>
/// Calls methods of contracts that are not known at compile time, for example those of a description from <c>rpc.discover</c>. Parameters and results are JSON.
/// </summary>
/// <remarks>
/// <para>Its calls are those of a generated client: the same rules for cancellation, deadlines, limits, errors, and the end of a connection.</para>
/// <para>Which method of this class is right depends on the method that is called: <see cref="StreamAsync"/> for one with <c>x-stream</c> in its description, <see cref="SendOneWayAsync"/> for one with <c>x-one-way</c>, and <see cref="CallAsync"/> for all others.
/// A stream that is opened with <see cref="CallAsync"/> gives its first answer as the result, and stays open on the other side until the connection ends.</para>
/// <para>Parameters are an object with their names, an array with their positions, or <see langword="null"/>. They are copied, so their <see cref="JsonDocument"/> can be disposed when the method returns.</para>
/// <para>Attachments and objects with a connection of their own are not possible. A call that needs an attachment in its parameters fails with the error of the other side, and one whose answer has some, or is an object, fails with <see cref="JsonRpcErrorCodes.InternalError"/>. These are disposed.</para>
/// </remarks>
/// <example>
/// <code>
/// var client = new JsonRpcDynamicClient(connection);
/// var description = await client.CallAsync(new JsonRpcDynamicMethod("rpc.discover"), null, cancellationToken);
///
/// var setTime = new JsonRpcDynamicMethod("sample.clock/setTime") { Deadline = TimeSpan.FromSeconds(2) };
/// await client.CallAsync(setTime, JsonElement.Parse("""{"time":"2026-12-22T18:00:00Z"}"""), cancellationToken);
///
/// var watchState = new JsonRpcDynamicMethod("sample.clock/watchState") { IsIdempotent = true };
/// await foreach (var state in client.StreamAsync(watchState, null, cancellationToken)) Console.WriteLine(state);
/// </code>
/// </example>
public sealed class JsonRpcDynamicClient
{
    private readonly IJsonRpcConnectionProvider _provider;

    /// <summary>
    /// Creates a client.
    /// </summary>
    /// <param name="provider">Gives the connection for each call. A <see cref="JsonRpcConnection"/> gives itself.</param>
    /// <exception cref="ArgumentNullException"><paramref name="provider"/> is <see langword="null"/>.</exception>
    public JsonRpcDynamicClient(IJsonRpcConnectionProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _provider = provider;
    }

    /// <summary>
    /// Calls a method and waits for its answer.
    /// </summary>
    /// <param name="method">The method.</param>
    /// <param name="parameters">An object, an array, or <see langword="null"/> for a call without parameters.</param>
    /// <param name="cancellationToken">Cancels the call, also on the other side.</param>
    /// <returns>The result. It stays valid and needs no disposal. For a method without a result, or whose result is null, it is an element of the kind <see cref="JsonValueKind.Null"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="method"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="parameters"/> is neither an object nor an array.</exception>
    /// <exception cref="JsonRpcException">The task fails with it: the call has failed, for example with <see cref="JsonRpcErrorCodes.MethodNotFound"/>.</exception>
    /// <exception cref="OperationCanceledException">The task fails with it: <paramref name="cancellationToken"/> was cancelled.</exception>
    public Task<JsonElement> CallAsync(JsonRpcDynamicMethod method, JsonElement? parameters, CancellationToken cancellationToken)
        => Begin(method, JsonRpcMethodFlags.NullableResult, parameters, cancellationToken).SendAsync(JsonRpcTypes.JsonElement);

    /// <summary>
    /// Sends a call that has no answer. Nobody learns whether the method exists or fails.
    /// </summary>
    /// <param name="method">The method.</param>
    /// <param name="parameters">An object, an array, or <see langword="null"/> for a call without parameters.</param>
    /// <param name="cancellationToken">Cancels the call as long as it is not sent.</param>
    /// <returns>A task that ends when the call is sent.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="method"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="parameters"/> is neither an object nor an array.</exception>
    /// <exception cref="JsonRpcException">The task fails with it: the call cannot be sent.</exception>
    /// <exception cref="OperationCanceledException">The task fails with it: <paramref name="cancellationToken"/> was cancelled.</exception>
    public Task SendOneWayAsync(JsonRpcDynamicMethod method, JsonElement? parameters, CancellationToken cancellationToken)
        => Begin(method, JsonRpcMethodFlags.OneWay, parameters, cancellationToken).SendAsync();

    /// <summary>
    /// Gets the values of a stream. Each enumeration calls the method once, when its first value is asked for. Its end stops the stream on the other side.
    /// </summary>
    /// <param name="method">The method.</param>
    /// <param name="parameters">An object, an array, or <see langword="null"/> for a call without parameters.</param>
    /// <param name="cancellationToken">Cancels each enumeration.</param>
    /// <returns>The stream. Its values stay valid and need no disposal. The enumeration fails as the task of <see cref="CallAsync"/> does.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="method"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="parameters"/> is neither an object nor an array.</exception>
    public IAsyncEnumerable<JsonElement> StreamAsync(JsonRpcDynamicMethod method, JsonElement? parameters, CancellationToken cancellationToken)
        => Begin(method, JsonRpcMethodFlags.Stream | JsonRpcMethodFlags.NullableResult, parameters, cancellationToken).Stream(JsonRpcTypes.JsonElement);

    private JsonRpcRequest Begin(JsonRpcDynamicMethod method, JsonRpcMethodFlags kind, JsonElement? parameters, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(method);
        if (parameters is not { } value) return new JsonRpcRequest(_provider, method.GetInfo(kind, hasParameters: false), cancellationToken);
        if (value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array)) throw new ArgumentException($"Parameters are an object or an array, not {value.ValueKind}.", nameof(parameters));

        var request = new JsonRpcRequest(_provider, method.GetInfo(kind, hasParameters: true), cancellationToken);
        value.WriteTo(request.Json);
        request.Json.Flush();
        return request;
    }
}
