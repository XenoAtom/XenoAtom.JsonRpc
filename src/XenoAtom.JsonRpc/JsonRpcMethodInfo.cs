// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.ComponentModel;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using XenoAtom.JsonRpc.Generated;

namespace XenoAtom.JsonRpc;

/// <summary>
/// A method of a contract.
/// </summary>
public sealed class JsonRpcMethodInfo
{
    private readonly string[] _parameters;

    /// <summary>
    /// For generated code.
    /// </summary>
    /// <param name="name">The full name on the wire.</param>
    /// <param name="flags">What the attributes and the result of the method say.</param>
    /// <param name="parameters">The names of the parameters on the wire, at most 32.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public JsonRpcMethodInfo(string name, JsonRpcMethodFlags flags, params string[] parameters) : this(name, flags, parameters, parameters is { Length: > 0 })
    {
    }

    /// <summary>For <see cref="JsonRpcDynamicClient"/>, which does not know the parameters.</summary>
    /// <param name="name">The full name on the wire.</param>
    /// <param name="flags">What is known of the method.</param>
    /// <param name="parameters">The names of the parameters. When there are none, <see cref="JsonRpcRequest.Json"/> is not inside of an object.</param>
    /// <param name="hasParameters">Whether a call has parameters.</param>
    internal JsonRpcMethodInfo(string name, JsonRpcMethodFlags flags, string[] parameters, bool hasParameters)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(parameters.Length, 32);
        Name = name;
        Flags = flags;
        _parameters = parameters;
        NameUtf8 = Encoding.UTF8.GetBytes(name);
        CallHead = [.. ",\"method\":\""u8, .. JsonEncodedText.Encode(name, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).EncodedUtf8Bytes, .. hasParameters ? "\",\"params\":"u8 : "\""u8];
        ParametersUtf8 = Array.ConvertAll(parameters, Encoding.UTF8.GetBytes);
    }

    /// <summary>Gets the full name on the wire, for example <c>sample.clock/setTime</c>.</summary>
    public string Name { get; }

    /// <summary>Gets the names of the parameters on the wire, without the cancellation token.</summary>
    public IReadOnlyList<string> Parameters => _parameters;

    /// <summary>Gets the permission that a caller needs, for example <c>sample.clock/set</c>, or <see langword="null"/>.</summary>
    public string? Permission { get; init; }

    /// <summary>Gets the time of <see cref="DeadlineAttribute"/>, or <see langword="null"/> for the one of the connection.</summary>
    public TimeSpan? Deadline { get; init; }

    /// <summary>Gets how many attachments a call or an answer can carry.</summary>
    public int MaxAttachments { get; init; }

    /// <summary>Gets whether the method has a <see cref="OneWayAttribute"/>.</summary>
    public bool IsOneWay => (Flags & JsonRpcMethodFlags.OneWay) != 0;

    /// <summary>Gets whether the method has an <see cref="IdempotentAttribute"/>.</summary>
    public bool IsIdempotent => (Flags & JsonRpcMethodFlags.Idempotent) != 0;

    /// <summary>Gets whether the method returns an <see cref="IAsyncEnumerable{T}"/>.</summary>
    public bool IsStream => (Flags & JsonRpcMethodFlags.Stream) != 0;

    /// <summary>Gets whether the method returns an object with a connection of its own. See <see cref="JsonRpcObjectAttribute"/>.</summary>
    public bool ReturnsObject => (Flags & JsonRpcMethodFlags.Object) != 0;

    /// <summary>For generated code: gets the parameters that a call can leave out, the first one in the lowest bit.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public uint OptionalParameters { get; init; }

    internal JsonRpcMethodFlags Flags { get; }

    /// <summary>Gets whether the result can be <see langword="null"/>.</summary>
    internal bool HasNullableResult => (Flags & JsonRpcMethodFlags.NullableResult) != 0;

    internal byte[] NameUtf8 { get; }

    /// <summary>Gets what follows the id in a call, up to the parameters.</summary>
    internal byte[] CallHead { get; }

    internal byte[][] ParametersUtf8 { get; }

    /// <inheritdoc />
    public override string ToString() => Name;
}
