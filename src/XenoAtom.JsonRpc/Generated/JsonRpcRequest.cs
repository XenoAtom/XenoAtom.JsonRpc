// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace XenoAtom.JsonRpc.Generated;

/// <summary>
/// For generated code: a call whose parameters are being written. Exactly one of its methods ends it. When writing a parameter throws, the request is dropped.
/// </summary>
public readonly ref struct JsonRpcRequest
{
    private readonly IJsonRpcConnectionProvider _provider;
    private readonly JsonRpcMethodInfo _method;
    private readonly MessageWriter _writer;
    private readonly CancellationToken _cancellationToken;

    internal JsonRpcRequest(IJsonRpcConnectionProvider provider, JsonRpcMethodInfo method, CancellationToken cancellationToken)
    {
        _provider = provider;
        _method = method;
        _cancellationToken = cancellationToken;
        _writer = MessageWriter.BeginCall(method);
    }

    /// <summary>Gets the writer, inside of the object with the parameters.</summary>
    public Utf8JsonWriter Json => _writer.Json;

    /// <summary>
    /// Sends a call without a result, or adds it to the open group. For a one-way method the task ends when the message is sent, otherwise with the answer.
    /// </summary>
    /// <returns>The task of the call.</returns>
    public Task SendAsync()
    {
        var message = _writer.EndCall(_method);
        if (_cancellationToken.IsCancellationRequested)
        {
            message.Release();
            return Task.FromCanceled(_cancellationToken);
        }

        var call = new PendingVoidCall(_provider, _method, message, _cancellationToken);
        call.Start();
        return call.Task;
    }

    /// <summary>
    /// Sends a call with a result, or adds it to the open group.
    /// </summary>
    /// <typeparam name="T">The type of the result.</typeparam>
    /// <param name="type">Reads the result, from <see cref="JsonRpcTypes.ForAnswers"/>.</param>
    /// <returns>The task of the call.</returns>
    public Task<T> SendAsync<T>(JsonTypeInfo<T> type)
    {
        ArgumentNullException.ThrowIfNull(type);
        var message = _writer.EndCall(_method);
        if (_cancellationToken.IsCancellationRequested)
        {
            message.Release();
            return Task.FromCanceled<T>(_cancellationToken);
        }

        var call = new PendingCall<T>(_provider, _method, message, type, _cancellationToken);
        call.Start();
        return call.Task;
    }

    /// <summary>
    /// Sends a call that returns an object, or adds it to the open group.
    /// </summary>
    /// <typeparam name="T">The interface of the object.</typeparam>
    /// <param name="type">The methods of the object.</param>
    /// <returns>The task of the call. Its result is a client with a connection of its own, or <see langword="null"/> when the method has <see cref="JsonRpcMethodFlags.NullableResult"/>.</returns>
    public Task<T> SendObjectAsync<T>(JsonRpcContractInfo<T> type) where T : class, IAsyncDisposable
    {
        ArgumentNullException.ThrowIfNull(type);
        var message = _writer.EndCall(_method);
        if (_cancellationToken.IsCancellationRequested)
        {
            message.Release();
            return Task.FromCanceled<T>(_cancellationToken);
        }

        var call = new PendingObjectCall<T>(_provider, _method, message, type, _cancellationToken);
        call.Start();
        return call.Task;
    }

    /// <summary>
    /// Keeps the call for a stream. Each enumeration sends it once, when its first value is asked for.
    /// </summary>
    /// <typeparam name="T">The type of a value.</typeparam>
    /// <param name="type">Reads a value, from <see cref="JsonRpcTypes.ForAnswers"/>.</param>
    /// <returns>The stream.</returns>
    public IAsyncEnumerable<T> Stream<T>(JsonTypeInfo<T> type)
    {
        ArgumentNullException.ThrowIfNull(type);
        var message = _writer.EndCall(_method);
        var stream = new RemoteStream<T>(_provider, _method, message.ToArray(), message.Attachments?.Items, type, _cancellationToken);
        message.Release();
        return stream;
    }
}
