// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

// Tests the package as a user gets it: packs the library, and builds a project outside of the repository with it, again and again with changes of its contract or of its record with a schema.
// The parts are independent and run at the same time, each in a folder of its own. The lines of a part are written together when it ends.
//
//   dotnet run eng/PackageTest.cs                     with the newest SDK
//   dotnet run eng/PackageTest.cs -- --sdk 10.0.100   with another SDK, for net10.0 only when it is one of .NET 10

using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;

var watch = Stopwatch.StartNew();
var sdk = Array.IndexOf(args, "--sdk") is >= 0 and var index ? args[index + 1] : null;
string[] frameworks = sdk?.StartsWith("10.", StringComparison.Ordinal) == true ? ["net10.0"] : ["net10.0", "net11.0"];
// The current directory is the real path. The one of GetTempPath begins with a link on macOS, and the messages of the build have the real one.
Directory.SetCurrentDirectory(Path.GetTempPath());
var root = Path.Combine(Directory.GetCurrentDirectory(), "XenoAtom.JsonRpc test " + Guid.NewGuid().ToString("N")[..8]); // With spaces

try
{
    Directory.CreateDirectory(root);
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

    if (!new PackPart(root, frameworks).Execute()) return 1;

    Part[] parts = [new ServicePart(root, frameworks), new SchemaPart(root, frameworks), new RemovedContractPart(root, frameworks), new WebPart(root, frameworks), new ReferencePart(root, frameworks), new DescriptionPart(root, frameworks)];
    var results = await Task.WhenAll(parts.Select(static part => Task.Factory.StartNew(part.Execute, TaskCreationOptions.LongRunning)));
    var hasPassed = results.All(static result => result);
    Console.WriteLine($"{(hasPassed ? "Passed" : "FAILED")} in {watch.Elapsed.TotalSeconds:0} s");
    return hasPassed ? 0 : 1;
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

internal sealed class PackPart(string root, string[] frameworks) : Part(root, frameworks, "Pack")
{
    protected override void Run()
    {
        var repository = Path.GetFullPath(Path.Combine(GetFolder(), ".."));
        var artifacts = Path.Combine(Root, "artifacts");
        RunIn(repository, ["pack", Path.Combine("src", "XenoAtom.JsonRpc"), "-c", "Release", "-o", Path.Combine(Root, "packages"), "--artifacts-path", artifacts, "-p:MinVerVersionOverride=0.0.1-test"], succeeds: true, hasOwnCache: false);

        // Not older ones, from the usual output folder of the repository
        using var package = ZipFile.OpenRead(Directory.GetFiles(Path.Combine(Root, "packages"), "*.nupkg").Single());
        foreach (var (entry, project) in new[] { ("analyzers/dotnet/cs", "XenoAtom.JsonRpc.Generators"), ("tasks/netstandard2.0", "XenoAtom.JsonRpc.Build") })
        {
            using var stream = package.GetEntry($"{entry}/{project}.dll")!.Open();
            using var content = new MemoryStream();
            stream.CopyTo(content);
            Check(content.ToArray().AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(artifacts, "bin", project, "release", project + ".dll"))), $"the package contains the {project} that was just built");
        }
    }

    private static string GetFolder([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
}

internal sealed class ServicePart(string root, string[] frameworks) : Part(root, frameworks, "Service")
{
    protected override void Run()
    {
        CreateProject();

        Step("Design-time build");
        Build(true, "-p:DesignTimeBuild=true", "-p:SkipCompilerExecution=true", "-p:ProvideCommandLineArgs=true", "-p:TargetFramework=" + Frameworks[0], "-t:Compile");
        Check(Outputs().All(static path => !File.Exists(path)), "a design-time build writes no contracts");
        var copy = Path.Combine(Project, "obj", "Release", Frameworks[0], "jsonrpc.references", "XenoAtom.JsonRpc.xmldoc");
        Check(File.Exists(copy), "the compiler has the reference documentation");
        Build(true, "-t:Clean");
        Check(!File.Exists(copy), "clean removes even a design-time copy");

        Step("First build");
        Build(true);
        Check(Outputs().All(File.Exists), "each target framework has the description");
        Check(!Directory.Exists(Path.Combine(Project, "contracts")), "nothing is published");

        Step("Second build");
        var times = GetTimes();
        Check(times.Count(static item => Path.GetFileName(item.Item1) == "jsonrpc.stamp") == Frameworks.Length, "there are stamps");
        Build(true);
        Check(times.SequenceEqual(GetTimes()), "it does nothing");

        Step("Publish");
        Check(Build(true, "-p:UpdateContracts=true").Contains("Published " + Published, StringComparison.Ordinal), "the file is named");
        var first = File.ReadAllText(Published);
        Check(first == File.ReadAllText(Outputs()[0]), "it is the description");
        Build(true); // Runs once more, because the published file is new
        times = GetTimes();
        Build(true);
        Check(times.SequenceEqual(GetTimes()), "then nothing");

        Step("Change of the documentation");
        WriteContract(Contract.Replace("A clock.", "A clock on the wall."));
        Build(true);
        Check(File.ReadAllText(Published) == first, "the published file stays");
        Check(File.ReadAllText(Outputs()[0]) != first, "the description changes");

        Step("Compatible change");
        const string method = "/// <summary>Sets the clock.</summary>\n    Task SetTimeAsync(DateTimeOffset time, CancellationToken cancellationToken);";
        var compatible = Contract.Replace("    Task<ClockState>", $"    {method}\n    Task<ClockState>");
        WriteContract(compatible);
        var output = Build(false);
        Check(output.Contains(Published, StringComparison.Ordinal) && output.Contains("error JRPC102: 'sample.clock' is published as 1.0 and has changed since: the method 'sample.clock/setTime' is new. Set Minor = 1", StringComparison.Ordinal), "JRPC102 at the published file");
        Check(Build(false).Contains("error JRPC102", StringComparison.Ordinal), "the error stays when nothing changes");
        Build(false, "-p:UpdateContracts=true");
        Check(File.ReadAllText(Published) == first, "an update does not hide it");
        WriteContract(compatible.Replace("1, Json", "1, Minor = 1, Json"));
        Build(true);
        Build(true, "-p:UpdateContracts=true");
        var second = File.ReadAllText(Published);
        Check(second.Contains("\"version\": \"1.1\"", StringComparison.Ordinal), "the next version is published");

        Step("Breaking change");
        WriteContract(compatible.Replace("1, Json", "1, Minor = 2, Json").Replace("int Offset", "long Offset"));
        output = Build(false);
        Check(output.Contains(Published + "(", StringComparison.Ordinal) && output.Contains("error JRPC101: The member 'offset' of 'ClockState' has the type", StringComparison.Ordinal), "JRPC101 at the published file");
        Build(false, "-p:UpdateContracts=true");
        Check(File.ReadAllText(Published) == second, "an update does not hide it");
        File.Delete(Published);
        Build(true, "-p:UpdateContracts=true");
        Check(File.ReadAllText(Published).Contains("int64", StringComparison.Ordinal), "a deleted file is written again");

        Step("Project that references the first one");
        var other = Path.Combine(Folder, "Other");
        Directory.CreateDirectory(other);
        WriteProject(other, """<ProjectReference Include="../My Service/My Service.csproj" />""");
        File.WriteAllText(Path.Combine(other, "Other.cs"), "public class Other(IClock clock) { public IClock Clock { get; } = clock; }");
        BuildIn(other, true);
        Check(Directory.GetFiles(Path.Combine(other, "obj"), "jsonrpc.stamp", SearchOption.AllDirectories).Length == Frameworks.Length, "the targets are transitive");
        Check(Directory.GetDirectories(Path.Combine(other, "obj"), "jsonrpc", SearchOption.AllDirectories).Length == 0, "it has no files");

        Step("Clean");
        Build(true, "-t:Clean");
        Check(GetTimes().Length == 0 && File.Exists(Published), "all files in obj are gone, the published one is not");
    }

    private string[] Outputs() => [.. Frameworks.Select(framework => Path.Combine(Project, "obj", "Release", framework, "jsonrpc", "sample.clock.openrpc.json"))];
}

internal sealed class SchemaPart(string root, string[] frameworks) : Part(root, frameworks, "Schema of a record")
{
    protected override void Run()
    {
        CreateProject();
        WriteContract(Settings);
        var published = Path.Combine(Project, "contracts", "sample.clock.settings.schema.json");
        string[] outputs = [.. Frameworks.Select(framework => Path.Combine(Project, "obj", "Release", framework, "jsonrpc", "sample.clock.settings.schema.json"))];

        Step("Publish");
        Build(true);
        Check(outputs.All(File.Exists) && !File.Exists(published), "each target framework has the schema, and nothing is published");
        Check(Build(true, "-p:UpdateContracts=true").Contains("Published " + published, StringComparison.Ordinal), "the file is named");
        var first = File.ReadAllText(published);
        Check(outputs.All(path => File.ReadAllText(path) == first), "it is the schema");
        Build(true); // Runs once more, because the published file is new
        var times = GetTimes();
        Build(true);
        Check(times.SequenceEqual(GetTimes()), "then nothing");

        Step("Missing schema in obj");
        foreach (var path in outputs) File.Delete(path);
        Build(true);
        Check(outputs.All(path => File.ReadAllText(path) == first), "a build restores the missing schema in each target framework");

        Step("Compatible change");
        var compatible = Settings.Replace("Range(1, 24)", "Range(1, 48)");
        WriteContract(compatible);
        Check(Build(false).Contains(published + "(", StringComparison.Ordinal), "an error at the published file");
        Check(Build(false).Contains("error JRPC102: The schema 'sample.clock.settings' has changed since it was published: 'hours' has the maximum 48 and had 24.", StringComparison.Ordinal), "JRPC102, also when nothing changes");
        Build(true, "-p:UpdateContracts=true");
        var second = File.ReadAllText(published);
        Check(second.Contains("\"maximum\": 48", StringComparison.Ordinal), "an update publishes it");
        Build(true);

        Step("Breaking change");
        WriteContract(Settings);
        Check(Build(false).Contains("error JRPC101: In the schema 'sample.clock.settings', 'hours' has the maximum 24 and had 48.", StringComparison.Ordinal), "JRPC101");
        Build(false, "-p:UpdateContracts=true");
        Check(File.ReadAllText(published) == second, "an update does not hide it");
        File.Delete(published);
        Build(true, "-p:UpdateContracts=true");
        Check(File.ReadAllText(published) == first, "a deleted file is written again");

        Step("Errors of the record");
        WriteContract(Settings.Replace("/// <summary>The hours of its dial.</summary>", ""));
        Check(Build(false).Contains("error JRPC013: 'Hours' needs a <summary>", StringComparison.Ordinal), "JRPC013 without a description");
        WriteContract(Settings.Replace("sample.clock.settings", "sample.watch.settings"));
        Check(Build(false, "-p:UpdateContracts=true").Contains("error JRPC101: The project has no schema 'sample.clock.settings' any more.", StringComparison.Ordinal), "JRPC101 for another name");
    }
}

internal sealed class RemovedContractPart(string root, string[] frameworks) : Part(root, frameworks, "Removed contract")
{
    protected override void Run()
    {
        CreateProject();

        Build(true, "-p:UpdateContracts=true");
        var first = File.ReadAllText(Published);
        WriteContract($"#if NET10_0\n{Contract}\n#endif");
        Build(true);
        Check(true, "one target framework with the contract is enough");
        WriteContract(Contract.Replace("sample.clock", "sample.watch"));
        const string removed = "error JRPC101: The project has no contract 'sample.clock' 1.x any more.";
        var output = Build(false);
        Check(output.Contains(Published + "(4", StringComparison.Ordinal) && output.Contains(removed, StringComparison.Ordinal), "JRPC101 at the published file of a renamed contract");
        WriteContract("");
        Check(Build(false, "-p:UpdateContracts=true").Contains(removed, StringComparison.Ordinal) && File.ReadAllText(Published) == first, "also without any contract, and an update does not hide it");
        var projectText = File.ReadAllText(ProjectFile);
        File.WriteAllText(ProjectFile, projectText.Replace(FrameworksProperty, $"<TargetFramework>{Frameworks[0]}</TargetFramework>"));
        Check(Build(false).Contains(removed, StringComparison.Ordinal), "also with one target framework");
        File.WriteAllText(ProjectFile, projectText);
        Build(true, "-t:Clean");
        var shared = Path.Combine(Folder, "contracts");
        Directory.CreateDirectory(shared);
        File.Move(Published, Path.Combine(shared, "sample.clock.openrpc.json"));
        File.WriteAllText(Published, "{}");
        Build(true);
        Check(true, "a clean, and a file of somebody else, are no error");
        Build(true, "-p:JsonRpcContractsFolder=../contracts");
        Check(true, "a folder outside of the project can have the contracts of others");
    }
}

internal sealed class WebPart(string root, string[] frameworks) : Part(root, frameworks, "Web project")
{
    protected override void Run()
    {
        CreateProject();

        const string setting = "<Content Update=\"contracts/*.json\" CopyToPublishDirectory=\"Always\" />";
        File.WriteAllText(ProjectFile, File.ReadAllText(ProjectFile).Replace("Microsoft.NET.Sdk", "Microsoft.NET.Sdk.Web"));
        WriteContract(Contract.Replace("[JsonRpcContract", "public static class Program { public static void Main() { } }\n\n[JsonRpcContract"));
        File.WriteAllText(Path.Combine(Project, "Settings.cs"), Settings);
        File.WriteAllText(Path.Combine(Project, "appsettings.json"), "{}");
        Build(true, "-p:UpdateContracts=true");
        Check(File.Exists(Published) && File.Exists(Path.Combine(Project, "contracts", "sample.clock.settings.schema.json")), "the contract and the schema are published in the project");
        Check(Publish().SequenceEqual(["appsettings.json"]), "they are not in the output and not in the published application, other files are");
        File.WriteAllText(ProjectFile, File.ReadAllText(ProjectFile).Replace("<ItemGroup>", "<ItemGroup>" + setting));
        Check(Publish().SequenceEqual(["appsettings.json", "sample.clock.openrpc.json", "sample.clock.settings.schema.json"]), "unless the project says so");

        string[] Publish()
        {
            var folder = Path.Combine(Folder, "published");
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            RunIn(Project, ["publish", "-c", "Release", "-f", Frameworks[0], "-o", folder], succeeds: true);
            Check(!Directory.GetFiles(Path.Combine(Project, "bin"), "sample.*.json", SearchOption.AllDirectories).Any(), "the output has neither of them");
            return [.. Directory.GetFiles(folder, "*.json", SearchOption.AllDirectories).Select(static path => Path.GetFileName(path)).Where(static name => name is "appsettings.json" || name.StartsWith("sample.", StringComparison.Ordinal)).Order(StringComparer.Ordinal)];
        }
    }
}

internal sealed class ReferencePart(string root, string[] frameworks) : Part(root, frameworks, "Referenced project")
{
    protected override void Run()
    {
        // Alarm references Watch, which references My Service.
        CreateProject();
        var watch = AddProject("Watch", "../My Service/My Service.csproj");
        var alarm = AddProject("Alarm", "../Watch/Watch.csproj");

        BuildIn(Path.Combine(Folder, "Alarm"), true, "-p:UpdateContracts=true");
        Check(File.Exists(alarm), "the contract of the project that is built is published");
        Check(!File.Exists(watch) && !File.Exists(Published), "those of the projects that it references are not");

        File.Delete(alarm);
        File.WriteAllText(Path.Combine(Folder, "All.slnx"), """<Solution><Project Path="Alarm/Alarm.csproj" /><Project Path="Watch/Watch.csproj" /><Project Path="My Service/My Service.csproj" /></Solution>""");
        BuildIn(Folder, true, "-p:UpdateContracts=true");
        Check(File.Exists(alarm) && File.Exists(watch) && File.Exists(Published), "a solution publishes the contracts of all its projects");
    }

    /// <summary>Adds a project with a contract, and gets the path of the published contract.</summary>
    private string AddProject(string name, string reference)
    {
        var folder = Path.Combine(Folder, name);
        var contract = $"sample.{name.ToLowerInvariant()}";
        Directory.CreateDirectory(folder);
        WriteProject(folder, $"""{PackageReference}<ProjectReference Include="{reference}" />""");
        File.WriteAllText(Path.Combine(folder, $"I{name}.cs"), Contract.Replace("Clock", name).Replace("sample.clock", contract));
        return Path.Combine(folder, "contracts", contract + ".openrpc.json");
    }
}

internal sealed class DescriptionPart(string root, string[] frameworks) : Part(root, frameworks, "Types of references")
{
    private const string Library = """
        namespace NAME;

        /// <summary>The NAME state.</summary>
        /// <param name="Size">The NAME size.</param>
        public sealed record State(int Size)
        {
            /// <summary>The NAME kind.</summary>
            public Kind Kind { get; set; } = Create();

            private static Kind Create() => Kind.One;
        }

        /// <summary>The kinds of NAME.</summary>
        public enum Kind
        {
            /// <summary>The first NAME.</summary>
            One,
        }
        """;

    private const string Service = """
        using System.Text.Json.Serialization;
        using XenoAtom.JsonRpc;

        /// <summary>A clock.</summary>
        [JsonRpcContract("sample.clock", 1, Json = typeof(ClockJson))]
        public interface IClock
        {
            /// <summary>Gets the first state.</summary>
            /// <returns>The first state.</returns>
            Task<Near.State> GetNearAsync(CancellationToken cancellationToken);

            /// <summary>Gets the second state.</summary>
            /// <param name="framing">How messages end.</param>
            /// <returns>The second state.</returns>
            Task<Far.State> GetFarAsync(JsonRpcFraming framing, CancellationToken cancellationToken);
        }

        [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
        [JsonSerializable(typeof(JsonRpcFraming))]
        [JsonSerializable(typeof(Near.State), TypeInfoPropertyName = "NearState"), JsonSerializable(typeof(Far.State), TypeInfoPropertyName = "FarState")]
        [JsonSerializable(typeof(Near.Kind), TypeInfoPropertyName = "NearKind"), JsonSerializable(typeof(Far.Kind), TypeInfoPropertyName = "FarKind")]
        public sealed partial class ClockJson : JsonSerializerContext;
        """;

    private const string DescriptionsAreErrors = "-p:WarningsAsErrors=JRPC017";

    protected override void Run()
    {
        // My Service references the project Near and the package Far.
        var near = AddLibrary("Near");
        RunIn(AddLibrary("Far"), ["pack", "-c", "Release", "-o", Path.Combine(Root, "packages"), "-p:Version=1.0.0"], succeeds: true);
        CreateProject();
        WriteProject(Project, $"""{PackageReference}<PackageReference Include="Far" Version="1.0.0" /><ProjectReference Include="../Near/Near.csproj" />""");
        WriteContract(Service);

        Step("Descriptions");
        Build(true, "-p:UpdateContracts=true", DescriptionsAreErrors);
        var published = File.ReadAllText(Published);
        foreach (var name in new[] { "Near", "Far" })
        {
            foreach (var text in new[] { $"The {name} state.", $"The {name} size.", $"The {name} kind.", $"The kinds of {name}.", $"The first {name}." })
                if (!published.Contains(text, StringComparison.Ordinal)) Check(false, $"the document has '{text}'");
        }

        Check(published.Contains("One message on each line.", StringComparison.Ordinal), "even the package of the generator can supply a type");

        Step("Changes of the referenced project");
        Build(true); // Runs once more, because the published file is new
        var times = GetAssemblyTimes();
        WriteLibrary(near, Library.Replace("Create() => Kind.One", "Create() => (Kind)1"));
        Build(true);
        Check(times.Length == Frameworks.Length && times.SequenceEqual(GetAssemblyTimes()), "unchanged descriptions do not recompile the service");
        WriteLibrary(near, Library.Replace("The NAME size.", "The new size."));
        Build(true);
        Check(GetDocuments().All(static document => document.Contains("The new size.", StringComparison.Ordinal)), "another description is in the document");
        Check(File.ReadAllText(Published) == published, "it needs no new version, and the published file stays");

        Step("Documentation files with mistakes");
        var files = Directory.GetFiles(Path.Combine(near, "bin"), "Near.xml", SearchOption.AllDirectories);
        Check(files.Length == Frameworks.Length, "each target framework has a file");
        foreach (var file in files) File.WriteAllText(file, File.ReadAllText(file).Split("</member>")[0] + "</member><member");
        Build(true, "--no-dependencies");
        Check(GetDocuments().All(static document => document.Contains("The Near state.", StringComparison.Ordinal) && !document.Contains("The kinds of Near.", StringComparison.Ordinal)), "half of a file has the first descriptions");
        foreach (var file in files) File.Delete(file);
        Build(true, "--no-dependencies");
        Check(GetDocuments().All(static document => !document.Contains("The Near state.", StringComparison.Ordinal) && document.Contains("The Far state.", StringComparison.Ordinal)), "without a file, only its descriptions are missing");
        Check(Build(false, "--no-incremental", "--no-dependencies", DescriptionsAreErrors).Contains("error JRPC017: 'State' needs a <summary> for the description of the contract: it is in 'Near', whose project must also set GenerateDocumentationFile", StringComparison.Ordinal), "JRPC017 when the project makes an error of it");
        Build(true, DescriptionsAreErrors);
        Check(GetDocuments().All(static document => document.Contains("The new size.", StringComparison.Ordinal)), "the next build has all of them");

        Step("Clean");
        Check(GetCopies().Length == 3 * Frameworks.Length, "the copies are in obj");
        Build(true, "-t:Clean");
        Check(GetCopies().Length == 0, "they are gone");
    }

    private string AddLibrary(string name)
    {
        var folder = Path.Combine(Folder, name);
        Directory.CreateDirectory(folder);
        WriteProject(folder, "", "<GenerateDocumentationFile>true</GenerateDocumentationFile>");
        WriteLibrary(folder, Library);
        return folder;
    }

    private static void WriteLibrary(string folder, string text) => File.WriteAllText(Path.Combine(folder, "State.cs"), text.Replace("NAME", Path.GetFileName(folder)));

    private string[] GetDocuments() => [.. Frameworks.Select(framework => File.ReadAllText(Path.Combine(Project, "obj", "Release", framework, "jsonrpc", "sample.clock.openrpc.json")))];

    private DateTime[] GetAssemblyTimes() => [.. Frameworks.Select(framework => Path.Combine(Project, "obj", "Release", framework, "My Service.dll")).Where(File.Exists).Select(File.GetLastWriteTimeUtc)];

    /// <summary>Gets the copies of the documentation files of the project and both packages.</summary>
    private string[] GetCopies() => Directory.GetFiles(Path.Combine(Project, "obj"), "*.xmldoc", SearchOption.AllDirectories);
}

/// <summary>A part of the test, with a project in a folder of its own.</summary>
internal abstract class Part(string root, string[] frameworks, string name)
{
    protected const string Contract = """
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

    /// <summary>A record with a schema. Its property has a <c>set</c>, because .NET 10 loses the initial value of an <c>init</c>.</summary>
    protected const string Settings = """
        using System.ComponentModel.DataAnnotations;
        using System.Text.Json.Serialization;
        using XenoAtom.JsonRpc;

        /// <summary>How a clock looks.</summary>
        [JsonRpcSchema("sample.clock.settings", Json = typeof(SettingsJson))]
        public sealed record ClockSettings
        {
            /// <summary>The hours of its dial.</summary>
            [Range(1, 24)]
            public int Hours { get; set; } = 12;
        }

        [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
        [JsonSerializable(typeof(ClockSettings))]
        public sealed partial class SettingsJson : JsonSerializerContext;
        """;

    protected const string PackageReference = """<PackageReference Include="XenoAtom.JsonRpc" Version="0.0.1-test" />""";

    private static readonly Lock s_console = new();

    private readonly StringBuilder _log = new();
    private string _lastRun = "";

    protected string Root { get; } = root;

    protected string[] Frameworks { get; } = frameworks;

    protected string FrameworksProperty => $"<TargetFrameworks>{string.Join(';', Frameworks)}</TargetFrameworks>";

    protected string Folder { get; } = Path.Combine(root, name);

    protected string Project => Path.Combine(Folder, "My Service");

    protected string ProjectFile => Path.Combine(Project, "My Service.csproj");

    protected string Published => Path.Combine(Project, "contracts", "sample.clock.openrpc.json");

    /// <summary>Runs the part, and writes all its lines. It never throws, so the other parts always end too.</summary>
    /// <returns>Whether it has passed.</returns>
    public bool Execute()
    {
        var watch = Stopwatch.StartNew();
        var hasPassed = false;
        try
        {
            Run();
            hasPassed = true;
        }
        catch (TestFailedException exception)
        {
            _log.AppendLine(exception.Message);
        }
        catch (Exception exception)
        {
            _log.AppendLine($"FAILED: {exception}");
        }

        lock (s_console) Console.Write($"== {name}: {(hasPassed ? "passed" : "FAILED")} in {watch.Elapsed.TotalSeconds:0} s{Environment.NewLine}{_log}");
        return hasPassed;
    }

    protected abstract void Run();

    protected void Step(string text) => _log.AppendLine(text);

    protected void Check(bool condition, string text) => _log.AppendLine(condition ? $"  ok: {text}" : throw new TestFailedException($"FAILED: {text}. The last run was:\n{_lastRun}"));

    /// <summary>Creates the project with the package and the contract.</summary>
    protected void CreateProject()
    {
        Directory.CreateDirectory(Project);
        WriteProject(Project, PackageReference);
        WriteContract(Contract);
    }

    protected void WriteProject(string folder, string reference, string properties = "") => File.WriteAllText(Path.Combine(folder, Path.GetFileName(folder) + ".csproj"), $"""
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            {FrameworksProperty}
            <ImplicitUsings>enable</ImplicitUsings>
            <Nullable>enable</Nullable>
            <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
            {properties}
          </PropertyGroup>
          <ItemGroup>
            {reference}
          </ItemGroup>
        </Project>
        """);

    /// <summary>Gets when the files of the library in <c>obj</c> were written.</summary>
    protected (string, DateTime)[] GetTimes() => [.. Directory.GetFiles(Path.Combine(Project, "obj"), "*", SearchOption.AllDirectories).Where(static path => path.Contains("jsonrpc", StringComparison.Ordinal)).Order().Select(static path => (path, File.GetLastWriteTimeUtc(path)))];

    protected void WriteContract(string text) => File.WriteAllText(Path.Combine(Project, "IClock.cs"), text);

    protected string Build(bool succeeds, params string[] options) => BuildIn(Project, succeeds, options);

    protected string BuildIn(string folder, bool succeeds, params string[] options) => RunIn(folder, ["build", "-c", "Release", .. options], succeeds);

    protected string RunIn(string folder, string[] arguments, bool succeeds, bool hasOwnCache = true)
    {
        var start = new ProcessStartInfo("dotnet", arguments) { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        // "dotnet run" sets some of these for its own SDK
        foreach (var name in start.Environment.Keys.Where(static name => name.StartsWith("MSBuild", StringComparison.Ordinal) || name is "DOTNET_HOST_PATH").ToArray()) start.Environment.Remove(name);
        // All parts share it. NuGet locks each package that it installs.
        if (hasOwnCache) start.Environment["NUGET_PACKAGES"] = Path.Combine(Root, "cache");
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd() + error.Result;
        process.WaitForExit();
        _lastRun = $"dotnet {string.Join(' ', arguments)} ended with {process.ExitCode}\n{output}";
        if (process.ExitCode == 0 != succeeds) throw new TestFailedException($"FAILED: {_lastRun}");
        return output;
    }
}

/// <summary>A check that failed. Its message says everything.</summary>
internal sealed class TestFailedException(string message) : Exception(message);
