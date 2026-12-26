using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using BiomeFramework.Building;

namespace BiomeFramework.Cli;

public sealed class CliException(string message, int exitCode = 1) : Exception(message)
{
    public int ExitCode { get; } = exitCode;
}

public static class CliApplication
{
    private static readonly string[] ProjectCommands =
        ["validate", "build", "inspect", "test", "package", "stage", "preview", "export-room", "import-room"];

    public static int Run(string[] args)
    {
        try
        {
            if (Console.IsOutputRedirected || Console.IsErrorRedirected)
                Console.OutputEncoding = new UTF8Encoding(false);
        }
        catch (IOException) { }
        catch (PlatformNotSupportedException) { }
        try
        {
            if (args.Length == 0 || args[0] is "--help" or "-h" or "help")
            {
                PrintUsage();
                return 0;
            }
            return args[0] switch
            {
                "new" => RunNew(args[1..]),
                "entrances" => RunEntrances(args[1..]),
                "markers" => RunMarkers(args[1..]),
                "traps" => RunTraps(args[1..]),
                "features" => RunFeatures(args[1..]),
                "inventory" => HasProjectOption(args) ? ForwardProjectCommand(args) : RunInventory(args[1..]),
                "list" => RunList(args),
                "stage" when args.Any(a => a == "--build-dir" || a.StartsWith("--build-dir=", StringComparison.Ordinal)) => RunStage(args[1..]),
                _ when ProjectCommands.Contains(args[0], StringComparer.Ordinal) => ForwardProjectCommand(args),
                _ => Fail($"Unknown command '{args[0]}'.", 2),
            };
        }
        catch (CliException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return ex.ExitCode;
        }
    }

