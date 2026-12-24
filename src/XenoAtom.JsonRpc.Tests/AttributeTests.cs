// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Text.Json.Serialization;

[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]

namespace XenoAtom.JsonRpc.Tests;

[TestClass]
public sealed class AttributeTests
{
    [TestMethod]
    public void ContractAttributeKeepsItsValues()
    {
        var attribute = new DerivedContractAttribute("sample.clock", 2, "other") { Minor = 3, Json = typeof(JsonSerializerContext), MaxAttachments = 4 };

        Assert.AreEqual("sample.clock", attribute.Name);
        Assert.AreEqual(2, attribute.Version);
        Assert.AreEqual(3, attribute.Minor);
        Assert.AreEqual(typeof(JsonSerializerContext), attribute.Json);
        Assert.AreEqual(4, attribute.MaxAttachments);
    }

    [TestMethod]
    public void SchemaAttributesKeepTheirValues()
    {
        var attribute = new DerivedSchemaAttribute("sample.clock.settings", 5) { Json = typeof(JsonSerializerContext) };
        Assert.AreEqual("sample.clock.settings", attribute.Name);
        Assert.AreEqual(typeof(JsonSerializerContext), attribute.Json);
        Assert.AreEqual(5, attribute.Size);

        Assert.AreEqual("x-size", new JsonRpcSchemaKeywordAttribute("x-size").Key);
        Assert.AreEqual(JsonRpcSchemaTarget.Value, new JsonRpcSchemaKeywordAttribute("x-size").Target);
        Assert.AreEqual(JsonRpcSchemaTarget.Keys, new JsonRpcSchemaKeywordAttribute("x-size") { Target = JsonRpcSchemaTarget.Keys }.Target);
        Assert.AreEqual(3, new MaxCountAttribute(3).Count);
    }

    private sealed class DerivedSchemaAttribute(string name, [JsonRpcSchemaKeyword("x-size")] int size) : JsonRpcSchemaAttribute(name)
    {
        public int Size { get; } = size;
    }

    private sealed class DerivedContractAttribute(string name, int version, string other) : JsonRpcContractAttribute(name, version)
    {
        public string Other { get; } = other;
    }
}
