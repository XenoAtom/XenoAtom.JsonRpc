// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

/// <summary>
/// The codes of <see cref="JsonRpcException.Code"/>. A contract defines its own errors with codes from 1.
/// </summary>
public static class JsonRpcErrorCodes
{
    /// <summary>The message is not JSON.</summary>
    public const int ParseError = -32700;

    /// <summary>The message is JSON, but not a valid call.</summary>
    public const int InvalidRequest = -32600;

    /// <summary>The service does not have the method.</summary>
    public const int MethodNotFound = -32601;

    /// <summary>A parameter is missing, unknown or has a wrong value.</summary>
    public const int InvalidParams = -32602;

    /// <summary>The service failed in an unexpected way. <see cref="JsonRpcException.Reference"/> finds the reason in its log.</summary>
    public const int InternalError = -32603;

    /// <summary>The stream does not exist, or it has ended.</summary>
    public const int UnknownStream = -32001;

    /// <summary>The caller does not have <see cref="JsonRpcException.Permission"/>.</summary>
    public const int Denied = -32010;

    /// <summary>The connection has ended. <see cref="JsonRpcException.MayHaveRun"/> tells whether the call can have run.</summary>
    public const int Unavailable = -32011;

    /// <summary>The call took longer than its deadline.</summary>
    public const int DeadlineExceeded = -32012;

    /// <summary>A limit was reached, for example the size of a message or the number of calls.</summary>
    public const int Exhausted = -32013;

    /// <summary>Something that the caller named does not exist.</summary>
    public const int NotFound = -32014;

    /// <summary>The call is not possible in the current state.</summary>
    public const int WrongState = -32015;

    /// <summary>The call was cancelled.</summary>
    public const int Cancelled = -32800;
}
