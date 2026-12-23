// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using XenoAtom.JsonRpc.Generated;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>A contract that returns objects.</summary>
internal interface IRooms
{
    Task<IRoom> OpenAsync(string name, CancellationToken cancellationToken);

    ValueTask<IRoom?> FindAsync(string name, CancellationToken cancellationToken);

    Task PingAsync(CancellationToken cancellationToken);
}

/// <summary>An object with a connection of its own.</summary>
// [JsonRpcObject]
internal interface IRoom : IAsyncDisposable
{
    Task<int> AddAsync(int value, CancellationToken cancellationToken);

    // [OneWay]
    Task LogAsync(string text, CancellationToken cancellationToken);

    // [JsonRpcPermission("clear")]
    Task ClearAsync(CancellationToken cancellationToken);

    IAsyncEnumerable<int> CountAsync(int count, CancellationToken cancellationToken);

    Task<IRoom> OpenInnerAsync(string name, CancellationToken cancellationToken);

    Task<string> SendAsync(Handle file, CancellationToken cancellationToken);
}

internal sealed class RoomService : IRooms
{
    public ConcurrentQueue<Room> Rooms { get; } = new();

    public Func<string, CancellationToken, Task<IRoom>>? Open { get; set; }

    /// <summary>How many calls of <see cref="OpenAsync"/> have started.</summary>
    public int OpenCount;

    /// <summary>What the disposal of each room does.</summary>
    public Func<Room, ValueTask>? Disposing { get; set; }

    public Room Create(string name)
    {
        var room = new Room(this, name);
        Rooms.Enqueue(room);
        return room;
    }

    public Task<IRoom> OpenAsync(string name, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref OpenCount);
        return Open?.Invoke(name, cancellationToken) ?? Task.FromResult<IRoom>(Create(name));
    }

    public ValueTask<IRoom?> FindAsync(string name, CancellationToken cancellationToken) => new(name == "none" ? null : Create(name));

    public Task PingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Waits until a call of <see cref="OpenAsync"/> has started. One that is cancelled earlier may never be sent.</summary>
    public void WaitForOpen(int count) => Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref OpenCount) == count, Expect.Limit));

    /// <summary>Checks that each room is disposed once.</summary>
    public void AssertDisposedOnce(int count)
    {
        Assert.HasCount(count, Rooms);
        SpinWait.SpinUntil(() => Rooms.All(static room => room.DisposeCount > 0), Expect.Limit);
        foreach (var room in Rooms) Assert.AreEqual(1, room.DisposeCount, room.Name);
    }
}

internal sealed class Room(RoomService all, string name) : IRoom
{
    private int _disposeCount;
    private int _sum;

    public string Name { get; } = name;

    public int DisposeCount => Volatile.Read(ref _disposeCount);

    public int RunningCount;

    public ConcurrentQueue<string> Texts { get; } = new();

    public Func<int, CancellationToken, Task<int>>? Add { get; set; }

    public async Task<int> AddAsync(int value, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref RunningCount);
        try
        {
            if (Add is not null) return await Add(value, cancellationToken);
            return _sum += value;
        }
        finally
        {
            Interlocked.Decrement(ref RunningCount);
        }
    }

    public Task LogAsync(string text, CancellationToken cancellationToken)
    {
        Texts.Enqueue(text);
        return Task.CompletedTask;
    }

    public Task ClearAsync(CancellationToken cancellationToken)
    {
        _sum = 0;
        return Task.CompletedTask;
    }

    public async IAsyncEnumerable<int> CountAsync(int count, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref RunningCount);
        try
        {
            for (var i = 0; i < count; i++) yield return i;
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }
        finally
        {
            Interlocked.Decrement(ref RunningCount);
        }
    }

    public Task<IRoom> OpenInnerAsync(string name, CancellationToken cancellationToken) => Task.FromResult<IRoom>(all.Create(Name + "/" + name));

    public Task<string> SendAsync(Handle file, CancellationToken cancellationToken)
    {
        using (file) return Task.FromResult(Name + ":" + file.Name);
    }

    public ValueTask DisposeAsync()
    {
        try
        {
            return all.Disposing?.Invoke(this) ?? default;
        }
        finally
        {
            // Last, because the tests wait for it.
            Interlocked.Increment(ref _disposeCount);
        }
    }
}

