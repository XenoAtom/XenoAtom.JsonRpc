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

    private sealed class DerivedContractAttribute(string name, int version, string other) : JsonRpcContractAttribute(name, version)
    {
        public string Other { get; } = other;
    }
}
