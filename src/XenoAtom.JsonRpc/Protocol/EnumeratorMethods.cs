// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text.Json;
using XenoAtom.JsonRpc.Generated;

namespace XenoAtom.JsonRpc;

/// <summary>
/// The two methods that each connection has for its open streams. They are those of StreamJsonRpc.
/// </summary>
internal static class EnumeratorMethods
{
    /// <summary>Asks for the next values. It can wait as long as the stream has none, so it has no deadline.</summary>
    internal static readonly JsonRpcMethodInfo Next = new("$/enumerator/next", JsonRpcMethodFlags.None, "token") { Deadline = Timeout.InfiniteTimeSpan };

    /// <summary>Stops a stream before its end.</summary>
    internal static readonly JsonRpcMethodInfo Abort = new("$/enumerator/abort", JsonRpcMethodFlags.None, "token");

    private static readonly ServedMethod s_next = new NextMethod();
    private static readonly ServedMethod s_abort = new AbortMethod();

    /// <summary>Gets one of the two methods for the other side, or <see langword="null"/>.</summary>
    internal static ServedMethod? Find(ReadOnlySpan<byte> name)
    {
        if (!name.StartsWith("$/enumerator/"u8)) return null;
        if (name.SequenceEqual("$/enumerator/next"u8)) return s_next;
        return name.SequenceEqual("$/enumerator/abort"u8) ? s_abort : null;
    }

    /// <summary>Reads the token. The tokens of this library are numbers from 1 on, so 0 is one that is not known.</summary>
    private static long ReadToken(ref Utf8JsonReader json, JsonRpcCall call)
    {
        long token = 0;
        uint seen = 0;
        while (call.NextParameter(ref json, ref seen, out _))
        {
            if (json.TokenType == JsonTokenType.Number && json.TryGetInt64(out token)) continue;
            token = 0;
            json.Skip();
        }
        return token;
    }

    private sealed class NextMethod() : ServedMethod(Next)
    {
        internal override void Invoke(ref Utf8JsonReader json, JsonRpcCall call) => call.ReturnNext(ReadToken(ref json, call));
    }

    private sealed class AbortMethod() : ServedMethod(Abort)
    {
        internal override void Invoke(ref Utf8JsonReader json, JsonRpcCall call) => call.ReturnAbort(ReadToken(ref json, call));
    }
}
