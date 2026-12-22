// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace XenoAtom.JsonRpc.Generators.Tests;

/// <summary>
/// Everything that can change the JSON of a type in <c>System.Text.Json</c> is known to the generator, or an error. What a new version of .NET adds is found here,
/// and has to be added to the generator and to these lists when a contract can have it.
/// </summary>
[TestClass]
public sealed class JsonSettingsTests
{
    private static readonly HashSet<(string Name, AttributeTargets Target)> s_knownAttributes =
    [
        ("JsonConstructor", AttributeTargets.Constructor),
        ("JsonConverter", AttributeTargets.Enum), // Only for an enum as text
        ("JsonConverter", AttributeTargets.Property),
        ("JsonDerivedType", AttributeTargets.Class),
        ("JsonIgnore", AttributeTargets.Property),
        ("JsonInclude", AttributeTargets.Property),
        ("JsonPolymorphic", AttributeTargets.Class), // Only with the name of the discriminator
        ("JsonPropertyName", AttributeTargets.Property),
        ("JsonPropertyOrder", AttributeTargets.Property),
        ("JsonRequired", AttributeTargets.Property),
        ("JsonStringEnumMemberName", AttributeTargets.Field),
    ];

    [TestMethod]
    public void EachAttributeIsKnownOrAnError()
    {
        const AttributeTargets all = AttributeTargets.Class | AttributeTargets.Property | AttributeTargets.Constructor | AttributeTargets.Enum;
        var known = new HashSet<(string, AttributeTargets)>();
        var attributes = typeof(JsonSerializer).Assembly.GetExportedTypes().Where(static type => type.IsSubclassOf(typeof(Attribute)) && !type.IsAbstract).ToArray();
        Assert.IsGreaterThan(15, attributes.Length);
        foreach (var attribute in attributes)
        {
            var name = attribute.Name[..^"Attribute".Length];
            var targets = attribute.GetCustomAttribute<AttributeUsageAttribute>()!.ValidOn;
            // The field of an enum. Fields of other types are not part of a contract.
            targets = targets == AttributeTargets.Field ? targets : targets & all;
            Assert.AreNotEqual(default, targets, name);
            foreach (var target in Enum.GetValues<AttributeTargets>().Where(target => target != AttributeTargets.All && (targets & target) != 0))
            {
                var constructor = attribute.GetConstructors().MaxBy(static constructor => constructor.GetParameters().Length)!;
                var code = $"[{name}({string.Join(", ", constructor.GetParameters().Select(parameter => GetValue(parameter.ParameterType, name)))})] ";
                string Place(AttributeTargets place) => place == target ? code : "";
                var (_, diagnostics, _) = GeneratorHost.Generate(GeneratorHost.Compile($$"""
                    [JsonRpcContract("test", 1, Json = typeof(Json))]
                    public interface ITest { Task SetAsync(Request request, CancellationToken cancellationToken); }
                    {{Place(AttributeTargets.Class)}}public class Request { {{Place(AttributeTargets.Constructor)}}public Request() { } {{Place(AttributeTargets.Property)}}public Kind Kind { get; set; } }
                    {{Place(AttributeTargets.Enum)}}public enum Kind { {{Place(AttributeTargets.Field)}}One }
                    {{GeneratorHost.ContextOptions}}
                    [JsonSerializable(typeof(Request))]
                    public sealed partial class Json : JsonSerializerContext;
                    """));
                var isError = diagnostics.Any(diagnostic => diagnostic.Id == "JRPC005" && diagnostic.GetMessage().Contains($"[{name}] changes the JSON", StringComparison.Ordinal));
                Assert.AreNotEqual(s_knownAttributes.Contains((name, target)), isError, $"{code} on {target}");
                if (!isError) known.Add((name, target));
            }
        }

        Assert.IsTrue(s_knownAttributes.SetEquals(known), "A known attribute does not exist");
    }

    /// <summary>Gets a value that is not the default one.</summary>
    private static string GetValue(Type type, string name) =>
        type.IsEnum ? $"(System.Text.Json.Serialization.{type.Name})1".Replace("Serialization.JsonCommentHandling", "JsonCommentHandling") :
        type.IsArray ? "new[] { typeof(int) }" :
        type == typeof(Type) ? name == "JsonConverter" ? "typeof(JsonStringEnumConverter)" : "typeof(int)" :
        type == typeof(string) || type == typeof(object) ? "\"x\"" :
        type == typeof(char) ? "'x'" :
        type == typeof(bool) ? "true" : "1";
}
