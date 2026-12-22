// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

// Tests the package as a user gets it: packs the library, and builds a project outside of the repository with it, again and again with changes of its contract.
//
//   dotnet run eng/PackageTest.cs                     with the newest SDK
//   dotnet run eng/PackageTest.cs -- --sdk 10.0.100   with another SDK, for net10.0 only when it is one of .NET 10

using System.Diagnostics;
using System.Runtime.CompilerServices;

var sdk = GetOption("--sdk");
string[] frameworks = sdk?.StartsWith("10.", StringComparison.Ordinal) == true ? ["net10.0"] : ["net10.0", "net11.0"];
var repository = Path.GetFullPath(Path.Combine(GetFolder(), ".."));
var root = Path.Combine(Path.GetTempPath(), "XenoAtom.JsonRpc test " + Guid.NewGuid().ToString("N")[..8]); // With spaces
var project = Path.Combine(root, "My Service");
var published = Path.Combine(project, "contracts", "sample.clock.openrpc.json");
var watch = Stopwatch.StartNew();

const string Contract = """
    using System.Text.Json.Serialization;
    using XenoAtom.JsonRpc;

    /// <summary>A clock.</summary>
    [JsonRpcContract("sample.clock", 1, Json = typeof(ClockJson))]
    public interface IClock
    {
        /// <summary>Gets the state.</summary>
        Task<ClockState> GetStateAsync(CancellationToken cancellationToken);
    }

    public sealed record ClockState(DateTimeOffset Now, int Offset);

    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
    [JsonSerializable(typeof(ClockState))]
    public sealed partial class ClockJson : JsonSerializerContext;
    """;

