// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using XenoAtom.JsonRpc.Generated;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>An attachment that counts its disposals, as a file descriptor that must be closed exactly once.</summary>
internal sealed class Handle(Handles all, string name) : IDisposable
{
    private int _disposeCount;

    public string Name { get; } = name;

    public int DisposeCount => Volatile.Read(ref _disposeCount);

    /// <summary>What the disposal does.</summary>
    public Action? Disposing { get; init; }

    public Handle Copy()
    {
        ObjectDisposedException.ThrowIf(DisposeCount > 0, this);
        return all.Create(Name);
    }

    public void Dispose()
    {
        Interlocked.Increment(ref _disposeCount);
        Disposing?.Invoke();
    }
}

/// <summary>All handles of a test, the copies of the transport included.</summary>
internal sealed class Handles
{
    private readonly ConcurrentQueue<Handle> _all = new();

    public int Count => _all.Count;

    public Handle Create(string name, Action? disposing = null)
    {
        var handle = new Handle(this, name) { Disposing = disposing };
        _all.Enqueue(handle);
        return handle;
    }

    /// <summary>Checks that each one is disposed once, by the test or by the library.</summary>
    public void AssertDisposedOnce()
    {
        SpinWait.SpinUntil(() => _all.All(static handle => handle.DisposeCount > 0), TimeSpan.FromSeconds(10));
        foreach (var handle in _all) Assert.AreEqual(1, handle.DisposeCount, handle.Name);
    }
}

/// <summary>Writes the position of a handle, as <c>{"$fd":0}</c>.</summary>
internal sealed class HandleConverter : JsonConverter<Handle>
{
    public override Handle Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject || !reader.Read() || !reader.ValueTextEquals("$fd"u8) || !reader.Read()) throw new JsonException();
        var index = reader.GetInt32();
        reader.Read();
        return JsonRpcAttachments.Take<Handle>(index);
    }

    public override void Write(Utf8JsonWriter writer, Handle value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteNumber("$fd"u8, JsonRpcAttachments.Add(value));
        writer.WriteEndObject();
        if (value.Name == "bad") throw new NotSupportedException("bad");
    }
}

/// <summary>Several handles in one value.</summary>
internal sealed class HandlesConverter : JsonConverter<Handle[]>
{
    private static readonly HandleConverter s_item = new();

    public override Handle[] Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var values = new List<Handle>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray) values.Add(s_item.Read(ref reader, typeof(Handle), options));
        return [.. values];
    }

    public override void Write(Utf8JsonWriter writer, Handle[] value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var item in value) s_item.Write(writer, item, options);
        writer.WriteEndArray();
    }
}

/// <summary>A contract with at most three attachments in a message.</summary>
internal interface IFiles
{
    /// <summary>Gets the names.</summary>
    Task<string> ReadAsync(Handle first, Handle second, CancellationToken cancellationToken);

    // [Idempotent]
    Task<Handle[]> OpenAsync(Handle folder, CancellationToken cancellationToken);

    // [OneWay]
    ValueTask LogAsync(Handle file, CancellationToken cancellationToken);

    // [Idempotent]
    IAsyncEnumerable<Handle[]> WatchAsync(Handle folder, CancellationToken cancellationToken);

    Task PingAsync(CancellationToken cancellationToken);
}

/// <summary>A service that owns the handles that it gets, and disposes them.</summary>
internal sealed class FileService(Handles all) : IFiles
{
    public Func<string, CancellationToken, Task<Handle[]>>? Open { get; set; }

    public Func<string, IAsyncEnumerable<Handle[]>>? Watch { get; set; }

    public ConcurrentQueue<string> Calls { get; } = new();

    public Task<string> ReadAsync(Handle first, Handle second, CancellationToken cancellationToken)
    {
        using (first) using (second)
        {
            Calls.Enqueue($"read {first.Name} {second.Name}");
            return Task.FromResult(first.Name + second.Name);
        }
    }

    public Task<Handle[]> OpenAsync(Handle folder, CancellationToken cancellationToken)
    {
        using (folder)
        {
            Calls.Enqueue($"open {folder.Name}");
            return Open is null ? Task.FromResult(new[] { all.Create(folder.Name + "/a"), all.Create(folder.Name + "/b") }) : Open(folder.Name, cancellationToken);
        }
    }

    public ValueTask LogAsync(Handle file, CancellationToken cancellationToken)
    {
        using (file) Calls.Enqueue($"log {file.Name}");
        return ValueTask.CompletedTask;
    }

    public IAsyncEnumerable<Handle[]> WatchAsync(Handle folder, CancellationToken cancellationToken)
    {
        using (folder)
        {
            Calls.Enqueue($"watch {folder.Name}");
            return Watch!(folder.Name);
        }
    }

