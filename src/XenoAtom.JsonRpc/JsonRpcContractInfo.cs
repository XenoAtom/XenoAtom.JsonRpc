// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.ComponentModel;
using System.Text.Json;
using XenoAtom.JsonRpc.Generated;

namespace XenoAtom.JsonRpc;

/// <summary>
/// A contract, as the source generator saw it.
/// </summary>
public abstract class JsonRpcContractInfo
{
    private protected JsonRpcContractInfo(string name, int version, int minor, string hash)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(hash);
        Name = name;
        Version = version;
        Minor = minor;
        Hash = hash;
    }

    /// <summary>Gets the name of the contract, for example <c>sample.clock</c>.</summary>
    public string Name { get; }

    /// <summary>Gets the major version.</summary>
    public int Version { get; }

    /// <summary>Gets the minor version.</summary>
    public int Minor { get; }

    /// <summary>
    /// Gets the hash of the description without the text of its documentation, for example <c>sha256:…</c>. Two sides with the same hash have exactly the same contract.
    /// </summary>
    public string Hash { get; }

    /// <summary>Gets the methods, in the order of the interface.</summary>
    public abstract IReadOnlyList<JsonRpcMethodInfo> Methods { get; }

    /// <summary>
    /// Gets how many attachments one call or one answer of this contract can have: the highest <see cref="JsonRpcMethodInfo.MaxAttachments"/> of its methods. With 0 there are never any, so a transport can refuse them before it receives them.
    /// </summary>
    /// <remarks>It is not the limit of a message: a group has the attachments of all its calls. A transport that carries groups has to allow more, otherwise the calls that do not fit fail with <see cref="JsonRpcErrorCodes.Exhausted"/>. See <see cref="IJsonRpcTransport.MaxAttachments"/>.</remarks>
    public int MaxAttachments
    {
        get
        {
            var methods = Methods;
            var result = 0;
            for (var i = 0; i < methods.Count; i++) result = Math.Max(result, methods[i].MaxAttachments);
            return result;
        }
    }

    /// <summary>Gets the description of the contract, an <see href="https://spec.open-rpc.org/">OpenRPC</see> document in JSON.</summary>
    public abstract string Description { get; }

    /// <inheritdoc />
    public override string ToString() => $"{Name} {Version}.{Minor}";

    /// <summary>Creates what a connection needs to serve an object.</summary>
    /// <returns>The methods in the order of <see cref="Methods"/>, or <see langword="null"/> when the object does not implement the interface.</returns>
    internal abstract ServedMethod[]? CreateServedMethods(object service);
}

/// <summary>
/// A contract, as the source generator saw it. The generated code derives from this class.
/// </summary>
/// <typeparam name="T">The interface of the contract.</typeparam>
public abstract class JsonRpcContractInfo<T> : JsonRpcContractInfo where T : class
{
    /// <summary>
    /// For generated code.
    /// </summary>
    /// <param name="name">The name of the contract.</param>
    /// <param name="version">The major version.</param>
    /// <param name="minor">The minor version.</param>
    /// <param name="hash">The hash of the description.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    protected JsonRpcContractInfo(string name, int version, int minor, string hash) : base(name, version, minor, hash)
    {
    }

    /// <summary>
    /// Creates a client that asks a provider for its connection, once for each call.
    /// </summary>
    /// <param name="provider">The provider. A <see cref="JsonRpcConnection"/> is one that returns itself.</param>
    /// <returns>The client.</returns>
    public abstract T CreateClient(IJsonRpcConnectionProvider provider);

    /// <summary>
    /// For the connection: reads the parameters of a call, calls the method of the service and gives its task to <see cref="JsonRpcCall"/>.
    /// </summary>
    /// <param name="service">The service.</param>
    /// <param name="method">The position of the method in <see cref="JsonRpcContractInfo.Methods"/>.</param>
    /// <param name="json">The reader, before the first token of the parameters.</param>
    /// <param name="call">The call.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public abstract void Invoke(T service, int method, ref Utf8JsonReader json, JsonRpcCall call);

    internal sealed override ServedMethod[]? CreateServedMethods(object service)
    {
        if (service is not T typed) return null;
        var methods = new ServedMethod[Methods.Count];
        for (var i = 0; i < methods.Length; i++) methods[i] = new ServedMethod<T>(this, i, typed);
        return methods;
    }
}