/// <summary>What the generator writes for <see cref="IRooms"/>, except that it uses full names. It is the example for objects.</summary>
internal sealed class RoomContract : JsonRpcContractInfo<IRooms>
{
    private static readonly JsonRpcMethodInfo s_open = new("test.rooms/open", JsonRpcMethodFlags.Object, "name") { MaxAttachments = 1 };
    private static readonly JsonRpcMethodInfo s_find = new("test.rooms/find", JsonRpcMethodFlags.Object | JsonRpcMethodFlags.NullableResult, "name") { MaxAttachments = 1 };
    private static readonly JsonRpcMethodInfo s_ping = new("test.rooms/ping", JsonRpcMethodFlags.None);
    private static readonly JsonRpcMethodInfo[] s_methods = [s_open, s_find, s_ping];

    private RoomContract() : base("test.rooms", 1, 0, "")
    {
    }

    public override IReadOnlyList<JsonRpcMethodInfo> Methods => s_methods;

    public override string Description => "{}";

    [ModuleInitializer]
    internal static void Register() => JsonRpcContract<IRooms>.Register(new RoomContract());

    public override IRooms CreateClient(IJsonRpcConnectionProvider provider) => new Client(provider);

    public override void Invoke(IRooms service, int method, ref Utf8JsonReader json, JsonRpcCall call)
    {
        switch (method)
        {
            case 0: Open(service, ref json, call); break;
            case 1: Find(service, ref json, call); break;
            case 2: Ping(service, ref json, call); break;
        }
    }

    private static void Open(IRooms service, ref Utf8JsonReader json, JsonRpcCall call)
    {
        string name = default!;
        uint seen = 0;
        while (call.NextParameter(ref json, ref seen, out var index))
        {
            switch (index)
            {
                case 0: name = JsonRpcReader.GetString(ref json); break;
            }
        }
        call.ReturnObject(service.OpenAsync(name, call.CancellationToken), RoomObject.Info);
    }

    private static void Find(IRooms service, ref Utf8JsonReader json, JsonRpcCall call)
    {
        string name = default!;
        uint seen = 0;
        while (call.NextParameter(ref json, ref seen, out var index))
        {
            switch (index)
            {
                case 0: name = JsonRpcReader.GetString(ref json); break;
            }
        }
        call.ReturnObject(service.FindAsync(name, call.CancellationToken)!, RoomObject.Info);
    }

    private static void Ping(IRooms service, ref Utf8JsonReader json, JsonRpcCall call)
    {
        uint seen = 0;
        call.NextParameter(ref json, ref seen, out _);
        call.Return(service.PingAsync(call.CancellationToken));
    }

    private static class Json
    {
        internal static readonly JsonTypeInfo<Handle> Handle = JsonRpcTypes.Attachment(new HandleConverter());
    }

    private sealed class Client(IJsonRpcConnectionProvider provider) : JsonRpcClient(provider), IRooms
    {
        public Task<IRoom> OpenAsync(string name, CancellationToken cancellationToken)
        {
            var request = Begin(s_open, cancellationToken);
            request.Json.WriteString("name"u8, name);
            return request.SendObjectAsync(RoomObject.Info);
        }

        public ValueTask<IRoom?> FindAsync(string name, CancellationToken cancellationToken)
        {
            var request = Begin(s_find, cancellationToken);
            request.Json.WriteString("name"u8, name);
            return new(request.SendObjectAsync(RoomObject.Info)!);
        }

        public Task PingAsync(CancellationToken cancellationToken) => Begin(s_ping, cancellationToken).SendAsync();
    }

    /// <summary>The methods of <see cref="IRoom"/>. The contract alone uses it.</summary>
    private sealed class RoomObject : JsonRpcContractInfo<IRoom>
    {
        internal static readonly RoomObject Info = new();

