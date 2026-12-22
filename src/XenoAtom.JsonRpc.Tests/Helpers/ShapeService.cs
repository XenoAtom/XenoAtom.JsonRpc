// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using XenoAtom.JsonRpc.Generated;

namespace XenoAtom.JsonRpc.Tests;

/// <summary>A contract with a parameter of an abstract type.</summary>
internal interface IShapes
{
    Task DrawAsync(Shape shape);
}

[JsonDerivedType(typeof(Circle), "circle")]
internal abstract record Shape;

internal sealed record Circle(int Radius) : Shape;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Shape))]
internal sealed partial class ShapeJson : JsonSerializerContext;

internal sealed class ShapeService : IShapes
{
    public List<Shape> Shapes { get; } = [];

    public Task DrawAsync(Shape shape)
    {
        Shapes.Add(shape);
        return Task.CompletedTask;
    }
}

internal sealed class ShapeContract : JsonRpcContractInfo<IShapes>
{
    private ShapeContract() : base("test.shape", 1, 0, "")
    {
    }

    public override IReadOnlyList<JsonRpcMethodInfo> Methods { get; } = [new("test.shape/draw", JsonRpcMethodFlags.None, "shape")];

    public override string Description => "{}";

    [ModuleInitializer]
    internal static void Register() => JsonRpcContract<IShapes>.Register(new ShapeContract());

    public override IShapes CreateClient(IJsonRpcConnectionProvider provider) => throw new NotSupportedException();

    public override void Invoke(IShapes service, int method, ref Utf8JsonReader json, JsonRpcCall call)
    {
        uint seen = 0;
        Shape shape = null!;
        while (call.NextParameter(ref json, ref seen, out _)) shape = JsonRpcReader.Get(ref json, JsonRpcTypes.Get<Shape>(JsonRpcTypes.ForRequests(ShapeJson.Default)));
        call.Return(service.DrawAsync(shape));
    }
}
