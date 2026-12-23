// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

namespace XenoAtom.JsonRpc;

// The objects that have a connection of their own: those that the services of this side have returned, and those that this side got. See JsonRpcObjectAttribute.
public sealed partial class JsonRpcConnection
{
    /// <summary>The connection that created this one for an object, or <see langword="null"/>.</summary>
    private readonly JsonRpcConnection? _creator;

    /// <summary>The first creator, or this connection. It counts the objects of all others, otherwise objects that return objects would multiply the limit.</summary>
    private readonly JsonRpcConnection _root;

    /// <summary>Whether this connection serves an object, and disposes it at the end.</summary>
    private readonly bool _isForService;

    /// <summary>The object that is not disposed yet.</summary>
    private IAsyncDisposable? _instance;
    private bool _isDisposingInstance;

    /// <summary>The connections of objects that have not ended completely. Most connections have none.</summary>
    private HashSet<JsonRpcConnection>? _objects;
    private bool _areObjectsEnded;

    /// <summary>Answers that can still open an object connection. They count before leaving the pending calls, so Completion cannot overtake OpenObject.</summary>
    private int _openingObjectCount;

    /// <summary>The objects of services that are not disposed, and the calls that can still return one. Only the one of <see cref="_root"/> is used.</summary>
    private int _objectCount;

    /// <summary>Creates the connection of an object.</summary>
    /// <param name="transport">The transport.</param>
    /// <param name="creator">The connection whose call returns the object.</param>
    /// <param name="instance">The object of the service, or <see langword="null"/> on the side of the caller.</param>
    private JsonRpcConnection(IJsonRpcTransport transport, JsonRpcConnection creator, IAsyncDisposable? instance) : this(transport, creator.Options)
    {
        _creator = creator;
        _root = creator._root;
        _instance = instance;
        _isForService = instance is not null;
    }

    internal bool HasEnded => Volatile.Read(ref _hasEnded);

    /// <summary>Gets whether a service can return objects. The other end of their connection is an attachment.</summary>
    private bool CanServeObjects => Options.CreateObjectPair is not null && TransportMaxAttachments > 0;

    /// <summary>
    /// Serves an object on a connection of its own, whose end disposes the object.
    /// </summary>
    /// <param name="contract">The methods of the object.</param>
    /// <param name="instance">The object. When this method throws, the caller disposes it.</param>
    /// <param name="forPeer">The end for the other side, which belongs to the caller of this method.</param>
    internal JsonRpcConnection ServeObject(JsonRpcContractInfo contract, IAsyncDisposable instance, out IDisposable forPeer)
    {
        (var own, forPeer) = Options.CreateObjectPair!();
        JsonRpcConnection connection;
        try
        {
            if (own is null || forPeer is null) throw new InvalidOperationException($"{nameof(JsonRpcOptions.CreateObjectPair)} returned no transport, or nothing for the other side.");
            connection = new JsonRpcConnection(own, this, instance);
            connection.Serve(contract, instance);
        }
        catch (Exception)
        {
            if (forPeer is not null) DisposeAttachments([forPeer]);
            if (own is not null) _ = DisposeUnusedAsync(own);
            throw;
        }

        StartObject(connection);
        return connection;
    }

    /// <summary>
    /// Creates the client of an object that the other side has returned.
    /// </summary>
    /// <param name="contract">The methods of the object.</param>
    /// <param name="attachment">This end of its connection.</param>
    internal T OpenObject<T>(JsonRpcContractInfo<T> contract, IDisposable attachment) where T : class
    {
        var transport = Options.OpenObject!(attachment) ?? throw new InvalidOperationException($"{nameof(JsonRpcOptions.OpenObject)} returned no transport.");
        // It is part of the transport now. The caller of this method disposes only what is still taken when this fails.
        JsonRpcAttachments.Received!.ForgetTaken(attachment);

        JsonRpcConnection connection;
        T client;
        try
        {
            connection = new JsonRpcConnection(transport, this, instance: null);
            client = contract.CreateClient(connection);
        }
        catch (Exception)
        {
            _ = DisposeUnusedAsync(transport);
            throw;
        }

        StartObject(connection);
        return client;
    }

