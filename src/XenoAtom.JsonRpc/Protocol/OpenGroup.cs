// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Diagnostics.CodeAnalysis;

namespace XenoAtom.JsonRpc;

/// <summary>
/// The calls that a thread has made since <see cref="JsonRpcGroup.Begin"/>.
/// </summary>
internal sealed class OpenGroup
{
    /// <summary>The most bytes that a group adds to each of its calls: a comma and the number of its attachments.</summary>
    private const int MaxExtraBytes = 28;

    private const string LostMessage = "The group belongs to another thread, or an await has lost it. There must be no await between its beginning and its end.";

    private const string ForgottenMessage = "The group was still open when the code that has begun it returned or began to wait. Each group must be disposed, and there must be no await between its beginning and its end.";

    [ThreadStatic]
    private static OpenGroup? t_current;

    /// <summary>
    /// The same group, for the code that has begun it. With runtime async, the compiler of SDK 11.0.101 accepts an <c>await</c> while a group is open, and its <see cref="JsonRpcGroup"/> is empty after it (https://github.com/dotnet/roslyn/issues/86469).
    /// Then this still finds the group, and tells other code that runs on the thread meanwhile that the group is not its own.
    /// </summary>
    private static readonly AsyncLocal<OpenGroup?> s_flow = new();

    // What Begin has replaced.
    private readonly OpenGroup? _previous = t_current;
    private readonly OpenGroup? _previousOfFlow = s_flow.Value;

    // A forgotten group can be disposed by another thread, while this one still makes calls.
    private readonly Lock _gate = new();
    private readonly List<Part> _parts = [];
    private bool _isClosed;

    /// <summary>What <see cref="Add"/> did with a call.</summary>
    internal enum AddResult
    {
        Added,
        Closed,
        TooManyCalls,
        TooLarge,
        TooManyAttachments,
    }

    /// <summary>Gets the group that a call of this thread joins, or <see langword="null"/>.</summary>
    internal static OpenGroup? Current => OfThread is { } group && s_flow.Value == group ? group : null;

    /// <summary>Gets the open group of this thread, also when other code has begun it, or <see langword="null"/>.</summary>
    internal static OpenGroup? OfThread
    {
        get
        {
            var group = t_current;
            if (group is null || !Volatile.Read(ref group._isClosed)) return group;

            // Another thread has disposed it.
            while (group is not null && Volatile.Read(ref group._isClosed)) group = group._previous;
            t_current = group;
            return group;
        }
    }

    /// <summary>Begins a group.</summary>
    /// <returns><see langword="null"/> when this code already has one.</returns>
    internal static OpenGroup? Begin()
    {
        if (Current is not null) return null;
        var group = new OpenGroup();
        t_current = group;
        s_flow.Value = group;
        return group;
    }

    /// <summary>Changes the group of this thread. With the memory transport a service can be called while the caller has an open group, which its calls must not join.</summary>
    /// <returns>The previous one.</returns>
    internal static OpenGroup? Set(OpenGroup? group)
    {
        var previous = t_current;
        t_current = group;
        return previous;
    }

    /// <summary>Adds a call.</summary>
    internal AddResult Add(PendingCall call, JsonRpcConnection connection)
    {
        var maxAttachments = call.Message.Attachments is null ? 0 : connection.TransportMaxAttachments;
        lock (_gate)
        {
            if (_isClosed) return AddResult.Closed;
            var part = _parts.Find(part => part.Connection == connection);
            if (part is null) _parts.Add(part = new Part(connection));

            // Those that were cancelled meanwhile do not leave.
            part.Calls.RemoveAll(static call => call.TryDrop());

            // With its longest id. The first call can still be sent alone, so the connection decides whether it is too large.
            var length = call.Message.Length + MaxExtraBytes;
            var attachmentCount = call.Message.Attachments?.Count ?? 0;
            if (part.Calls.Count >= connection.Options.MaxGroupCalls) return AddResult.TooManyCalls;
            if (part.Calls.Count > 0 && part.GetLength() + length + 2 > connection.Options.MaxMessageBytes) return AddResult.TooLarge;
            if (attachmentCount > 0 && part.Calls.Count > 0 && part.GetAttachmentCount() + attachmentCount > maxAttachments) return AddResult.TooManyAttachments;
            part.Calls.Add(call);
            return AddResult.Added;
        }
    }

    /// <summary>Ends the group of this code after an <c>await</c> has lost it. Its calls fail.</summary>
    /// <exception cref="InvalidOperationException">Always.</exception>
    [DoesNotReturn]
    internal static void EndLost()
    {
        s_flow.Value?.End(isLost: true);
        throw new InvalidOperationException(LostMessage);
    }

    /// <summary>Sends the calls.</summary>
    /// <exception cref="InvalidOperationException">The group belongs to another thread, or it has ended.</exception>
    internal void End() => End(isLost: false);

    /// <summary>Ends a group that the code of a service has left open on this thread, where nobody can send it any more. Its calls fail.</summary>
    /// <returns>The mistake.</returns>
    internal InvalidOperationException EndForgotten()
    {
        if (TryClose()) RefuseCalls(ForgottenMessage);
        return new InvalidOperationException(ForgottenMessage);
    }

    private void End(bool isLost)
    {
        var isOwner = OfThread == this;
        if (!TryClose()) throw new InvalidOperationException(isLost ? LostMessage : "The group was already disposed.");
        if (!isOwner || isLost)
        {
            RefuseCalls(LostMessage);
            throw new InvalidOperationException(LostMessage);
        }

        foreach (var part in _parts) part.Connection.AddGroup(part.Calls);
    }

    /// <summary>Takes no more calls, and gives the thread and this code back what they had before.</summary>
    /// <returns><see langword="false"/> when the group was already closed.</returns>
    private bool TryClose()
    {
        bool wasClosed;
        lock (_gate)
        {
            wasClosed = _isClosed;
            Volatile.Write(ref _isClosed, true);
        }
        if (t_current == this) t_current = _previous;
        if (s_flow.Value == this) s_flow.Value = _previousOfFlow;
        return !wasClosed;
    }

    private void RefuseCalls(string message)
    {
        foreach (var part in _parts)
        {
            foreach (var call in part.Calls) call.Refuse(new JsonRpcException(JsonRpcErrorCodes.WrongState, message) { IsFromClient = true });
        }
    }

    /// <summary>The calls for one connection.</summary>
    private sealed class Part(JsonRpcConnection connection)
    {
        internal JsonRpcConnection Connection { get; } = connection;

        internal List<PendingCall> Calls { get; } = [];

        internal int GetLength() => Calls.Sum(static call => call.Message.Length + MaxExtraBytes);

        internal int GetAttachmentCount() => Calls.Sum(static call => call.Message.Attachments?.Count ?? 0);
    }
}
