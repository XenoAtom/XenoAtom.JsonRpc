// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// Makes an interface an object: a method of a contract can return it, and the caller then calls the methods of this one instance, over a connection that exists only for it.
/// </summary>
/// <remarks>
/// <para>The interface has <see cref="IAsyncDisposable"/> as its only base, and methods as a contract has them. An object can return further objects.
/// Its methods belong to the contract that returns it, with the same name, version, <see cref="JsonRpcContractAttribute.Json"/> and <see cref="JsonRpcContractAttribute.MaxAttachments"/>, which must be at least 1: the connection is an attachment of the answer.</para>
/// <para><b>The service</b> returns a new instance for each call. The library calls its <see cref="IAsyncDisposable.DisposeAsync"/> once when the connection of the object has ended, for whatever reason: the caller has disposed its client, has crashed, or never got the answer.
/// Before that, the methods that still run are cancelled and have ended. The connection has the same <see cref="JsonRpcOptions"/> as the one that created it.</para>
/// <para><b>The caller</b> gets a client, and disposes it to end the object. When the object has ended, its calls fail as those of any connection that has ended. They never go to another one.</para>
/// <para>An object also ends with the connection that created it. Between the two connections, messages have no order.</para>
/// <para>Another attribute can derive from this one.</para>
/// </remarks>
/// <example>
/// <code>
/// [JsonRpcContract("sample.files", 1, MaxAttachments = 1)]
/// public interface IFiles
/// {
///     Task&lt;IOpenFile&gt; OpenAsync(string name, CancellationToken cancellationToken);
/// }
///
/// [JsonRpcObject]
/// public interface IOpenFile : IAsyncDisposable
/// {
///     Task&lt;byte[]&gt; ReadAsync(int count, CancellationToken cancellationToken);
/// }
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Interface, Inherited = false)]
public class JsonRpcObjectAttribute : Attribute;
