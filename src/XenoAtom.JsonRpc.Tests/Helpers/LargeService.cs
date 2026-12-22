// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Runtime.CompilerServices;
using System.Text.Json;
using XenoAtom.JsonRpc.Generated;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>A second contract, whose result is as large as the caller says.</summary>
internal interface ILarge
{
    string Get(int size);
}

internal sealed class LargeService : ILarge
{
    public string Get(int size) => new('x', size);
}

internal sealed class LargeContract : JsonRpcContractInfo<ILarge>
{
    private LargeContract() : base("test.large", 1, 0, "")
    {
    }

    public override IReadOnlyList<JsonRpcMethodInfo> Methods { get; } = [new("test.large/get", JsonRpcMethodFlags.None, "size")];

    public override string Description => "{}";

    [ModuleInitializer]
    internal static void Register() => JsonRpcContract<ILarge>.Register(new LargeContract());

    public override ILarge CreateClient(IJsonRpcConnectionProvider provider) => throw new NotSupportedException();

    public override void Invoke(ILarge service, int method, ref Utf8JsonReader json, JsonRpcCall call)
    {
        uint seen = 0;
        var size = 0;
        while (call.NextParameter(ref json, ref seen, out _)) size = json.GetInt32();
        call.Return(Task.FromResult(service.Get(size)), JsonRpcTypes.String);
    }
}
