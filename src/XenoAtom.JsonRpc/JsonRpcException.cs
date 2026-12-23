// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// An error of a call. A method of a service throws it to tell its caller about an error of the contract, and a client throws it when a call fails.
/// </summary>
/// <param name="code">One of <see cref="JsonRpcErrorCodes"/>, or an error of the contract, from 1.</param>
/// <param name="message">The message. The other side sees it.</param>
/// <param name="inner">The reason on this side, or <see langword="null"/>. It is never sent.</param>
/// <remarks>
/// An exception that a client received does not pass through a service by accident: when a method lets it escape, its own caller gets <see cref="JsonRpcErrorCodes.InternalError"/>, as with any other unexpected exception.
/// </remarks>
public sealed class JsonRpcException(int code, string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>Gets the code of the error.</summary>
    public int Code { get; } = code;

    /// <summary>Gets the permission that is missing, with <see cref="JsonRpcErrorCodes.Denied"/>, for example <c>sample.clock/set</c>.</summary>
    public string? Permission { get; init; }

    /// <summary>Gets the number to look for in the log of the service, with <see cref="JsonRpcErrorCodes.InternalError"/>.</summary>
    public string? Reference { get; init; }

    /// <summary>
    /// Gets whether the service may have run the call, with <see cref="JsonRpcErrorCodes.Unavailable"/>, <see cref="JsonRpcErrorCodes.DeadlineExceeded"/> and the reason with which the other side closed the connection. When it is <see langword="false"/>, the call has certainly not run.
    /// </summary>
    public bool MayHaveRun { get; init; }

    /// <summary>Whether a client made this exception from the answer or the end of a connection. See the remarks of the class.</summary>
    internal bool IsFromClient { get; set; }

    /// <summary>What a transport throws for a message above the limit.</summary>
    internal static JsonRpcException CreateTooLarge() => new(JsonRpcErrorCodes.Exhausted, "The message is too large");
}
