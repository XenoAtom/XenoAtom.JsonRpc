// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// The permission that a caller needs for a method of a contract. <see cref="JsonRpcOptions.Authorize"/> of the service decides who has it.
/// </summary>
/// <param name="name">The name of the permission inside the contract: <c>set</c> in the contract <c>sample.clock</c> is the permission <c>sample.clock/set</c>.</param>
/// <remarks>
/// A permission belongs to the contract and not to one of its versions: it has the same name in each of them, without <c>.v2</c>.
/// Another attribute can derive from this one. The generator finds the name by the name of the constructor parameter, <paramref name="name"/>, which the constructor cannot change, and copies the other arguments into the description of the contract.
/// </remarks>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public class JsonRpcPermissionAttribute(string name) : Attribute
{
    /// <summary>Gets the name of the permission inside the contract.</summary>
    public string Name { get; } = name;
}
