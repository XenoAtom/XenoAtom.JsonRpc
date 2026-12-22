// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace XenoAtom.JsonRpc;

/// <summary>
/// The parent of a call, and the activities of the methods of services.
/// </summary>
/// <remarks>
/// The first use of <see cref="Activity"/> in a process takes time, so all uses are here, and nothing here runs without <see cref="JsonRpcOptions.IsTracingEnabled"/>.
/// The methods that others call are not inlined, because the JIT would load the types for the caller.
/// </remarks>
internal static class Tracing
{
    private static readonly ActivitySource s_source = new("XenoAtom.JsonRpc");

    /// <summary>Adds the current activity to a call that is written.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static MessageBuffer AddParent(MessageBuffer call) => Activity.Current is { IdFormat: ActivityIdFormat.W3C, Id: { } id } activity ? MessageWriter.AddTrace(call, id, activity.TraceStateString) : call;

    /// <summary>Forgets the current activity. It is not the parent of what this async method does.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void ClearCurrent()
    {
        if (Activity.Current is not null) Activity.Current = null;
    }

    /// <summary>Starts the activity of a method, when somebody listens.</summary>
    /// <param name="method">The method.</param>
    /// <param name="traceParent">The JSON value of <c>traceparent</c>, or nothing.</param>
    /// <param name="traceState">The JSON value of <c>tracestate</c>, or nothing.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static Activity? Start(JsonRpcMethodInfo method, ReadOnlySpan<byte> traceParent, ReadOnlySpan<byte> traceState)
    {
        if (!s_source.HasListeners()) return null;

        ActivityContext parent = default;
        if (!traceParent.IsEmpty) ActivityContext.TryParse(GetText(traceParent), GetText(traceState), isRemote: true, out parent);
        var activity = s_source.StartActivity(method.Name, ActivityKind.Server, parent);
        if (activity is { IsAllDataRequested: true })
        {
            activity.SetTag("rpc.system.name", "jsonrpc");
            activity.SetTag("rpc.method", method.Name);
        }
        return activity;
    }

    /// <summary>Ends the activity.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void Stop(Activity activity, JsonRpcException? error)
    {
        if (error is not null)
        {
            activity.SetStatus(ActivityStatusCode.Error, error.Message);
            if (activity.IsAllDataRequested) activity.SetTag("rpc.response.status_code", error.Code.ToString(CultureInfo.InvariantCulture));
        }
        activity.Stop();
    }

    private static string? GetText(ReadOnlySpan<byte> json)
    {
        if (json.IsEmpty) return null;
        var reader = ErrorReader.CreateReader(json);
        reader.Read();
        return Utf8Text.GetText(ref reader);
    }
}