try
{
    Directory.CreateDirectory(project);
    if (sdk is not null) File.WriteAllText(Path.Combine(root, "global.json"), $$"""{ "sdk": { "version": "{{sdk}}", "rollForward": "disable" } }""");
    File.WriteAllText(Path.Combine(root, "nuget.config"), """
        <configuration>
          <packageSources>
            <clear />
            <add key="test" value="packages" />
            <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
          </packageSources>
        </configuration>
        """);
    WriteProject(project, """<PackageReference Include="XenoAtom.JsonRpc" Version="0.0.1-test" />""");
    WriteContract(Contract);

    Step("Pack");
    Run(repository, "dotnet", ["pack", Path.Combine("src", "XenoAtom.JsonRpc"), "-c", "Release", "-o", Path.Combine(root, "packages"), "-p:MinVerVersionOverride=0.0.1-test"], succeeds: true);

    Step("Design-time build");
    Build(project, true, "-p:DesignTimeBuild=true", "-p:SkipCompilerExecution=true", "-p:ProvideCommandLineArgs=true", "-p:TargetFramework=" + frameworks[0], "-t:Compile");
    Check(Outputs().All(static path => !File.Exists(path)), "a design-time build writes nothing");

    Step("First build");
    Build(project, true);
    Check(Outputs().All(File.Exists), "each target framework has the description");
    Check(!Directory.Exists(Path.Combine(project, "contracts")), "nothing is published");

    Step("Second build");
    var times = GetTimes();
    Check(times.Length == 2 * frameworks.Length, "there are stamps");
    Build(project, true);
    Check(times.SequenceEqual(GetTimes()), "it does nothing");

    Step("Publish");
    Check(Build(project, true, "-p:UpdateContracts=true").Contains("Published " + published, StringComparison.Ordinal), "the file is named");
    var first = File.ReadAllText(published);
    Check(first == File.ReadAllText(Outputs()[0]), "it is the description");
    Build(project, true); // Runs once more, because the published file is new
    times = GetTimes();
    Build(project, true);
    Check(times.SequenceEqual(GetTimes()), "then nothing");

    Step("Change of the documentation");
    WriteContract(Contract.Replace("A clock.", "A clock on the wall."));
    Build(project, true);
    Check(File.ReadAllText(published) == first, "the published file stays");
    Check(File.ReadAllText(Outputs()[0]) != first, "the description changes");

    Step("Compatible change");
    const string method = "/// <summary>Sets the clock.</summary>\n    Task SetTimeAsync(DateTimeOffset time, CancellationToken cancellationToken);";
    var compatible = Contract.Replace("    Task<ClockState>", $"    {method}\n    Task<ClockState>");
    WriteContract(compatible);
    var output = Build(project, false);
    Check(output.Contains(published, StringComparison.Ordinal) && output.Contains("error JRPC102: 'sample.clock' is published as 1.0 and has changed since: the method 'sample.clock/setTime' is new. Set Minor = 1", StringComparison.Ordinal), "JRPC102 at the published file");
    Check(Build(project, false).Contains("error JRPC102", StringComparison.Ordinal), "the error stays when nothing changes");
    Build(project, false, "-p:UpdateContracts=true");
    Check(File.ReadAllText(published) == first, "an update does not hide it");
    WriteContract(compatible.Replace("1, Json", "1, Minor = 1, Json"));
    Build(project, true);
    Build(project, true, "-p:UpdateContracts=true");
    var second = File.ReadAllText(published);
    Check(second.Contains("\"version\": \"1.1\"", StringComparison.Ordinal), "the next version is published");

    Step("Breaking change");
    WriteContract(compatible.Replace("1, Json", "1, Minor = 2, Json").Replace("int Offset", "long Offset"));
    output = Build(project, false);
    Check(output.Contains(published + "(", StringComparison.Ordinal) && output.Contains("error JRPC101: The member 'offset' of 'ClockState' has the type", StringComparison.Ordinal), "JRPC101 at the published file");
    Build(project, false, "-p:UpdateContracts=true");
    Check(File.ReadAllText(published) == second, "an update does not hide it");
    File.Delete(published);
    Build(project, true, "-p:UpdateContracts=true");
    Check(File.ReadAllText(published).Contains("int64", StringComparison.Ordinal), "a deleted file is written again");

    Step("Removed contract");
    var third = File.ReadAllText(published);
    var current = File.ReadAllText(Path.Combine(project, "IClock.cs"));
    WriteContract($"#if NET10_0\n{current}\n#endif");
    Build(project, true);
    Check(true, "one target framework with the contract is enough");
    WriteContract(current.Replace("sample.clock", "sample.watch"));
    const string removed = "error JRPC101: The project has no contract 'sample.clock' 1.x any more.";
    output = Build(project, false);
    Check(output.Contains(published + "(4", StringComparison.Ordinal) && output.Contains(removed, StringComparison.Ordinal), "JRPC101 at the published file of a renamed contract");
    WriteContract("");
    Check(Build(project, false, "-p:UpdateContracts=true").Contains(removed, StringComparison.Ordinal) && File.ReadAllText(published) == third, "also without any contract, and an update does not hide it");
    var projectFile = Path.Combine(project, "My Service.csproj");
    var projectText = File.ReadAllText(projectFile);
    File.WriteAllText(projectFile, projectText.Replace($"<TargetFrameworks>{string.Join(';', frameworks)}</TargetFrameworks>", $"<TargetFramework>{frameworks[0]}</TargetFramework>"));
    Check(Build(project, false).Contains(removed, StringComparison.Ordinal), "also with one target framework");
    File.WriteAllText(projectFile, projectText);
    Build(project, true, "-t:Clean");
    var shared = Path.Combine(root, "contracts");
    Directory.CreateDirectory(shared);
    File.Move(published, Path.Combine(shared, "sample.clock.openrpc.json"));
    File.WriteAllText(published, "{}");
    Build(project, true);
    Check(true, "a clean, and a file of somebody else, are no error");
    Build(project, true, "-p:JsonRpcContractsFolder=../contracts");
    Check(true, "a folder outside of the project can have the contracts of others");
    File.Move(Path.Combine(shared, "sample.clock.openrpc.json"), published, overwrite: true);
    WriteContract(current);

    Step("Project that references the first one");
    var other = Path.Combine(root, "Other");
    Directory.CreateDirectory(other);
    WriteProject(other, """<ProjectReference Include="../My Service/My Service.csproj" />""");
    File.WriteAllText(Path.Combine(other, "Other.cs"), "public class Other(IClock clock) { public IClock Clock { get; } = clock; }");
    Build(other, true);
    Check(Directory.GetFiles(Path.Combine(other, "obj"), "jsonrpc.stamp", SearchOption.AllDirectories).Length == frameworks.Length, "the targets are transitive");
    Check(Directory.GetDirectories(Path.Combine(other, "obj"), "jsonrpc", SearchOption.AllDirectories).Length == 0, "it has no files");

    Step("Web project");
    var web = Path.Combine(root, "Web");
    var webProject = Path.Combine(web, "Web.csproj");
    const string setting = "<Content Update=\"contracts/*.json\" CopyToPublishDirectory=\"Always\" />";
    Directory.CreateDirectory(web);
    WriteProject(web, """<PackageReference Include="XenoAtom.JsonRpc" Version="0.0.1-test" />""");
    File.WriteAllText(webProject, File.ReadAllText(webProject).Replace("Microsoft.NET.Sdk", "Microsoft.NET.Sdk.Web"));
    File.WriteAllText(Path.Combine(web, "Web.cs"), Contract.Replace("[JsonRpcContract", "public static class Program { public static void Main() { } }\n\n[JsonRpcContract"));
    File.WriteAllText(Path.Combine(web, "appsettings.json"), "{}");
    Build(web, true, "-p:UpdateContracts=true");
    Check(File.Exists(Path.Combine(web, "contracts", "sample.clock.openrpc.json")), "the contract is published in the project");
    Check(Publish().SequenceEqual(["appsettings.json"]), "it is not in the output and not in the published application, other files are");
    File.WriteAllText(webProject, File.ReadAllText(webProject).Replace("<ItemGroup>", "<ItemGroup>" + setting));
    Check(Publish().SequenceEqual(["appsettings.json", "sample.clock.openrpc.json"]), "unless the project says so");

    string[] Publish()
    {
        var folder = Path.Combine(root, "published");
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        Run(web, "dotnet", ["publish", "-c", "Release", "-f", frameworks[0], "-o", folder], succeeds: true);
        Check(Directory.GetFiles(Path.Combine(web, "bin"), "*.openrpc.json", SearchOption.AllDirectories).Length == 0, "the output has no contract");
        return [.. Directory.GetFiles(folder, "*.json", SearchOption.AllDirectories).Select(static path => Path.GetFileName(path)).Where(static name => name is "appsettings.json" || name.EndsWith(".openrpc.json", StringComparison.Ordinal)).Order(StringComparer.Ordinal)];
    }

    Step("Clean");
    Build(project, true, "-t:Clean");
    Check(GetTimes().Length == 0 && File.Exists(published), "all files in obj are gone, the published one is not");

    Console.WriteLine($"Passed in {watch.Elapsed.TotalSeconds:0} s");
    return 0;
}
catch (InvalidOperationException exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}
finally
{
    try
    {
        Directory.Delete(root, recursive: true);
    }
    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
    {
        Console.WriteLine($"Cannot delete {root}: {exception.Message}"); // The compiler server can still have a file open
    }
}

