// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

// The open streams, of the services of this side and of the other one.
public sealed partial class JsonRpcConnection
{
    // The streams that the other side can ask for values. Most connections have none, and an idle one stays small.
    private Dictionary<long, ServedStream>? _streams;
    private long _lastToken;

    /// <summary>The streams whose enumerator is not disposed, and the calls that can still return one.</summary>
    private int _streamCount;

    /// <summary>Those of <see cref="_streamCount"/> that the other side has not stopped.</summary>
    private int _openStreamCount;

    /// <summary>The calls for a stream that have ended before their answer came. This answer can open a stream, which is stopped then. When the other side never sends it, <see cref="JsonRpcOptions.MaxCalls"/> limits them.</summary>
    private HashSet<long>? _abandonedStreamCalls;

    internal static void SetCurrent(JsonRpcConnection connection) => s_current.Value = connection;

    internal long CreateToken() => Interlocked.Increment(ref _lastToken);

    /// <summary>Lets the other side use the token of the stream.</summary>
    /// <returns><see langword="false"/> after the end of the connection.</returns>
    internal bool TryOpen(ServedStream stream)
    {
        lock (_gate)
        {
            if (_hasEnded) return false;
            (_streams ??= []).Add(stream.Token, stream);
            return true;
        }
    }

    internal ServedStream? FindStream(long token)
    {
        lock (_gate) return _streams?.GetValueOrDefault(token);
    }

    /// <summary>
    /// Lets the other side open another stream in the place of one that it has stopped. The code of the service can still run for a while, which the other side cannot see.
    /// </summary>
    internal void FreePlace(ServedStream stream)
    {
        lock (_gate) FreePlaceUnderLock(stream);
    }

    /// <summary>Forgets a stream whose enumerator is disposed.</summary>
    internal void Forget(ServedStream stream)
    {
        bool isLast;
        lock (_gate)
        {
            _streams?.Remove(stream.Token);
            _streamCount--;
            FreePlaceUnderLock(stream);
            isLast = _hasEnded && !IsServing;
        }
        if (isLast) CompleteWhenDone();
    }

    /// <summary>Stops a stream of the other side.</summary>
    /// <param name="token">Its token, as JSON.</param>
    internal void AbortStream(ReadOnlySpan<byte> token) => Post(MessageWriter.WriteTokenCall(EnumeratorMethods.Abort, token).WithId(null));

    /// <summary>Stops the stream that an answer opens for which nobody waits anymore.</summary>
    /// <param name="result">The result of the call.</param>
    internal void AbortLateStream(ReadOnlySpan<byte> result)
    {
        var token = StreamAnswer.Read(result).Token;
        if (!token.IsEmpty) AbortStream(token);
    }

    /// <summary>Cancels the token of a service.</summary>
    internal void Cancel(CancellationTokenSource source, JsonRpcMethodInfo method)
    {
        try
        {
            source.Cancel();
        }
        catch (Exception exception)
        {
            // From a callback of the service.
            ReportFailure(method, exception);
        }
    }

    /// <summary>Counts a stream before its method starts. Under the lock.</summary>
    /// <returns><see langword="false"/> when too many are open. Those that are stopped and still run have the same limit again, for a service that never ends them.</returns>
    private bool TryAddStream()
    {
        if (_openStreamCount >= Options.MaxStreams || _streamCount >= 2L * Options.MaxStreams) return false;
        _openStreamCount++;
        _streamCount++;
        return true;
    }

    private void FreePlaceUnderLock(ServedStream stream)
    {
        if (stream.IsPlaceFree) return;
        stream.IsPlaceFree = true;
        _openStreamCount--;
    }

    /// <summary>Gets whether something still runs that <see cref="Completion"/> waits for: code of a service, or an object. Under the lock.</summary>
    private bool IsServing => _serviceCallCount > 0 || _streamCount > 0 || _isDisposingInstance || _objects is not null || _openingObjectCount > 0;

    /// <summary>Remembers a call that has ended after it was sent, when its answer can open a stream. Under the lock.</summary>
    private void WatchForLateStream(PendingCall call)
    {
        if (call.IsSent && call.Method.IsStream) (_abandonedStreamCalls ??= []).Add(call.Id);
    }
}