        private static readonly JsonRpcMethodInfo s_add = new("test.rooms/room.add", JsonRpcMethodFlags.None, "value");
        private static readonly JsonRpcMethodInfo s_log = new("test.rooms/room.log", JsonRpcMethodFlags.OneWay, "text");
        private static readonly JsonRpcMethodInfo s_clear = new("test.rooms/room.clear", JsonRpcMethodFlags.None) { Permission = "test.rooms/clear" };
        private static readonly JsonRpcMethodInfo s_count = new("test.rooms/room.count", JsonRpcMethodFlags.Stream, "count");
        private static readonly JsonRpcMethodInfo s_openInner = new("test.rooms/room.openInner", JsonRpcMethodFlags.Object, "name") { MaxAttachments = 1 };
        private static readonly JsonRpcMethodInfo s_send = new("test.rooms/room.send", JsonRpcMethodFlags.None, "file") { MaxAttachments = 1 };
        private static readonly JsonRpcMethodInfo[] s_methods = [s_add, s_log, s_clear, s_count, s_openInner, s_send];

        private RoomObject() : base("test.rooms", 1, 0, "")
        {
        }

        public override IReadOnlyList<JsonRpcMethodInfo> Methods => s_methods;

        public override string Description => JsonRpcContract<IRooms>.Info.Description;

        public override IRoom CreateClient(IJsonRpcConnectionProvider provider) => new Client(provider);

        public override void Invoke(IRoom service, int method, ref Utf8JsonReader json, JsonRpcCall call)
        {
            switch (method)
            {
                case 0: Add(service, ref json, call); break;
                case 1: Log(service, ref json, call); break;
                case 2: Clear(service, ref json, call); break;
                case 3: Count(service, ref json, call); break;
                case 4: OpenInner(service, ref json, call); break;
                case 5: Send(service, ref json, call); break;
            }
        }

        private static void Add(IRoom service, ref Utf8JsonReader json, JsonRpcCall call)
        {
            int value = default;
            uint seen = 0;
            while (call.NextParameter(ref json, ref seen, out var index))
            {
                switch (index)
                {
                    case 0: value = json.GetInt32(); break;
                }
            }
            call.Return(service.AddAsync(value, call.CancellationToken), JsonRpcTypes.Int32);
        }

        private static void Log(IRoom service, ref Utf8JsonReader json, JsonRpcCall call)
        {
            string text = default!;
            uint seen = 0;
            while (call.NextParameter(ref json, ref seen, out var index))
            {
                switch (index)
                {
                    case 0: text = JsonRpcReader.GetString(ref json); break;
                }
            }
            call.Return(service.LogAsync(text, call.CancellationToken));
        }

        private static void Clear(IRoom service, ref Utf8JsonReader json, JsonRpcCall call)
        {
            uint seen = 0;
            call.NextParameter(ref json, ref seen, out _);
            call.Return(service.ClearAsync(call.CancellationToken));
        }

        private static void Count(IRoom service, ref Utf8JsonReader json, JsonRpcCall call)
        {
            int count = default;
            uint seen = 0;
            while (call.NextParameter(ref json, ref seen, out var index))
            {
                switch (index)
                {
                    case 0: count = json.GetInt32(); break;
                }
            }
            call.Return(service.CountAsync(count, call.CancellationToken), JsonRpcTypes.Int32);
        }

        private static void OpenInner(IRoom service, ref Utf8JsonReader json, JsonRpcCall call)
        {
            string name = default!;
            uint seen = 0;
            while (call.NextParameter(ref json, ref seen, out var index))
            {
                switch (index)
                {
                    case 0: name = JsonRpcReader.GetString(ref json); break;
                }
            }
            call.ReturnObject(service.OpenInnerAsync(name, call.CancellationToken), Info);
        }

        private static void Send(IRoom service, ref Utf8JsonReader json, JsonRpcCall call)
        {
            Handle file = default!;
            uint seen = 0;
            while (call.NextParameter(ref json, ref seen, out var index))
            {
                switch (index)
                {
                    case 0: file = JsonRpcReader.Get(ref json, Json.Handle); break;
                }
            }
            call.Return(service.SendAsync(file, call.CancellationToken), JsonRpcTypes.String);
        }

        private sealed class Client(IJsonRpcConnectionProvider provider) : JsonRpcClient(provider), IRoom
        {
            public Task<int> AddAsync(int value, CancellationToken cancellationToken)
            {
                var request = Begin(s_add, cancellationToken);
                request.Json.WriteNumber("value"u8, value);
                return request.SendAsync(JsonRpcTypes.Int32);
            }