string? GetOption(string name) => Array.IndexOf(args, name) is >= 0 and var index ? args[index + 1] : null;

static string GetFolder([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

static void Step(string name) => Console.WriteLine(name);

static void Check(bool condition, string text) => Console.WriteLine(condition ? $"  ok: {text}" : throw new InvalidOperationException($"FAILED: {text}"));

void WriteProject(string folder, string reference) => File.WriteAllText(Path.Combine(folder, Path.GetFileName(folder) + ".csproj"), $"""
    <Project Sdk="Microsoft.NET.Sdk">
      <PropertyGroup>
        <TargetFrameworks>{string.Join(';', frameworks)}</TargetFrameworks>
        <ImplicitUsings>enable</ImplicitUsings>
        <Nullable>enable</Nullable>
        <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
      </PropertyGroup>
      <ItemGroup>
        {reference}
      </ItemGroup>
    </Project>
    """);

void WriteContract(string text) => File.WriteAllText(Path.Combine(project, "IClock.cs"), text);

string[] Outputs() => [.. frameworks.Select(framework => Path.Combine(project, "obj", "Release", framework, "jsonrpc", "sample.clock.openrpc.json"))];

(string, DateTime)[] GetTimes() => [.. Directory.GetFiles(Path.Combine(project, "obj"), "*", SearchOption.AllDirectories).Where(static path => path.Contains("jsonrpc", StringComparison.Ordinal)).Order().Select(static path => (path, File.GetLastWriteTimeUtc(path)))];

string Build(string folder, bool succeeds, params string[] options) => Run(folder, "dotnet", ["build", "-c", "Release", .. options], succeeds);

string Run(string folder, string program, string[] arguments, bool succeeds)
{
    var start = new ProcessStartInfo(program, arguments) { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true };
    start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
    start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
    // "dotnet run" sets some of these for its own SDK
    foreach (var name in start.Environment.Keys.Where(static name => name.StartsWith("MSBuild", StringComparison.Ordinal) || name is "DOTNET_HOST_PATH").ToArray()) start.Environment.Remove(name);
    if (folder != repository) start.Environment["NUGET_PACKAGES"] = Path.Combine(root, "cache");
    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd() + error.Result;
    process.WaitForExit();
    if (process.ExitCode == 0 != succeeds) throw new InvalidOperationException($"FAILED: {program} {string.Join(' ', arguments)} ended with {process.ExitCode}\n{output}");
    return output;
}
