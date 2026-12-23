// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using XenoAtom.JsonRpc.Generated;

namespace XenoAtom.JsonRpc.Tests.HandWritten;

/// <summary>
/// What the generator writes for <see cref="IHandWritten"/>, except that it uses full names. The tests of the connection use this class, so they do not depend on the generator, and it is the example for the generator.
/// </summary>
internal sealed class HandWrittenContract : JsonRpcContractInfo<IHandWritten>
{
    private static readonly JsonRpcMethodInfo s_getState = new("test.hand/getState", JsonRpcMethodFlags.None);
    private static readonly JsonRpcMethodInfo s_setTime = new("test.hand/setTime", JsonRpcMethodFlags.None, "time") { Permission = "test.hand/set" };
    private static readonly JsonRpcMethodInfo s_add = new("test.hand/add", JsonRpcMethodFlags.Idempotent, "left", "right") { Deadline = TimeSpan.FromSeconds(2.5), OptionalParameters = 0b10 };
    private static readonly JsonRpcMethodInfo s_log = new("test.hand/log", JsonRpcMethodFlags.OneWay, "message", "category");
    private static readonly JsonRpcMethodInfo s_find = new("test.hand/find", JsonRpcMethodFlags.NullableResult, "kind", "query", "age", "data");
    private static readonly JsonRpcMethodInfo s_watch = new("test.hand/watch", JsonRpcMethodFlags.Stream, "count");
    private static readonly JsonRpcMethodInfo[] s_methods = [s_getState, s_setTime, s_add, s_log, s_find, s_watch];

    // The object is created when the module is loaded, so it must stay light: the static fields of this class and of Json are only created with the first call.
    private HandWrittenContract() : base("test.hand", 1, 2, "sha256:0000000000000000000000000000000000000000000000000000000000000000")
    {
    }

    public override IReadOnlyList<JsonRpcMethodInfo> Methods => s_methods;

    public override string Description => """{"openrpc":"1.4.0"}""";

    [ModuleInitializer]
    internal static void Register() => JsonRpcContract<IHandWritten>.Register(new HandWrittenContract());

    public override IHandWritten CreateClient(IJsonRpcConnectionProvider provider) => new Client(provider);

    public override void Invoke(IHandWritten service, int method, ref Utf8JsonReader json, JsonRpcCall call)
    {
        switch (method)
        {
            case 0: GetState(service, ref json, call); break;
            case 1: SetTime(service, ref json, call); break;
            case 2: Add(service, ref json, call); break;
            case 3: Log(service, ref json, call); break;
            case 4: Find(service, ref json, call); break;
            case 5: Watch(service, ref json, call); break;
        }
    }

    private static void GetState(IHandWritten service, ref Utf8JsonReader json, JsonRpcCall call)
    {
        uint seen = 0;
        call.NextParameter(ref json, ref seen, out _);
        call.Return(service.GetStateAsync(call.CancellationToken), Json.State);
    }

    private static void SetTime(IHandWritten service, ref Utf8JsonReader json, JsonRpcCall call)
    {
        DateTimeOffset time = default;
        uint seen = 0;
        while (call.NextParameter(ref json, ref seen, out var index))
        {
            switch (index)
            {
                case 0: time = json.GetDateTimeOffset(); break;
            }
        }
        call.Return(service.SetTimeAsync(time, call.CancellationToken));
    }

    private static void Add(IHandWritten service, ref Utf8JsonReader json, JsonRpcCall call)
    {
        int left = default;
        int right = 1;
        uint seen = 0;
        while (call.NextParameter(ref json, ref seen, out var index))
        {
            switch (index)
            {
                case 0: left = json.GetInt32(); break;
                case 1: right = json.GetInt32(); break;
            }
        }
        call.Return(service.AddAsync(left, right, call.CancellationToken), JsonRpcTypes.Int32);
    }

    private static void Log(IHandWritten service, ref Utf8JsonReader json, JsonRpcCall call)
    {
        string message = default!;
        string? category = default;
        uint seen = 0;
        while (call.NextParameter(ref json, ref seen, out var index))
        {
            switch (index)
            {
                case 0: message = JsonRpcReader.GetString(ref json); break;
                case 1: category = json.TokenType == JsonTokenType.Null ? null : JsonRpcReader.GetString(ref json); break;
            }
        }
        call.Return(service.LogAsync(message, category, call.CancellationToken));
    }