    public Task PingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

internal sealed class FileContract : JsonRpcContractInfo<IFiles>
{
    private static readonly JsonRpcMethodInfo s_read = new("test.files/read", JsonRpcMethodFlags.None, "first", "second") { MaxAttachments = 3 };
    private static readonly JsonRpcMethodInfo s_open = new("test.files/open", JsonRpcMethodFlags.Idempotent, "folder") { MaxAttachments = 3, Permission = "test.files/open" };
    private static readonly JsonRpcMethodInfo s_log = new("test.files/log", JsonRpcMethodFlags.OneWay, "file") { MaxAttachments = 3 };
    private static readonly JsonRpcMethodInfo s_watch = new("test.files/watch", JsonRpcMethodFlags.Stream | JsonRpcMethodFlags.Idempotent, "folder") { MaxAttachments = 3 };
    private static readonly JsonRpcMethodInfo s_ping = new("test.files/ping", JsonRpcMethodFlags.None);
    private static readonly JsonTypeInfo<Handle> s_handle = JsonRpcTypes.Attachment(new HandleConverter());
    private static readonly JsonTypeInfo<Handle[]> s_handles = JsonRpcTypes.Attachment(new HandlesConverter());

    private FileContract() : base("test.files", 1, 0, "")
    {
    }

    public override IReadOnlyList<JsonRpcMethodInfo> Methods { get; } = [s_read, s_open, s_log, s_watch, s_ping];

    public override string Description => "{}";

    [ModuleInitializer]
    internal static void Register() => JsonRpcContract<IFiles>.Register(new FileContract());

    public override IFiles CreateClient(IJsonRpcConnectionProvider provider) => new Client(provider);

    public override void Invoke(IFiles service, int method, ref Utf8JsonReader json, JsonRpcCall call)
    {
        uint seen = 0;
        Handle first = null!, second = null!;
        while (call.NextParameter(ref json, ref seen, out var index))
        {
            if (index == 0) first = JsonRpcReader.Get(ref json, s_handle);
            else second = JsonRpcReader.Get(ref json, s_handle);
        }
        switch (method)
        {
            case 0: call.Return(service.ReadAsync(first, second, call.CancellationToken), JsonRpcTypes.String); break;
            case 1: call.Return(service.OpenAsync(first, call.CancellationToken), s_handles); break;
            case 2: call.Return(service.LogAsync(first, call.CancellationToken)); break;
            case 3: call.Return(service.WatchAsync(first, call.CancellationToken), s_handles); break;
            case 4: call.Return(service.PingAsync(call.CancellationToken)); break;
        }
    }

    private sealed class Client(IJsonRpcConnectionProvider provider) : JsonRpcClient(provider), IFiles
    {
        public Task<string> ReadAsync(Handle first, Handle second, CancellationToken cancellationToken)
        {
            var request = Begin(s_read, cancellationToken);
            Write(request, "first", first);
            Write(request, "second", second);
            return request.SendAsync(JsonRpcTypes.String);
        }

        public Task<Handle[]> OpenAsync(Handle folder, CancellationToken cancellationToken)
        {
            var request = Begin(s_open, cancellationToken);
            Write(request, "folder", folder);
            return request.SendAsync(s_handles);
        }

        public ValueTask LogAsync(Handle file, CancellationToken cancellationToken)
        {
            var request = Begin(s_log, cancellationToken);
            Write(request, "file", file);
            return new ValueTask(request.SendAsync());
        }

        public IAsyncEnumerable<Handle[]> WatchAsync(Handle folder, CancellationToken cancellationToken)
        {
            var request = Begin(s_watch, cancellationToken);
            Write(request, "folder", folder);
            return request.Stream(s_handles);
        }

        public Task PingAsync(CancellationToken cancellationToken) => Begin(s_ping, cancellationToken).SendAsync();

        private static void Write(JsonRpcRequest request, string name, Handle value)
        {
            request.Json.WritePropertyName(name);
            JsonSerializer.Serialize(request.Json, value, s_handle);
        }
    }
}

/// <summary>A transport whose sends a test can replace.</summary>
internal sealed class SendTransport(IJsonRpcTransport inner, Func<JsonRpcMessage, Func<ValueTask>, ValueTask> send) : IJsonRpcTransport
{
    public int MaxAttachments { get; init; } = inner.MaxAttachments;

    public ValueTask SendAsync(JsonRpcMessage message, CancellationToken cancellationToken) => send(message, () => inner.SendAsync(message, cancellationToken));

    public ValueTask<JsonRpcMessage?> ReceiveAsync(int maxBytes, CancellationToken cancellationToken) => inner.ReceiveAsync(maxBytes, cancellationToken);

    public ValueTask DisposeAsync() => inner.DisposeAsync();
}
