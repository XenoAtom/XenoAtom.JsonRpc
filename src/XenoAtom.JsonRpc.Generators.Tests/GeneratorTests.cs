// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using Microsoft.CodeAnalysis.CSharp;

[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]

namespace XenoAtom.JsonRpc.Generators.Tests;

[TestClass]
public sealed class GeneratorTests
{
    [TestMethod]
    public void NothingIsGeneratedWithoutAContract()
    {
        var compilation = CSharpCompilation.Create("Test", [CSharpSyntaxTree.ParseText("public interface INotAContract { }")]);
        var result = CSharpGeneratorDriver.Create(new JsonRpcGenerator()).RunGenerators(compilation).GetRunResult();

        Assert.IsEmpty(result.Diagnostics);
        Assert.IsEmpty(result.GeneratedTrees);
    }
}