    private static int Fail(string message, int code)
    {
        Console.Error.WriteLine(message);
        Console.Error.WriteLine("Run 'biome --help' for usage.");
        return code;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
Biome Framework SDK CLI — release candidate; native acceptance pending

Usage:
  biome new <Name> [--output <parent-dir>] [--framework-root <dir>]
  biome <listing> [options]
  biome <command> [--project <dir>] [command options]

SDK listings (work from any directory; derived from the live build catalogs):
  entrances | list entrances   List the 16 supported physical entrance sources and verification status
                               (--rejected also lists every known stock id without a physical adapter)
  markers | list markers       List supported room markers with purpose and restrictions
  traps | list traps           List supported native trap/hazard marker types and placement restrictions
  features | list features     List registered SDK features (BiomeFeatures) and built-in capabilities
  inventory | list             Print all SDK listings (features, capabilities, entrances, markers, traps, tiles)
  list capabilities            List built-in SDK capabilities only (status wording notes offline/unverified items)
  stage --build-dir <dir> --mods-root <dir>
                               Stage a compiled build into a DCCM mods directory and generate the content-only
                               modinfo.json with the installed pak's absolute path (no project host required)

Project commands (arguments are forwarded to the project's C# host via `dotnet run`):
  new                 Create an immediately buildable starter biome project
  validate            Validate the project's biome, rooms, assets and enemy catalog
  build               Validate, generate artifacts and write build/ plus dist/<Id>-<Version>.zip
  inspect             Print the resolved biome, room features, graph and planning estimate
                      (--room <name> adds geometry, marker and placement details; --seed <n> selects a run)
  preview             Validate and write an offline HTML/SVG/ASCII preview report under preview/
                      (--seed <n> or --seeds <n>, --output <dir>)
  export-room         Export an authored room to Tiled 1.4 TMX or canonical JSON
                      (export-room <room> [--format tmx|json] [--output <file>])
  import-room         Import a Tiled TMX room into a room template JSON file
                      (import-room <tmx> --name <RoomName> [--output <file>])
  list, inventory     List supported tiles, markers, decorations, entrances, features and project content
                      (use `biome list --project <dir>` / `biome inventory --project <dir>`)
  test                Run the generated project's offline self-checks
  package             Build twice and verify a byte-reproducible package zip
  stage               Stage built mod folders into a DCCM mods directory and generate the content-only modinfo.json
                      with the installed pak's absolute path (--mods-root <dir>)
  help                Show this help

Project commands read biome.project.json from the current directory (or --project <dir>)
and forward to the project's own C# definition through `dotnet run`. See QUICKSTART.md.
""");
    }

    private static int RunStage(string[] args)
    {
        string? buildDir = null, modsRoot = null;
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg is "--help" or "-h")
            {
                Console.WriteLine("Usage: biome stage --build-dir <build> --mods-root <dccm-mods-dir>");
                return 0;
            }
            string NextValue(string name) => i + 1 < args.Length ? args[++i] : throw new CliException($"Option {name} needs a value.", 2);
            if (arg == "--build-dir") buildDir = NextValue(arg);
            else if (arg.StartsWith("--build-dir=", StringComparison.Ordinal)) buildDir = arg["--build-dir=".Length..];
            else if (arg == "--mods-root") modsRoot = NextValue(arg);
            else if (arg.StartsWith("--mods-root=", StringComparison.Ordinal)) modsRoot = arg["--mods-root=".Length..];
            else throw new CliException($"Unknown option '{arg}' for 'biome stage'.", 2);
        }
        if (string.IsNullOrWhiteSpace(buildDir)) throw new CliException("biome stage needs --build-dir <compiled build directory>.", 2);
        if (string.IsNullOrWhiteSpace(modsRoot)) throw new CliException("biome stage needs --mods-root <DCCM mods directory>.", 2);
        try
        {
            var staged = BiomeStager.Stage(buildDir, modsRoot);
            Console.WriteLine($"Staged mods into {staged.ModsDirectory}");
            Console.WriteLine($"  playable: {staged.PlayableDirectory}");
            Console.WriteLine($"  environment: {staged.EnvironmentDirectory}");
            Console.WriteLine($"  content: {staged.ContentDirectory}");
            Console.WriteLine($"  content descriptor: {staged.ContentModInfoPath}");
            Console.WriteLine($"  content paks: {staged.ContentPakPath}");
            return 0;
        }
        catch (BiomeBuildException ex)
        {
            Console.Error.WriteLine("Stage failed: " + ex.Message);
            return 1;
        }
    }

    private static bool HasProjectOption(string[] args) =>
        args.Any(a => a == "--project" || a.StartsWith("--project=", StringComparison.Ordinal));

    private static void RejectOptions(string command, string[] args, bool allowRejected = false, bool allowProject = false)
    {
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg is "--help" or "-h") continue;
            if (allowRejected && arg == "--rejected") continue;
            if (allowProject && (arg == "--project" || arg.StartsWith("--project=", StringComparison.Ordinal))) continue;
            if (arg.StartsWith("--", StringComparison.Ordinal) || arg.StartsWith('-'))
                throw new CliException($"Unknown option '{arg}' for 'biome {command}'.", 2);
            throw new CliException($"Unexpected argument '{arg}' for 'biome {command}'.", 2);
        }
    }

    private static int RunEntrances(string[] args)
    {
        if (args.Contains("--help") || args.Contains("-h"))
        {
            Console.WriteLine("Usage: biome entrances [--rejected]   (also: biome list entrances)");
            return 0;
        }
        RejectOptions("entrances", args, allowRejected: true);
        PrintEntrances(includeRejected: args.Contains("--rejected"));
        return 0;
    }

    private static int RunMarkers(string[] args)
    {
        if (args.Contains("--help") || args.Contains("-h"))
        {
            Console.WriteLine("Usage: biome markers   (also: biome list markers)");
            return 0;
        }
        RejectOptions("markers", args);
        PrintMarkers();
        return 0;
    }

    private static int RunTraps(string[] args)
    {
        if (args.Contains("--help") || args.Contains("-h"))
        {
            Console.WriteLine("Usage: biome traps   (also: biome list traps)");
            return 0;
        }
        RejectOptions("traps", args);
        PrintTraps();
        return 0;
    }

    private static int RunFeatures(string[] args)
    {
        if (args.Contains("--help") || args.Contains("-h"))
        {
            Console.WriteLine("Usage: biome features   (also: biome list features)");
            return 0;
        }
        RejectOptions("features", args);
        PrintFeatures();
        PrintCapabilities();
        return 0;
    }

    private static int RunInventory(string[] args)
    {
        if (args.Contains("--help") || args.Contains("-h"))
        {
            Console.WriteLine("Usage: biome inventory [--rejected]   (also: biome list)");
            return 0;
        }
        RejectOptions("inventory", args, allowRejected: true);
        PrintInventory(args.Contains("--rejected"));
        return 0;
    }

    private static int RunList(string[] args)
    {
        if (HasProjectOption(args)) return ForwardProjectCommand(args);
        if (args.Contains("--help") || args.Contains("-h"))
        {
            Console.WriteLine("Usage: biome list [entrances|markers|traps|features|capabilities|all] [--rejected]");
            Console.WriteLine("       biome list --project <dir>   (project inventory)");
            return 0;
        }
        string? section = null;
        bool rejected = false;
        for (int i = 1; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg == "--rejected") { rejected = true; continue; }
            if (arg.StartsWith('-')) throw new CliException($"Unknown option '{arg}' for 'biome list'.", 2);
            if (section is not null) throw new CliException($"Unexpected argument '{arg}' for 'biome list'.", 2);
            section = arg;
        }
        switch (section?.ToLowerInvariant())
        {
            case null:
            case "all":
            case "inventory":
                PrintInventory(rejected);
                return 0;
            case "entrances":
                PrintEntrances(rejected);
                return 0;
            case "markers":
                PrintMarkers();
                return 0;
            case "traps":
                PrintTraps();
                return 0;
            case "features":
                PrintFeatures();
                PrintCapabilities();
                return 0;
            case "capabilities":
                PrintCapabilities();
                return 0;
            default:
                throw new CliException($"Unknown list section '{section}'. Use entrances, markers, traps, features, capabilities or all.", 2);
        }
    }

    private static void PrintEntrances(bool includeRejected)
    {
        var sources = SdkDiscovery.EntranceSources;
        Console.WriteLine($"Supported physical entrance sources ({sources.Count}) — derived from EntranceAdapters:");
        Console.WriteLine($"  {"ID",-18} {"NATIVE CLASS",-34} {"LEVEL",-30} VERIFICATION");
        foreach (var source in sources)
            Console.WriteLine($"  {source.Id,-18} {source.NativeClass,-34} {source.LevelName,-30} {source.Verification}");
        int nativeVerified = sources.Count(s => s.NativeVerified);
        Console.WriteLine();
        Console.WriteLine($"{nativeVerified} native-verified ({string.Join(", ", sources.Where(s => s.NativeVerified).Select(s => s.Id))}); {sources.Count - nativeVerified} supported sources are offline/structural only.");
        Console.WriteLine("Rejected / unknown source ids (for UsePhysicalEntrance / BiomeEntrance.SourceLevel):");
        foreach (string example in new[] { "ClockTower", "Throne", "T_Courtyard", "NoSuchLevel" })
        {
            var explanation = SdkDiscovery.ExplainEntranceSource(example);
            Console.WriteLine($"  {example,-14} [{explanation.Status}] {explanation.Explanation}");
        }
        Console.WriteLine("  Known stock levels without a physical adapter are rejected with BF0029 and the specific reason from EntranceAdapters.UnsupportedReason.");
        Console.WriteLine("  Unknown ids (not in the stock catalog) are rejected with BF0023; pass --rejected for every known rejected stock id.");
        Console.WriteLine("  ConnectFrom(\"<stock level>\") without UsePhysicalEntrance stays a logical-only edge and accepts any known stock level id.");
        if (includeRejected)
        {
            Console.WriteLine();
            if (!StockCatalog.IsAvailable)
            {
                Console.WriteLine("Known rejected stock ids unavailable: " + StockCatalog.AvailabilityError);
                return;
            }
            var rejected = SdkDiscovery.KnownRejectedSources();
            Console.WriteLine($"Known stock ids without a physical adapter ({rejected.Count}):");
            foreach (var (id, reason) in rejected)
                Console.WriteLine($"  {id,-22} {reason}");
        }
    }

    private static void PrintMarkers()
    {
        var markers = SdkDiscovery.RoomMarkers;
        Console.WriteLine($"Supported room markers ({markers.Count}) — kept in sync with RoomRules validation:");
        foreach (var marker in markers)
        {
            Console.WriteLine($"  {marker.Type}");
            Console.WriteLine($"    purpose:      {marker.Purpose}");
            Console.WriteLine($"    restrictions: {marker.Restrictions}");
        }
        Console.WriteLine();
        Console.WriteLine("Any other marker type is rejected with BF2014 unless a registered feature adds validated marker support.");
    }

    private static void PrintTraps()
    {
        var traps = SdkDiscovery.Traps;
        Console.WriteLine($"Supported native trap/hazard types ({traps.Count}) — derived from HazardType and the hazards feature:");
        foreach (var trap in traps)
        {
            Console.WriteLine($"  {trap.Type,-16} marker: {trap.Marker}");
            Console.WriteLine($"    purpose:      {trap.Purpose}");
            Console.WriteLine($"    restrictions: {trap.Restrictions}");
        }
        Console.WriteLine();
        Console.WriteLine("Hazards are placed explicitly with AddHazard or procedurally with AddHazardRule; native behaviour is offline/structural only.");
    }

    private static void PrintFeatures()
    {
        var features = SdkDiscovery.RegisteredFeatures;
        Console.WriteLine($"Registered SDK features (BiomeFeatures.All): {features.Count}");
        if (features.Count == 0)
        {
            Console.WriteLine("  (none registered in this build)");
        }
        else
        {
            foreach (var feature in features)
                Console.WriteLine($"  {feature.Name,-24} {feature.TypeName}  [{FeatureKinds(feature)}]");
        }
    }

    private static string FeatureKinds(SdkFeatureInfo feature)
    {
        var kinds = new List<string>();
        if (feature.Validates) kinds.Add("validation");
        if (feature.EmitsArtifacts) kinds.Add("artifacts");
        return kinds.Count == 0 ? "no hooks" : string.Join(", ", kinds);
    }

    private static void PrintCapabilities()
    {
        var capabilities = SdkDiscovery.BuiltInCapabilities;
        Console.WriteLine($"Built-in SDK capabilities ({capabilities.Count}):");
        foreach (var capability in capabilities)
            Console.WriteLine($"  {capability.Name,-28} {capability.Description}");
    }

    private static void PrintInventory(bool includeRejected)
    {
        PrintFeatures();
        Console.WriteLine();
        PrintCapabilities();
        Console.WriteLine();
        Console.WriteLine("Room template tiles (cells):");
        foreach (var tile in SdkDiscovery.RoomTiles)
            Console.WriteLine($"  {tile.Symbol,-3} {tile.Name,-18} {tile.Description}");
        Console.WriteLine();
        PrintMarkers();
        Console.WriteLine();
        PrintTraps();
        Console.WriteLine();
        PrintEntrances(includeRejected);
    }

    private static int RunNew(string[] args)
    {
        string? parent = null, frameworkRoot = null, name = null;
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            string Next() => i + 1 < args.Length ? args[++i] : throw new CliException($"Option {arg} needs a value.", 2);
            switch (arg)
            {
                case "--help":
                case "-h":
                    Console.WriteLine("Usage: biome new <Name> [--output <parent-dir>] [--framework-root <dir>]");
                    return 0;
                case "--output":
                    parent = Next();
                    break;
                case "--framework-root":
                    frameworkRoot = Next();
                    break;
                default:
                    if (arg.StartsWith("--", StringComparison.Ordinal))
                        throw new CliException($"Unknown option '{arg}' for 'biome new'.", 2);
                    if (name is not null)
                        throw new CliException($"Unexpected argument '{arg}'; specify one project name.", 2);
                    name = arg;
                    break;
            }
        }
        if (name is null)
            throw new CliException("Project name is required. Example: biome new MyFirstBiome", 2);
        if (!ProjectScaffolder.IsValidProjectName(name, out string nameError))
            throw new CliException(nameError, 2);

        string parentDir = Path.GetFullPath(parent ?? Directory.GetCurrentDirectory());
        if (!Directory.Exists(parentDir))
            throw new CliException($"Output folder '{parentDir}' does not exist. Create it first or pass an existing --output folder.", 1);

        string? root = frameworkRoot is null ? FrameworkLocator.FindRoot() : Path.GetFullPath(frameworkRoot);
        if (root is null || !File.Exists(Path.Combine(root, "src", "BiomeFramework.Core", "BiomeFramework.Core.csproj")))
            throw new CliException(
                root is null
                    ? "Could not locate the Biome Framework source root. Pass --framework-root <dir> (the folder containing src/BiomeFramework.Core)."
                    : $"Biome Framework source was not found at '{root}' (expected src/BiomeFramework.Core/BiomeFramework.Core.csproj).", 1);

        string destination = Path.Combine(parentDir, name);
        var result = ProjectScaffolder.Create(destination, name, root);
        Console.WriteLine($"Created {result.Name} at {result.Destination}");
        Console.WriteLine($"  biome id: {result.BiomeId} ({result.DisplayName})");
        Console.WriteLine($"  project:  {result.ProjectPath}");
        Console.WriteLine("  files:    BiomeDefinition.cs, Program.cs, rooms/, assets/, data/enemy-catalog.json, build.ps1, biome.ps1, biome.cmd");
        Console.WriteLine($"  status:   {ProjectScaffolder.StatusBanner}");
        Console.WriteLine();
        Console.WriteLine("Next steps:");
        Console.WriteLine($"  cd \"{result.Destination}\"");
        Console.WriteLine("  .\\biome.ps1 validate                 # or: dotnet run -- validate");
        Console.WriteLine("  .\\biome.ps1 build --no-tools         # or: dotnet run -- build --no-tools");
        Console.WriteLine("  .\\biome.ps1 build --compile          # when DCCM_MDK_ROOT and the local MDK are ready");
        return 0;
    }

    private static int ForwardProjectCommand(string[] args)
    {
        string? projectDir = null;
        var forwarded = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg == "--project")
            {
                if (i + 1 >= args.Length) throw new CliException("Option --project needs a value.", 2);
                projectDir = args[++i];
                continue;
            }
            if (arg.StartsWith("--project=", StringComparison.Ordinal))
            {
                projectDir = arg["--project=".Length..];
                continue;
            }
            forwarded.Add(arg);
        }
        string root = Path.GetFullPath(projectDir ?? Directory.GetCurrentDirectory());
        if (!Directory.Exists(root))
            throw new CliException($"Project folder '{root}' does not exist.", 1);
        var config = BiomeProjectConfig.Load(root);
        string csproj = config.ProjectPath;
        if (!File.Exists(csproj))
            throw new CliException($"Project file '{config.Project}' named by biome.project.json was not found in '{root}'.", 1);

        return RunDotnet(root, [.. new[] { "run", "--project", csproj, "-c", "Release", "--no-launch-profile", "--" }, .. forwarded]);
    }

    private static int RunDotnet(string workingDirectory, string[] args)
    {
        var info = new ProcessStartInfo
        {
            FileName = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet",
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        info.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        info.Environment["DOTNET_NOLOGO"] = "1";
        info.Environment["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1";
        foreach (string arg in args) info.ArgumentList.Add(arg);
        Process? process;
        try { process = Process.Start(info); }
        catch (Exception ex) when (ex is Win32Exception or IOException)
        {
            throw new CliException($"Could not start 'dotnet' to run the biome project: {ex.Message}", 1);
        }
        if (process is null) throw new CliException("Could not start 'dotnet' to run the biome project.", 1);
        using (process)
        {
            var stdout = new Thread(() => Pump(process.StandardOutput, Console.Out));
            var stderr = new Thread(() => Pump(process.StandardError, Console.Error));
            stdout.Start();
            stderr.Start();
            process.WaitForExit();
            stdout.Join();
            stderr.Join();
            return process.ExitCode;
        }
    }

    private static void Pump(StreamReader reader, TextWriter writer)
    {
        try
        {
            string? line;
            while ((line = reader.ReadLine()) is not null) writer.WriteLine(line);
            writer.Flush();
        }
        catch (IOException)
        {
            // The parent output pipe may close while the child is finishing; its exit code still applies.
        }
    }
}

public static class FrameworkLocator
{
    public static string? FindRoot()
    {
        string? env = Environment.GetEnvironmentVariable("BIOME_FRAMEWORK_ROOT");
        if (!string.IsNullOrWhiteSpace(env) && IsRoot(env)) return Path.GetFullPath(env);
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            foreach (string candidate in Ancestors(start))
                if (IsRoot(candidate)) return Path.GetFullPath(candidate);
        return null;
    }

    private static bool IsRoot(string dir) => File.Exists(Path.Combine(dir, "src", "BiomeFramework.Core", "BiomeFramework.Core.csproj"));

    private static IEnumerable<string> Ancestors(string? start)
    {
        if (string.IsNullOrWhiteSpace(start)) yield break;
        DirectoryInfo? dir;
        try { dir = new DirectoryInfo(Path.GetFullPath(start)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { yield break; }
        while (dir is not null)
        {
            yield return dir.FullName;
            dir = dir.Parent;
        }
    }
}

public sealed record BiomeProjectConfig(
    string Schema,
    string Name,
    string BiomeId,
    string DisplayName,
    string Project,
    string Root,
    string ProjectPath)
{
    public const string SchemaName = "bf-biome-project/1";

    public static BiomeProjectConfig Load(string root)
    {
        string fullRoot = Path.GetFullPath(root);
        string path = Path.Combine(fullRoot, "biome.project.json");
        if (!File.Exists(path))
            throw new CliException(
                $"No biome.project.json found in '{fullRoot}'. Run inside a project created by 'biome new <Name>', " +
                "pass --project <dir>, or use 'biome new <Name>' to create one.", 1);
        string json;
        try { json = File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CliException($"Could not read '{path}': {ex.Message}", 1);
        }
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var obj = doc.RootElement;
            if (obj.ValueKind != JsonValueKind.Object) throw new CliException("biome.project.json must be a JSON object.", 1);
            string schema = RequiredString(obj, "schema");
            if (schema != SchemaName) throw new CliException($"biome.project.json schema must be '{SchemaName}' (got '{schema}').", 1);
            string name = RequiredString(obj, "name");
            string biomeId = RequiredString(obj, "biomeId");
            string displayName = RequiredString(obj, "displayName");
            string project = RequiredString(obj, "project");
            if (!PathRules.TryResolveFile(fullRoot, project, out string relative, out string fullProject, out string pathError))
                throw new CliException($"biome.project.json project path '{project}' is invalid: {pathError}.", 1);
            if (!relative.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                throw new CliException($"biome.project.json project '{relative}' must be a .csproj file.", 1);
            return new BiomeProjectConfig(schema, name, biomeId, displayName, relative, fullRoot, fullProject);
        }
        catch (JsonException ex)
        {
            string where = ex.LineNumber is { } line ? $" at line {line + 1}" : "";
            throw new CliException($"biome.project.json is not valid JSON{where}: {ex.Message}", 1);
        }
    }

    private static string RequiredString(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
            throw new CliException($"biome.project.json is missing required text field '{name}'.", 1);
        return value.GetString()!;
    }
}
