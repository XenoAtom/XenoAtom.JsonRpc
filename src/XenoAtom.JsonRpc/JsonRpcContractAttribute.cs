// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// Makes an interface a contract: the source generator writes its client, its service side and its description.
/// </summary>
/// <param name="name">The name of the contract, for example <c>sample.clock</c>. It starts the name of each method on the wire.</param>
/// <param name="version">The major version, from 1. A change that would break a client needs a new one.</param>
/// <remarks>
/// Another attribute can derive from this one. The generator finds the values by the names of the constructor parameters, <paramref name="name"/> and <paramref name="version"/>, and does not run the constructor. So a constructor that changes them is an error.
/// </remarks>
[AttributeUsage(AttributeTargets.Interface, Inherited = false)]
public class JsonRpcContractAttribute(string name, int version) : Attribute
{
    /// <summary>Gets the name of the contract.</summary>
    public string Name { get; } = name;

    /// <summary>Gets the major version of the contract.</summary>
    public int Version { get; } = version;

    /// <summary>Gets or sets the minor version. It gets higher with each addition to a published contract.</summary>
    public int Minor { get; set; }

    /// <summary>
    /// Gets or sets the <see cref="System.Text.Json.Serialization.JsonSerializerContext"/> that knows the types of the contract.
    /// A contract that uses only simple types (<see langword="bool"/>, numbers, <see langword="string"/>, <see cref="Guid"/>, dates, times, <c>byte[]</c> and <see cref="ReadOnlyMemory{T}"/> of bytes) does not need one.
    /// </summary>
    public Type? Json { get; set; }

    /// <summary>Gets or sets how many attachments one call or one answer can carry. With 0, the default, this contract never carries attachments.</summary>
    public int MaxAttachments { get; set; }
}