            public Task LogAsync(string text, CancellationToken cancellationToken)
            {
                var request = Begin(s_log, cancellationToken);
                request.Json.WriteString("text"u8, text);
                return request.SendAsync();
            }

            public Task ClearAsync(CancellationToken cancellationToken) => Begin(s_clear, cancellationToken).SendAsync();

            public IAsyncEnumerable<int> CountAsync(int count, CancellationToken cancellationToken)
            {
                var request = Begin(s_count, cancellationToken);
                request.Json.WriteNumber("count"u8, count);
                return request.Stream(JsonRpcTypes.Int32);
            }

            public Task<IRoom> OpenInnerAsync(string name, CancellationToken cancellationToken)
            {
                var request = Begin(s_openInner, cancellationToken);
                request.Json.WriteString("name"u8, name);
                return request.SendObjectAsync(Info);
            }

            public Task<string> SendAsync(Handle file, CancellationToken cancellationToken)
            {
                var request = Begin(s_send, cancellationToken);
                request.Json.WritePropertyName("file"u8);
                JsonSerializer.Serialize(request.Json, file, Json.Handle);
                return request.SendAsync(JsonRpcTypes.String);
            }

            public ValueTask DisposeAsync() => CloseAsync();
        }
    }
}

/// <summary>A client and a <see cref="RoomService"/> that are connected, with everything that objects need.</summary>
internal sealed class RoomPair
{
    /// <param name="wrapService">Wraps the transport of the service.</param>
    /// <param name="maxAttachments">The limit of the first transport.</param>
    /// <param name="canCreate">Whether the service can return objects.</param>
    /// <param name="open">Opens objects for the client, or <see langword="null"/> for what the memory transport does.</param>
    /// <param name="canOpen">Whether the client can open objects.</param>
    /// <param name="options">Settings of both sides that have an equal in <see cref="JsonRpcOptions"/>.</param>
    public RoomPair(Func<IJsonRpcTransport, IJsonRpcTransport>? wrapService = null, int maxAttachments = 1, bool canCreate = true, Func<IDisposable, IJsonRpcTransport>? open = null, bool canOpen = true, JsonRpcOptions? options = null)
    {
        options ??= new JsonRpcOptions();
        var (one, two) = JsonRpcMemoryTransport.CreatePair(maxAttachments, static item => ((Handle)item).Copy());
        ServiceConnection = new JsonRpcConnection(wrapService is null ? one : wrapService(one), new JsonRpcOptions
        {
            CreateObjectPair = canCreate ? CreateObjectPair : null,
            MaxObjects = options.MaxObjects,
            Context = options.Context,
            State = options.State,
            Authorize = options.Authorize,
            Deadline = options.Deadline,
            TimeProvider = options.TimeProvider,
            OnFailure = failure => Failures.Enqueue(failure),
        });
        ServiceConnection.Serve<IRooms>(Service);
        ServiceConnection.Start();
        ClientConnection = new JsonRpcConnection(two, new JsonRpcOptions { OpenObject = canOpen ? open ?? OpenObject : null, TimeProvider = options.TimeProvider, Deadline = options.Deadline });
        ClientConnection.Start();
        Client = ClientConnection.GetClient<IRooms>();
    }

    public RoomService Service { get; } = new();

    public JsonRpcConnection ServiceConnection { get; }

    public JsonRpcConnection ClientConnection { get; }

    public IRooms Client { get; }

    public ConcurrentQueue<JsonRpcFailure> Failures { get; } = new();

    /// <summary>The transports of the objects on the side of the client.</summary>
    public ConcurrentQueue<IJsonRpcTransport> Opened { get; } = new();

    /// <summary>The transports of the objects on the side of the service.</summary>
    public ConcurrentQueue<IJsonRpcTransport> Created { get; } = new();

    private (IJsonRpcTransport, IDisposable) CreateObjectPair()
    {
        var pair = JsonRpcMemoryTransport.CreateObjectPair(1, static item => ((Handle)item).Copy());
        Created.Enqueue(pair.Own);
        return pair;
    }

    private IJsonRpcTransport OpenObject(IDisposable attachment)
    {
        var transport = JsonRpcMemoryTransport.OpenObject(attachment);
        Opened.Enqueue(transport);
        return transport;
    }
}
