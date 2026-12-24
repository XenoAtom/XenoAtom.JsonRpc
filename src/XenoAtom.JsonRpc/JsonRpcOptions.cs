// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text.Json;

namespace XenoAtom.JsonRpc;

/// <summary>
/// The settings of a <see cref="JsonRpcConnection"/>. They cannot change once they are made, so several connections can share them.
/// </summary>
public sealed class JsonRpcOptions
{
    /// <summary>The settings that a connection uses when it gets none.</summary>
    internal static JsonRpcOptions Default { get; } = new();

    /// <summary>
    /// Gets the context on which the methods of services start. Without one, they start where the transport received the message. A method that is called while the code already runs on this context starts at once.
    /// </summary>
    /// <remarks>
    /// Results and the values of streams are also written there, directly after the method has ended. So a method can return an object that the service changes later on the same context.
    /// The context has to work until <see cref="JsonRpcConnection.Completion"/> has ended.
    /// </remarks>
    public SynchronizationContext? Context { get; init; }

    /// <summary>Gets an object of the application for the connection, for example who the caller is. It is <see cref="JsonRpcConnection.State"/>.</summary>
    public object? State { get; init; }

    /// <summary>
    /// Gets the method that decides whether the other side has a permission. It is asked before the parameters of the call are read, and only for a method with a <see cref="JsonRpcPermissionAttribute"/>.
    /// It must answer fast, because no other message is read meanwhile. An exception refuses the call.
    /// </summary>
    /// <remarks>Without this method every call is allowed.</remarks>
    public Func<JsonRpcAuthorization, bool>? Authorize { get; init; }

    /// <summary>
    /// Gets the method that is told about an unexpected exception of a service. The caller gets only <see cref="JsonRpcFailure.Reference"/>. An exception of this method is ignored.
    /// </summary>
    public Action<JsonRpcFailure>? OnFailure { get; init; }

    /// <summary>
    /// Gets whether calls tell the current <see cref="System.Diagnostics.Activity"/> to the other side, and methods of services get an activity of their own when somebody listens to the source <c>XenoAtom.JsonRpc</c>. The default is <see langword="true"/>.
    /// </summary>
    /// <remarks>The first use of <see cref="System.Diagnostics.Activity"/> in a process takes about 0.2 ms with NativeAOT and 5 ms without. A program that must start fast and does not trace can save this time.</remarks>
    public bool IsTracingEnabled { get; init; } = true;

    /// <summary>Gets how long a call can take when its method has no <see cref="DeadlineAttribute"/>. The default is 10 seconds. <see cref="Timeout.InfiniteTimeSpan"/> means no deadline.</summary>
    public TimeSpan Deadline { get; init { ArgumentOutOfRangeException.ThrowIfLessThan(value, Timeout.InfiniteTimeSpan); field = value; } } = TimeSpan.FromSeconds(10);

    /// <summary>Gets the clock for the deadlines. A test can replace it.</summary>
    public TimeProvider TimeProvider { get; init { ArgumentNullException.ThrowIfNull(value); field = value; } } = TimeProvider.System;

    /// <summary>
    /// Gets the largest size of a message in bytes. The default is 64 KiB. A call that would be larger fails with <see cref="JsonRpcErrorCodes.Exhausted"/>. A larger message from the other side ends the connection.
    /// </summary>
    public int MaxMessageBytes { get; init { ArgumentOutOfRangeException.ThrowIfLessThan(value, 1024); field = value; } } = 64 * 1024;

    /// <summary>
    /// Gets how many bytes can wait to be sent. The default is 1 MiB. When more answers wait, no message is read until the other side has read so many of them that half is left. When more calls wait, a new call fails with <see cref="JsonRpcErrorCodes.Exhausted"/>.
    /// </summary>
    /// <remarks>An answer counts with all the memory that it holds while it waits: 168 bytes for one with a text of 40 bytes. A call counts with the length of its message. Answers that wait for the slowest call of their group leave without it when they exceed the limit together with the others.</remarks>
    public int MaxQueuedBytes { get; init { ArgumentOutOfRangeException.ThrowIfLessThan(value, 1024); field = value; } } = 1024 * 1024;