    /// <summary>Disposes an object of a service. The caller is on the context.</summary>
    internal async Task DisposeInstanceAsync(IAsyncDisposable instance)
    {
        // For the code of the service. It is restored when this method returns.
        s_current.Value = this;
        try
        {
            await instance.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            ReportFailure(null, exception);
        }
    }

    /// <summary>Counts an object before the method starts that returns it.</summary>
    /// <returns><see langword="false"/> when there are too many.</returns>
    private bool TryTakeObjectPlace()
    {
        // Never more than the limit, also not for a moment: another call would then be refused although a place is free.
        var count = Volatile.Read(ref _root._objectCount);
        while (count < Options.MaxObjects)
        {
            var previous = Interlocked.CompareExchange(ref _root._objectCount, count + 1, count);
            if (previous == count) return true;
            count = previous;
        }
        return false;
    }

    private void FreeObjectPlace() => Interlocked.Decrement(ref _root._objectCount);

    private void EndOpeningObject()
    {
        lock (_gate) _openingObjectCount--;
        CompleteWhenDone();
    }

    private void StartObject(JsonRpcConnection connection)
    {
        bool isTooLate;
        lock (_gate)
        {
            // Also after the end, so that Completion waits for it.
            (_objects ??= []).Add(connection);
            isTooLate = _areObjectsEnded;
        }

        // The end of this connection can also be faster than the start.
        connection.TryBegin();
        if (isTooLate) EndObject(connection);
    }

    /// <summary>Ends the objects with this connection, when it is known why it ends.</summary>
    private void EndObjects()
    {
        JsonRpcConnection[] objects;
        lock (_gate)
        {
            if (_areObjectsEnded) return;
            _areObjectsEnded = true;
            objects = _objects is null ? [] : [.. _objects];
        }
        foreach (var connection in objects) EndObject(connection);
    }

    private void EndObject(JsonRpcConnection connection)
    {
        JsonRpcException? failure, reason;
        bool isReasonOfOtherSide;
        lock (_gate) (failure, reason, isReasonOfOtherSide) = (_failure, _endReason, _isReasonOfOtherSide);

        // The other side also ends its objects. Only when it did not say why this connection has ended, it may not know of it.
        connection.End(failure, reason, isReasonOfOtherSide ? EndMode.Dispose : EndMode.Tell, isReasonOfOtherSide);
    }

    /// <summary>Disposes the object of this connection, which nobody uses anymore, and then goes on with the end.</summary>
    private async Task DisposeInstanceAndCompleteAsync(IAsyncDisposable instance)
    {
        await DisposeInstanceAsync(instance).ConfigureAwait(false);
        lock (_gate) _isDisposingInstance = false;
        CompleteWhenDone();
    }

    /// <summary>Tells the application of a message that is not allowed on the connection of an object, because it cannot see the <see cref="Completion"/>. That a caller is gone is no failure.</summary>
    private void ReportObjectFailure(JsonRpcException failure)
    {
        if (_isForService && !_isFailureOfOtherSide && failure.Code != JsonRpcErrorCodes.Unavailable && failure != _creator!._failure) ReportFailure(null, failure);
    }

    /// <summary>Forgets the connection of an object that has ended completely.</summary>
    private void ForgetObject(JsonRpcConnection connection)
    {
        bool isLast;
        lock (_gate)
        {
            if (_objects is null || !_objects.Remove(connection)) return;
            if (_objects.Count == 0) _objects = null;
            isLast = _hasEnded && !IsServing;
        }

        if (connection._isForService) FreeObjectPlace();
        if (isLast) CompleteWhenDone();
    }
}
