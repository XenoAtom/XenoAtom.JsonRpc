// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Diagnostics;
using System.Globalization;

namespace XenoAtom.JsonRpc;

/// <summary>
/// The activities of the methods of services, for tracing.
/// </summary>
internal static class ServiceActivity
{
    private static readonly ActivitySource s_source = new("XenoAtom.JsonRpc");

    /// <summary>Starts the activity of a method, when somebody listens.</summary>
    /// <param name="method">The method.</param>
    /// <param name="traceParent">The JSON value of <c>traceparent</c>, or nothing.</param>
    /// <param name="traceState">The JSON value of <c>tracestate</c>, or nothing.</param>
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