    /// <summary>Gets how many calls can run at the same time in each direction. The default is 256. Further ones fail with <see cref="JsonRpcErrorCodes.Exhausted"/>. Waiting for the next value of a stream does not count. When as many cancelled calls for a stream have no answer yet, a client opens no further stream.</summary>
    public int MaxCalls { get; init { ArgumentOutOfRangeException.ThrowIfLessThan(value, 1); field = value; } } = 256;

    /// <summary>
    /// Gets how many streams the other side can have open at the same time. The default is 64. Further ones fail with <see cref="JsonRpcErrorCodes.Exhausted"/>.
    /// </summary>
    /// <remarks>A stream that the other side has stopped does not count, so it can open another one at once. The code of the service can take longer to end: as many streams again can be in this state. When more of them are stopped before the first ones have ended, a new one fails too.</remarks>
    public int MaxStreams { get; init { ArgumentOutOfRangeException.ThrowIfLessThan(value, 1); field = value; } } = 64;

    /// <summary>
    /// Gets the method that makes the connection of an object that a service returns, see <see cref="JsonRpcObjectAttribute"/>: the transport of this side, and the attachment that becomes the other end, for example the second descriptor of a pair of sockets.
    /// </summary>
    /// <remarks>
    /// <para>The library sends the attachment with the answer and disposes it as any other one. When nobody opens it, this must end the transport of this side. The method runs on <see cref="Context"/> when there is one.</para>
    /// <para>Without this method, and on a transport without attachments, a method that returns an object is not there: a call fails with <see cref="JsonRpcErrorCodes.MethodNotFound"/> before the service is asked.</para>
    /// </remarks>
    public Func<(IJsonRpcTransport Own, IDisposable ForPeer)>? CreateObjectPair { get; init; }

    /// <summary>
    /// Gets the method that makes a transport of the attachment that arrives with an object. The transport then owns the attachment. When the method throws, the library disposes the attachment, and the call fails.
    /// </summary>
    /// <remarks>
    /// <para>The method runs on the thread that reads the message, which can be any thread: unlike for <see cref="CreateObjectPair"/>, the library does not switch to <see cref="Context"/>. It must not wait, because the connection reads no other message meanwhile.</para>
    /// <para>Without this method, a call that returns an object fails with <see cref="JsonRpcErrorCodes.WrongState"/> before it is sent.</para>
    /// </remarks>
    public Func<IDisposable, IJsonRpcTransport>? OpenObject { get; init; }

    /// <summary>
    /// Gets how many objects the services of a connection can have at the same time. The default is 64. A further call that returns one fails with <see cref="JsonRpcErrorCodes.Exhausted"/>.
    /// </summary>
    /// <remarks>An object counts until its <see cref="IAsyncDisposable.DisposeAsync"/> has ended, so shortly after its caller has disposed the client it can still count. Those that objects return count too, for the first connection.</remarks>
    public int MaxObjects { get; init { ArgumentOutOfRangeException.ThrowIfLessThan(value, 1); field = value; } } = 64;

    /// <summary>Gets how many calls a <see cref="JsonRpcGroup"/> can have for one connection. The default is 64. The call that does not fit fails when it is made. More calls from the other side fail with <see cref="JsonRpcErrorCodes.Exhausted"/>.</summary>
    public int MaxGroupCalls { get; init { ArgumentOutOfRangeException.ThrowIfLessThan(value, 1); field = value; } } = 64;

    /// <summary>Gets how deep the objects and arrays of a message can be nested. The default is 32. A deeper message is an invalid request.</summary>
    public int MaxDepth { get; init { ArgumentOutOfRangeException.ThrowIfLessThan(value, 8); field = value; } } = 32;
}