    private static void Find(IHandWritten service, ref Utf8JsonReader json, JsonRpcCall call)
    {
        StateKind kind = default;
        Query query = default!;
        TimeSpan? age = default;
        byte[] data = default!;
        uint seen = 0;
        while (call.NextParameter(ref json, ref seen, out var index))
        {
            switch (index)
            {
                case 0: kind = JsonRpcReader.Get(ref json, Json.StateKindParameter); break;
                case 1: query = JsonRpcReader.Get(ref json, Json.QueryParameter); break;
                case 2: age = json.TokenType == JsonTokenType.Null ? default(TimeSpan?) : JsonRpcReader.GetTimeSpan(ref json); break;
                case 3: data = JsonRpcReader.GetBytes(ref json); break;
            }
        }
        call.Return(service.FindAsync(kind, query, age, data, call.CancellationToken), Json.NullableState);
    }

    private static void Watch(IHandWritten service, ref Utf8JsonReader json, JsonRpcCall call)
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
        call.Return(service.WatchAsync(count, call.CancellationToken), Json.State);
    }

    private static class Json
    {
        private static readonly JsonConverter<StateKind> s_converter1 = JsonRpcTypes.Enum<StateKind>();
        private static readonly JsonSerializerOptions s_requests = JsonRpcTypes.ForRequests(HandWrittenJson.Default, s_converter1);
        private static readonly JsonSerializerOptions s_answers = JsonRpcTypes.ForAnswers(HandWrittenJson.Default, s_converter1);

        internal static readonly JsonTypeInfo<StateKind> StateKindParameter = JsonRpcTypes.Get<StateKind>(s_requests);
        internal static readonly JsonTypeInfo<Query> QueryParameter = JsonRpcTypes.Get<Query>(s_requests);
        internal static readonly JsonTypeInfo<State> State = JsonRpcTypes.Get<State>(s_answers);
        internal static readonly JsonTypeInfo<State?> NullableState = JsonRpcTypes.Get<State?>(s_answers);
    }

    private sealed class Client(IJsonRpcConnectionProvider provider) : JsonRpcClient(provider), IHandWritten
    {
        public Task<State> GetStateAsync(CancellationToken cancellationToken)
        {
            var request = Begin(s_getState, cancellationToken);
            return request.SendAsync(Json.State);
        }

        public Task SetTimeAsync(DateTimeOffset time, CancellationToken cancellationToken)
        {
            var request = Begin(s_setTime, cancellationToken);
            request.Json.WriteString("time"u8, time);
            return request.SendAsync();
        }

        public ValueTask<int> AddAsync(int left, int right, CancellationToken cancellationToken)
        {
            var request = Begin(s_add, cancellationToken);
            request.Json.WriteNumber("left"u8, left);
            request.Json.WriteNumber("right"u8, right);
            return new ValueTask<int>(request.SendAsync(JsonRpcTypes.Int32));
        }

        public ValueTask LogAsync(string message, string? category, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(message);
            var request = Begin(s_log, cancellationToken);
            request.Json.WriteString("message"u8, message);
            request.Json.WriteString("category"u8, category);
            return new ValueTask(request.SendAsync());
        }

        public Task<State?> FindAsync(StateKind kind, Query query, TimeSpan? age, byte[] data, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(query);
            ArgumentNullException.ThrowIfNull(data);
            var request = Begin(s_find, cancellationToken);
            JsonRpcWriter.Write(request.Json, "kind"u8, kind, Json.StateKindParameter);
            JsonRpcWriter.Write(request.Json, "query"u8, query, Json.QueryParameter);
            if (age.HasValue) JsonRpcWriter.WriteTimeSpan(request.Json, "age"u8, age.GetValueOrDefault()); else request.Json.WriteNull("age"u8);
            request.Json.WriteBase64String("data"u8, data);
            return request.SendAsync(Json.NullableState);
        }

        public IAsyncEnumerable<State> WatchAsync(int count, CancellationToken cancellationToken)
        {
            var request = Begin(s_watch, cancellationToken);
            request.Json.WriteNumber("count"u8, count);
            return request.Stream(Json.State);
        }
    }
}
