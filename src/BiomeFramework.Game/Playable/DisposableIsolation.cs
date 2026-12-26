using System.Collections;
using System.Security.Cryptography;
using System.Text.Json;
using ModCore.Modules;
using ModCore.Storage;

namespace BiomeFramework.Playable;

internal sealed class IsolationHost
{
    public required IReadOnlyDictionary<string, string?> Environment { get; init; }
    public required Func<string> CurrentDirectory { get; init; }
    public required string PlayableAssemblyPath { get; init; }
    public required string ProxyAssemblyPath { get; init; }
    public required Func<string, byte[]> ReadBytes { get; init; }
    public required Func<string, string> Sha256File { get; init; }
    public required Func<string, bool> FileExists { get; init; }
    public required Func<string, bool> DirectoryExists { get; init; }
    public required Func<string, bool> IsReparsePoint { get; init; }
    public required Func<string, string> GetFullPath { get; init; }
    public required Func<string> NativeSaveRoot { get; init; }
    public required Func<string> ManagedSaveRoot { get; init; }
    public required Func<int?> CurrentSlot { get; init; }
    public required Func<string> NativeSaveFileName { get; init; }
    public required Func<bool> CatalogReady { get; init; }
    public required Action<string, object?> Log { get; init; }
    public required Action<string, Exception> FailFast { get; init; }

    internal static IsolationHost CreateRuntime(Action<string, object?> log, Func<bool> catalogReady)
    {
        return new IsolationHost
        {
            Environment = DisposableIsolation.CaptureRuntimeEnvironment(),
            CurrentDirectory = () => System.Environment.CurrentDirectory,
            PlayableAssemblyPath = typeof(DisposableIsolation).Assembly.Location,
            ProxyAssemblyPath = typeof(dc.Main).Assembly.Location,
            ReadBytes = System.IO.File.ReadAllBytes,
            Sha256File = Sha256FileRuntime,
            FileExists = System.IO.File.Exists,
            DirectoryExists = System.IO.Directory.Exists,
            IsReparsePoint = IsReparsePointRuntime,
            GetFullPath = System.IO.Path.GetFullPath,
            NativeSaveRoot = () => dc.tool.File.Class.PATH?.ToString() ?? "",
            ManagedSaveRoot = () => FolderInfo.SaveRoot.FullPath ?? "",
            CurrentSlot = () => dc.Main.Class.ME.options.curSlot,
            NativeSaveFileName = () => dc.tool.Save.Class.fileName.Invoke(null)?.ToString() ?? "",
            CatalogReady = catalogReady,
            Log = log,
            FailFast = (message, ex) => System.Environment.FailFast(message, ex),
        };
    }

    private static string Sha256FileRuntime(string path)
    {
        using var stream = System.IO.File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static bool IsReparsePointRuntime(string path)
    {
        try { return (System.IO.File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }
}

internal sealed record IsolationGate(
    string FixtureRoot,
    string GameRoot,
    string SaveRoot,
    string DccmRoot,
    string FixtureManifestSha256,
    string ProxySha256)
{
    internal string Identity => FixtureRoot + "|" + FixtureManifestSha256 + "|" + ProxySha256;
}

internal sealed record IsolationHookContract(string Type, string Method, string DelegateName, string Signature);

/// <summary>
/// Framework-owned save/Cloud isolation for explicitly enabled disposable fixtures only.
/// It is disabled unless BIOME_FRAMEWORK_ISOLATE=1 and a pinned bf-m003-fixture/1 fixture is
/// verified. All Cloud denial hooks preserve Steam initialization/authentication.
/// </summary>
internal static class DisposableIsolation
{
    internal const string SchemaName = "bf-m003-fixture/1";
    internal const string ModuleName = "BiomeFramework.Playable.DisposableIsolation";
    internal const string EnableVariable = "BIOME_FRAMEWORK_ENABLE";
    internal const string IsolateVariable = "BIOME_FRAMEWORK_ISOLATE";
    internal const string FixtureRootVariable = "BIOME_FRAMEWORK_FIXTURE_ROOT";
    internal const string FixtureSha256Variable = "BIOME_FRAMEWORK_FIXTURE_SHA256";
    internal const string ProxySha256Variable = "BIOME_FRAMEWORK_PROXY_SHA256";
    internal const string TraceVariable = "BIOME_FRAMEWORK_TRACE";
    internal const string HlbootVariable = "DCCM_HLBOOT_PATH";
    internal const string ExtraModsVariable = "DCCM_EXTRA_MODS_PATHS";
    internal const string ExtraPluginsVariable = "DCCM_EXTRA_PLUGINS_PATHS";
    internal const string CoreLoadedVariable = "DCCM_CoreLoaded";
    internal const string CoreLoadedValue = "true";

    internal static readonly string[] RequiredRawHooks =
    [
        "steam.$Cloud.write",
        "steam.$Cloud.delete",
        "steam.$Cloud.read",
        "steam.$Cloud.exists",
        "steam.$Cloud.enable",
        "steam.$Cloud.isEnabled",
        "steam.$Cloud.isEnabledForApp",
        "tool.$File.getSteamCloudStatus",
        "tool.$File.transferLocalToCloud",
        "tool.$File.transferCloudToLocal",
        "tool.$File.makeBackupZip",
        "tool.$Save.save",
    ];

    internal static readonly string[] RequiredManagedHooks = ["dc.tool.Hook__Save.tryLoad"];

    internal static readonly IsolationHookContract[] HookContracts =
    [
        new("steam.$Cloud", "write", "OrigWrite", "bool(string,Bytes)->bool"),
        new("steam.$Cloud", "delete", "OrigNameBool", "bool(string)->bool"),
        new("steam.$Cloud", "read", "OrigRead", "Bytes(string)->Bytes"),
        new("steam.$Cloud", "exists", "OrigNameBool", "bool(string)->bool"),
        new("steam.$Cloud", "enable", "OrigEnable", "void(bool)->void"),
        new("steam.$Cloud", "isEnabled", "OrigBool", "bool()->bool"),
        new("steam.$Cloud", "isEnabledForApp", "OrigBool", "bool()->bool"),
        new("tool.$File", "getSteamCloudStatus", "OrigStatus", "bool?()->bool?"),
        new("tool.$File", "transferLocalToCloud", "OrigBool", "bool()->bool"),
        new("tool.$File", "transferCloudToLocal", "OrigBool", "bool()->bool"),
        new("tool.$File", "makeBackupZip", "OrigBackup", "void(bool,string)->void"),
        new("tool.$Save", "save", "OrigSave", "void(User,bool)->void"),
    ];

    // Raw hook delegates. Their shapes are the installed proxy orig_* signatures; the preflight
    // ABI verifier checks the compiled assembly against GameProxy.dll before a fixture is eligible.
    public delegate bool OrigBool();
    public delegate bool BoolHook(OrigBool orig);
    public delegate bool? OrigStatus();
    public delegate bool? StatusHook(OrigStatus orig);
    public delegate bool OrigWrite(dc.String name, dc.haxe.io.Bytes data);
    public delegate bool WriteHook(OrigWrite orig, dc.String name, dc.haxe.io.Bytes data);
    public delegate bool OrigNameBool(dc.String name);
    public delegate bool NameBoolHook(OrigNameBool orig, dc.String name);
    public delegate dc.haxe.io.Bytes OrigRead(dc.String name);
    public delegate dc.haxe.io.Bytes? ReadHook(OrigRead orig, dc.String name);
    public delegate void OrigEnable(bool enabled);
    public delegate void EnableHook(OrigEnable orig, bool enabled);
    public delegate void OrigBackup(bool useCloud, dc.String reason);
    public delegate void BackupHook(OrigBackup orig, bool useCloud, dc.String reason);
    public delegate void OrigSave(dc.User user, bool onlyGameData);
    public delegate void SaveHook(OrigSave orig, dc.User user, bool onlyGameData);

    private static readonly HashSet<string> AllowedDccmVariables = new(StringComparer.OrdinalIgnoreCase)
    {
        "DCCM_OverridePath_GAME_ROOT",
        "DCCM_OverridePath_SAVE_ROOT",
        "DCCM_OverridePath_CORE_MODS",
        "DCCM_OverridePath_CORE_LOGS",
        "DCCM_OverridePath_CORE_CONFIG",
        "DCCM_OverridePath_CORE_CACHE",
        "DCCM_OverridePath_CORE_DATA",
        HlbootVariable,
        ExtraModsVariable,
        ExtraPluginsVariable,
        CoreLoadedVariable,
    };

    private static readonly HashSet<string> AllowedFrameworkVariables = new(StringComparer.OrdinalIgnoreCase)
    {
        EnableVariable,
        IsolateVariable,
        FixtureRootVariable,
        FixtureSha256Variable,
        ProxySha256Variable,
        TraceVariable,
    };

    internal static DisposableIsolationSession? Active { get; set; }

    internal static bool ShouldAttempt(IReadOnlyDictionary<string, string?> environment)
    {
        var env = Normalize(environment);
        string? isolate = Get(env, IsolateVariable);
        if (string.IsNullOrEmpty(isolate) || isolate == "0")
        {
            // Partial isolation configuration (for example fixture paths without ISOLATE=1)
            // is rejected by Install rather than silently ignored.
            return !string.IsNullOrEmpty(Get(env, FixtureRootVariable)) ||
                   !string.IsNullOrEmpty(Get(env, FixtureSha256Variable)) ||
                   !string.IsNullOrEmpty(Get(env, ProxySha256Variable));
        }
        return true;
    }

    internal static DisposableIsolationSession? InstallIfRequested(IsolationHost host)
    {
        if (!ShouldAttempt(host.Environment)) return null;
        IsolationGate gate;
        try
        {
            gate = Validate(host);
        }
        catch (Exception ex)
        {
            LogSafe(host, "gate.rejected", new { error = ex.Message });
            host.FailFast("Disposable isolation gate rejected the launch: " + ex.Message, ex);
            throw new InvalidOperationException("Disposable isolation gate rejected the launch: " + ex.Message, ex);
        }

        if (Active is { } existing)
        {
            if (string.Equals(existing.Gate.Identity, gate.Identity, StringComparison.OrdinalIgnoreCase))
            {
                existing.Log("duplicate.ignored", new { fixture = gate.FixtureRoot });
                return existing;
            }
            var conflict = new InvalidOperationException("A different disposable isolation fixture is already active");
            LogSafe(host, "duplicate.conflict", new { fixture = gate.FixtureRoot });
            host.FailFast(conflict.Message, conflict);
            throw conflict;
        }

        var session = new DisposableIsolationSession(host, gate);
        try
        {
            session.Arm();
            Active = session;
            return session;
        }
        catch (Exception ex)
        {
            session.Rollback();
            session.Log("install.failed", new { error = ex.Message });
            host.FailFast("Disposable isolation hooks could not be installed: " + ex.Message, ex);
            throw new InvalidOperationException("Disposable isolation hooks could not be installed: " + ex.Message, ex);
        }
    }

    internal static Dictionary<string, string?> CaptureRuntimeEnvironment()
    {
        var environment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in System.Environment.GetEnvironmentVariables())
            environment[(string)entry.Key] = entry.Value?.ToString();
        return environment;
    }

    internal static bool ShouldAttemptRuntime() => ShouldAttempt(CaptureRuntimeEnvironment());

    internal static void ResetForTests()
    {
        try { Active?.Shutdown("test reset"); }
        catch { }
        Active = null;
    }

    private static IsolationGate Validate(IsolationHost host)
    {
        var env = Normalize(host.Environment);
        if (Get(env, IsolateVariable) != "1")
            throw new InvalidOperationException($"{IsolateVariable} must be exactly '1'");
        if (Get(env, EnableVariable) != "1")
            throw new InvalidOperationException($"{EnableVariable} must be exactly '1' when isolation is requested");
        // ModCore exports DCCM_CoreLoaded=true from its own Initialize before mods are loaded.
        // It is a loader marker, not a path/config override; accept only the exact host value.
        string? coreLoaded = Get(env, CoreLoadedVariable);
        if (coreLoaded is not null && !string.Equals(coreLoaded, CoreLoadedValue, StringComparison.Ordinal))
            throw new InvalidOperationException($"unexpected {CoreLoadedVariable} value in isolated launch");
        foreach (string key in env.Keys)
        {
            if (key.StartsWith("DCCM_", StringComparison.OrdinalIgnoreCase) && !AllowedDccmVariables.Contains(key))
                throw new InvalidOperationException($"unexpected DCCM variable in isolated launch: {key}");
            if (key.StartsWith("BTD_", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"unexpected research/expansion variable in isolated launch: {key}");
            if (key.StartsWith("BIOME_FRAMEWORK_", StringComparison.OrdinalIgnoreCase) && !AllowedFrameworkVariables.Contains(key))
                throw new InvalidOperationException($"unexpected framework variable in isolated launch: {key}");
        }

        string fixtureRoot = RequireAbsolute(host, env, FixtureRootVariable);
        string gameRoot = RequireAbsolute(host, env, "DCCM_OverridePath_GAME_ROOT");
        string saveRoot = RequireAbsolute(host, env, "DCCM_OverridePath_SAVE_ROOT");
        string modsRoot = RequireAbsolute(host, env, "DCCM_OverridePath_CORE_MODS");
        string logsRoot = RequireAbsolute(host, env, "DCCM_OverridePath_CORE_LOGS");
        string configRoot = RequireAbsolute(host, env, "DCCM_OverridePath_CORE_CONFIG");
        string cacheRoot = RequireAbsolute(host, env, "DCCM_OverridePath_CORE_CACHE");
        string dataRoot = RequireAbsolute(host, env, "DCCM_OverridePath_CORE_DATA");
        string hlbootPath = RequireAbsolute(host, env, HlbootVariable);
        string traceRoot = RequireAbsolute(host, env, TraceVariable);
        string dccmRoot = RequireAbsolute(host, env, "DCCM_OverridePath_CORE_MODS");
        dccmRoot = ParentOf(host, dccmRoot, "DCCM_OverridePath_CORE_MODS");

        RequireDir(host, fixtureRoot, "fixture root");
        RequireDir(host, gameRoot, "fixture GameRoot");
        RequireDir(host, saveRoot, "fixture save root");
        RequireDir(host, dccmRoot, "fixture DCCM root");
        RequireDir(host, modsRoot, "fixture mods");
        RequireDir(host, logsRoot, "fixture logs");
        RequireDir(host, configRoot, "fixture config");
        RequireDir(host, cacheRoot, "fixture cache");
        RequireDir(host, dataRoot, "fixture data");
        RequireDir(host, traceRoot, "fixture trace directory");

        ExpectPath(host, gameRoot, Path.Combine(fixtureRoot, "GameRoot"), "GameRoot");
        ExpectPath(host, saveRoot, Path.Combine(gameRoot, "save"), "save root");
        ExpectPath(host, modsRoot, Path.Combine(dccmRoot, "mods"), "CORE_MODS");
        ExpectPath(host, logsRoot, Path.Combine(dccmRoot, "logs"), "CORE_LOGS");
        ExpectPath(host, configRoot, Path.Combine(dccmRoot, "config"), "CORE_CONFIG");
        ExpectPath(host, cacheRoot, Path.Combine(dccmRoot, "cache"), "CORE_CACHE");
        ExpectPath(host, dataRoot, Path.Combine(dccmRoot, "data"), "CORE_DATA");
        ExpectPath(host, hlbootPath, Path.Combine(cacheRoot, "hlboot.dat"), "DCCM_HLBOOT_PATH");
        ExpectPath(host, dccmRoot, Path.Combine(fixtureRoot, "dccm"), "fixture DCCM root");
        if (!IsStrictlyUnder(host, fixtureRoot, traceRoot))
            throw new InvalidOperationException("BIOME_FRAMEWORK_TRACE escapes the fixture");
        if (Get(env, ExtraModsVariable) != ";" || Get(env, ExtraPluginsVariable) != ";")
            throw new InvalidOperationException("DCCM extra mod/plugin paths must both be exactly ';'");

        string cwd = Canonical(host, host.CurrentDirectory(), "current directory");
        ExpectPath(host, cwd, gameRoot, "working directory");
        string fixtureManifestPath = Path.Combine(fixtureRoot, "fixture.json");
        RequireFile(host, fixtureManifestPath, "fixture.json");
        byte[] manifestBytes = host.ReadBytes(fixtureManifestPath);
        if (manifestBytes.Length == 0 || manifestBytes.Length > 4 * 1024 * 1024)
            throw new InvalidOperationException("fixture.json size is invalid");
        string manifestSha = Sha256(manifestBytes);
        string expectedManifestSha = RequireSha256(env, FixtureSha256Variable);
        if (!string.Equals(manifestSha, expectedManifestSha, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("fixture.json SHA-256 differs from the clean environment pin");

        using var doc = JsonDocument.Parse(manifestBytes);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            RequiredString(root, "schema") != SchemaName ||
            RequiredBool(root, "stagedOnly") != true ||
            RequiredBool(root, "launched") != false)
            throw new InvalidOperationException("fixture.json is not an unlaunched staged-only bf-m003-fixture/1 manifest");
        string destination = Canonical(host, RequiredString(root, "destination"), "fixture destination");
        ExpectPath(host, destination, fixtureRoot, "fixture destination");

        var fixtureIsolation = RequiredObject(root, "isolation");
        var saveIsolation = RequiredObject(fixtureIsolation, "saveIsolation");
        if (RequiredBool(saveIsolation, "required") != true ||
            RequiredString(saveIsolation, "module") != ModuleName)
            throw new InvalidOperationException("fixture isolation.saveIsolation contract is missing");
        ExpectPath(host, Canonical(host, RequiredString(saveIsolation, "gameRoot"), "isolation gameRoot"), gameRoot, "isolation gameRoot");
        ExpectPath(host, Canonical(host, RequiredString(saveIsolation, "saveRoot"), "isolation saveRoot"), saveRoot, "isolation saveRoot");
        var rawHooks = RequiredStringArray(saveIsolation, "requiredRawHooks");
        if (!rawHooks.SequenceEqual(RequiredRawHooks, StringComparer.Ordinal))
            throw new InvalidOperationException("fixture raw hook contract differs from this framework build");
        var managedHooks = RequiredStringArray(saveIsolation, "requiredManagedHooks");
        if (!managedHooks.SequenceEqual(RequiredManagedHooks, StringComparer.Ordinal))
            throw new InvalidOperationException("fixture managed hook contract differs from this framework build");

        // Verify the pinned hlboot cache copy and the loaded Playable/proxy identities.
        string? hlbootHash = FindCacheEntry(fixtureIsolation, "dccm/cache/hlboot.dat");
        if (hlbootHash is null || !string.Equals(host.Sha256File(hlbootPath), hlbootHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("fixture hlboot cache copy does not match fixture.json");

        string playablePath = Canonical(host, host.PlayableAssemblyPath, "Playable assembly path");
        RequireFile(host, playablePath, "Playable assembly");
        if (!IsStrictlyUnder(host, fixtureRoot, playablePath))
            throw new InvalidOperationException("Playable assembly is outside the fixture");
        string relativePlayable = RelativeForward(host, fixtureRoot, playablePath);
        string? playableHash = FindPayloadHash(root, relativePlayable);
        if (playableHash is null || !string.Equals(host.Sha256File(playablePath), playableHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("loaded Playable assembly does not match the fixture payload pin");

        string proxyPath = Canonical(host, host.ProxyAssemblyPath, "proxy assembly path");
        RequireFile(host, proxyPath, "proxy assembly");
        if (!IsStrictlyUnder(host, fixtureRoot, proxyPath))
            throw new InvalidOperationException("loaded proxy assembly is outside the fixture");
        string expectedProxy = RequireSha256(env, ProxySha256Variable);
        if (!string.Equals(host.Sha256File(proxyPath), expectedProxy, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("loaded proxy assembly does not match BIOME_FRAMEWORK_PROXY_SHA256");

        // Check every fixture directory/path for links after all path checks.
        foreach (string dir in new[] { fixtureRoot, gameRoot, saveRoot, dccmRoot, modsRoot, logsRoot, configRoot, cacheRoot, dataRoot, traceRoot })
            RequireNoLinks(host, dir, "fixture path");
        RequireNoLinks(host, fixtureManifestPath, "fixture.json");
        RequireNoLinks(host, playablePath, "Playable assembly");
        RequireNoLinks(host, proxyPath, "proxy assembly");
        RequireNoLinks(host, hlbootPath, "hlboot cache copy");

        return new IsolationGate(fixtureRoot, gameRoot, saveRoot, dccmRoot, manifestSha, expectedProxy);
    }

    private static Dictionary<string, string?> Normalize(IReadOnlyDictionary<string, string?> environment)
    {
        var env = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in environment) env[key] = value;
        return env;
    }

    private static string? Get(Dictionary<string, string?> env, string key) =>
        env.TryGetValue(key, out string? value) ? value : null;

    private static string RequiredString(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(value.GetString()))
            throw new InvalidOperationException($"fixture.json missing string '{name}'");
        return value.GetString()!;
    }

    private static bool RequiredBool(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var value) || value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidOperationException($"fixture.json missing boolean '{name}'");
        return value.GetBoolean();
    }

    private static JsonElement RequiredObject(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException($"fixture.json missing object '{name}'");
        return value;
    }

    private static string[] RequiredStringArray(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException($"fixture.json missing array '{name}'");
        var items = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String) throw new InvalidOperationException($"fixture.json array '{name}' is invalid");
            items.Add(item.GetString()!);
        }
        return [.. items];
    }

    private static string? FindPayloadHash(JsonElement root, string relativePath)
    {
        if (!root.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Array) return null;
        foreach (var entry in payload.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("path", out var path) || path.ValueKind != JsonValueKind.String)
                continue;
            if (!string.Equals(path.GetString(), relativePath, StringComparison.OrdinalIgnoreCase)) continue;
            if (entry.TryGetProperty("sha256", out var sha) && sha.ValueKind == JsonValueKind.String) return sha.GetString();
        }
        return null;
    }

    private static string? FindCacheEntry(JsonElement fixtureIsolation, string relativePath)
    {
        if (!fixtureIsolation.TryGetProperty("cache", out var cache) || cache.ValueKind != JsonValueKind.Array) return null;
        foreach (var entry in cache.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("path", out var path) || path.ValueKind != JsonValueKind.String)
                continue;
            if (!string.Equals(path.GetString(), relativePath, StringComparison.OrdinalIgnoreCase)) continue;
            if (entry.TryGetProperty("sha256", out var sha) && sha.ValueKind == JsonValueKind.String) return sha.GetString();
        }
        return null;
    }

    private static string RequireSha256(Dictionary<string, string?> env, string variable)
    {
        string value = Get(env, variable) ?? "";
        if (value.Length != 64 || !value.All(c => Uri.IsHexDigit(c)))
            throw new InvalidOperationException($"{variable} must be a 64-character hex SHA-256");
        return value.ToLowerInvariant();
    }

    private static string RequireAbsolute(IsolationHost host, Dictionary<string, string?> env, string variable)
    {
        string raw = Get(env, variable) ?? "";
        if (string.IsNullOrWhiteSpace(raw)) throw new InvalidOperationException($"missing environment variable {variable}");
        return Canonical(host, raw, variable);
    }

    private static string Canonical(IsolationHost host, string raw, string label)
    {
        if (string.IsNullOrWhiteSpace(raw)) throw new InvalidOperationException($"{label} is empty");
        if (!Path.IsPathFullyQualified(raw) || Uri.TryCreate(raw, UriKind.Absolute, out var uri) && uri.IsFile && raw.StartsWith("\\\\?\\"))
            throw new InvalidOperationException($"{label} must be a normal fully qualified path");
        string full = host.GetFullPath(raw).TrimEnd('\\', '/');
        string normalizedRaw = raw.Replace('/', '\\').TrimEnd('\\');
        if (!string.Equals(full.Replace('/', '\\'), normalizedRaw, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"{label} is not canonical (relative or traversal segments are refused)");
        return full;
    }

    private static string ParentOf(IsolationHost host, string path, string label)
    {
        string? parent = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(parent)) throw new InvalidOperationException($"{label} has no parent directory");
        return Canonical(host, parent, label + " parent");
    }

    private static void ExpectPath(IsolationHost host, string actual, string expected, string label)
    {
        if (!string.Equals(Canonical(host, actual, label), Canonical(host, expected, label), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"{label} path does not match the fixture layout");
    }

    private static bool IsStrictlyUnder(IsolationHost host, string root, string path)
    {
        string r = Canonical(host, root, "root");
        string p = Canonical(host, path, "path");
        return p.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static string RelativeForward(IsolationHost host, string root, string path) =>
        Path.GetRelativePath(Canonical(host, root, "root"), Canonical(host, path, "path")).Replace('\\', '/');

    private static void RequireFile(IsolationHost host, string path, string label)
    {
        if (!host.FileExists(path)) throw new InvalidOperationException($"{label} is missing: {path}");
    }

    private static void RequireDir(IsolationHost host, string path, string label)
    {
        if (!host.DirectoryExists(path)) throw new InvalidOperationException($"{label} is missing: {path}");
    }

    private static void RequireNoLinks(IsolationHost host, string path, string label)
    {
        string current = host.GetFullPath(path).TrimEnd('\\', '/');
        while (!string.IsNullOrEmpty(current))
        {
            if (host.IsReparsePoint(current)) throw new InvalidOperationException($"{label} traverses a symlink or junction: {current}");
            string? parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase)) break;
            current = parent;
        }
    }

    private static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static void LogSafe(IsolationHost host, string kind, object data)
    {
        try { host.Log(kind, data); } catch { }
    }
}

internal sealed class DisposableIsolationSession
{
    private readonly IsolationHost host;
    private readonly List<HashlinkHooks.HookHandle> handles = [];
    private readonly HashSet<string> writtenThisProcess = new(StringComparer.OrdinalIgnoreCase);
    private dc.tool.Hook__Save.hook_tryLoad? tryLoadHandler;
    private bool subscribed;
    private bool ready;
    private bool shutDown;

    internal IsolationGate Gate { get; }
    internal bool Ready => ready;

    internal DisposableIsolationSession(IsolationHost host, IsolationGate gate)
    {
        this.host = host;
        Gate = gate;
    }

    internal void Arm()
    {
        var bindings = new (IsolationHookContract Contract, Delegate Callback)[]
        {
            (DisposableIsolation.HookContracts[0], (DisposableIsolation.WriteHook)CloudWrite),
            (DisposableIsolation.HookContracts[1], (DisposableIsolation.NameBoolHook)CloudDelete),
            (DisposableIsolation.HookContracts[2], (DisposableIsolation.ReadHook)CloudRead),
            (DisposableIsolation.HookContracts[3], (DisposableIsolation.NameBoolHook)CloudExists),
            (DisposableIsolation.HookContracts[4], (DisposableIsolation.EnableHook)CloudEnable),
            (DisposableIsolation.HookContracts[5], (DisposableIsolation.BoolHook)CloudIsEnabled),
            (DisposableIsolation.HookContracts[6], (DisposableIsolation.BoolHook)CloudIsEnabledForApp),
            (DisposableIsolation.HookContracts[7], (DisposableIsolation.StatusHook)FileGetSteamCloudStatus),
            (DisposableIsolation.HookContracts[8], (DisposableIsolation.BoolHook)FileTransferLocalToCloud),
            (DisposableIsolation.HookContracts[9], (DisposableIsolation.BoolHook)FileTransferCloudToLocal),
            (DisposableIsolation.HookContracts[10], (DisposableIsolation.BackupHook)FileMakeBackupZip),
            (DisposableIsolation.HookContracts[11], (DisposableIsolation.SaveHook)SaveLocal),
        };
        if (bindings.Length != DisposableIsolation.RequiredRawHooks.Length || bindings.Length != DisposableIsolation.HookContracts.Length)
            throw new InvalidOperationException("isolation hook contract table is inconsistent");
        foreach (var (contract, callback) in bindings)
        {
            HashlinkHooks.HookHandle? handle = HashlinkHooks.Instance.CreateHook(contract.Type, contract.Method, callback, false);
            if (handle is null) throw new InvalidOperationException($"hook registration returned null for {contract.Type}.{contract.Method}");
            handles.Add(handle);
        }
        if (handles.Count != DisposableIsolation.RequiredRawHooks.Length)
            throw new InvalidOperationException("isolation raw hook count mismatch");
        foreach (var handle in handles) handle.Enable();
        tryLoadHandler = TryLoadLocal;
        dc.tool.Hook__Save.tryLoad += tryLoadHandler;
        subscribed = true;
        ready = true;
        Log("armed", new
        {
            root = Gate.FixtureRoot,
            saveRoot = Gate.SaveRoot,
            rawHooks = handles.Count,
            managedHooks = 1,
            schema = DisposableIsolation.SchemaName,
            contract = DisposableIsolation.RequiredRawHooks.Concat(DisposableIsolation.RequiredManagedHooks).ToArray(),
        });
    }

    internal void Rollback()
    {
        ready = false;
        try
        {
            if (subscribed && tryLoadHandler is not null)
            {
                dc.tool.Hook__Save.tryLoad -= tryLoadHandler;
                subscribed = false;
            }
        }
        catch { }
        for (int i = handles.Count - 1; i >= 0; i--)
        {
            try { handles[i].Disable(); } catch { }
        }
        handles.Clear();
        tryLoadHandler = null;
    }

    internal void Shutdown(string reason)
    {
        if (shutDown) return;
        shutDown = true;
        ready = false;
        var failures = new List<string>();
        if (subscribed && tryLoadHandler is not null)
        {
            try { dc.tool.Hook__Save.tryLoad -= tryLoadHandler; subscribed = false; }
            catch (Exception ex) { failures.Add("managed:" + ex.GetType().Name); }
        }
        for (int i = handles.Count - 1; i >= 0; i--)
        {
            try { handles[i].Disable(); }
            catch (Exception ex) { failures.Add("raw:" + ex.GetType().Name); }
        }
        handles.Clear();
        tryLoadHandler = null;
        Log("shutdown", new { reason, rawFailures = failures.Count, failures });
        if (ReferenceEquals(DisposableIsolation.Active, this)) DisposableIsolation.Active = null;
    }

    internal void Log(string kind, object data)
    {
        try { host.Log(kind, data); } catch { }
    }

    private void FailClosed(string stage, Exception ex)
    {
        Log(stage + ".failure", new { stage, type = ex.GetType().Name, error = ex.Message });
        host.FailFast($"Disposable isolation failure at {stage}: {ex.Message}", ex);
        throw new InvalidOperationException($"Disposable isolation failure at {stage}: {ex.Message}", ex);
    }

    private string SafeName(dc.String? name)
    {
        try { return name?.ToString() ?? "<null>"; } catch { return "<unprintable>"; }
    }

    private static string SafeReason(dc.String? reason)
    {
        try { return reason?.ToString() ?? "<null>"; } catch { return "<unprintable>"; }
    }

    private bool DenyCloud(string operation, dc.String? name)
    {
        try
        {
            Log("cloud." + operation + ".denied", new { name = SafeName(name) });
            return false;
        }
        catch (Exception ex)
        {
            FailClosed("deny_cloud_" + operation, ex);
            return false;
        }
    }

    private bool CloudWrite(DisposableIsolation.OrigWrite orig, dc.String name, dc.haxe.io.Bytes data)
    {
        _ = orig; _ = data;
        return DenyCloud("write", name);
    }

    private bool CloudDelete(DisposableIsolation.OrigNameBool orig, dc.String name)
    {
        _ = orig;
        return DenyCloud("delete", name);
    }

    private dc.haxe.io.Bytes? CloudRead(DisposableIsolation.OrigRead orig, dc.String name)
    {
        _ = orig;
        DenyCloud("read", name);
        return null;
    }

    private bool CloudExists(DisposableIsolation.OrigNameBool orig, dc.String name)
    {
        _ = orig;
        return DenyCloud("exists", name);
    }

    private void CloudEnable(DisposableIsolation.OrigEnable orig, bool enabled)
    {
        _ = orig;
        try { Log("cloud.enable.suppressed", new { requested = enabled }); }
        catch (Exception ex) { FailClosed("cloud_enable", ex); }
    }

    private bool CloudIsEnabled(DisposableIsolation.OrigBool orig)
    {
        _ = orig;
        return false;
    }

    private bool CloudIsEnabledForApp(DisposableIsolation.OrigBool orig)
    {
        _ = orig;
        return false;
    }

    private bool? FileGetSteamCloudStatus(DisposableIsolation.OrigStatus orig)
    {
        _ = orig;
        return false;
    }

    private bool FileTransferLocalToCloud(DisposableIsolation.OrigBool orig)
    {
        _ = orig;
        try { Log("file.transfer.local_to_cloud.denied", new { }); } catch { }
        return false;
    }

    private bool FileTransferCloudToLocal(DisposableIsolation.OrigBool orig)
    {
        _ = orig;
        try { Log("file.transfer.cloud_to_local.denied", new { }); } catch { }
        return false;
    }

    private void FileMakeBackupZip(DisposableIsolation.OrigBackup orig, bool useCloud, dc.String reason)
    {
        try
        {
            Log("file.backup.forced_local", new { requestedCloud = useCloud, reason = SafeReason(reason) });
            orig(false, reason);
        }
        catch (Exception ex)
        {
            Log("file.backup.error", new { type = ex.GetType().Name, error = ex.Message });
            throw;
        }
    }

    private void SaveLocal(DisposableIsolation.OrigSave orig, dc.User user, bool onlyGameData)
    {
        string path;
        try
        {
            ValidateActiveContext();
            path = NativeSavePath();
        }
        catch (Exception ex)
        {
            FailClosed("save.pre", ex);
            return;
        }
        orig(user, onlyGameData);
        try
        {
            if (!host.FileExists(path)) throw new InvalidOperationException("native save did not produce local bytes in the fixture save root");
            RequirePathInsideSaveRoot(path);
            writtenThisProcess.Add(path);
            Log("save.local", new { path, sha256 = host.Sha256File(path), onlyGameData });
        }
        catch (Exception ex)
        {
            FailClosed("save.post", ex);
        }
    }

    private dc.User TryLoadLocal(dc.tool.Hook__Save.orig_tryLoad orig)
    {
        try
        {
            ValidateActiveContext();
            string path = NativeSavePath();
            if (host.FileExists(path))
            {
                RequirePathInsideSaveRoot(path);
                if (!writtenThisProcess.Contains(path))
                    throw new InvalidDataException("pre-existing native save was not written by this process");
            }
            Log("save.admitted", new { path, exists = host.FileExists(path) });
        }
        catch (Exception ex)
        {
            FailClosed("save.load", ex);
            throw;
        }
        return orig();
    }

    private void ValidateActiveContext()
    {
        if (!ready || shutDown) throw new InvalidOperationException("isolation session is not active");
        if (!host.CatalogReady()) throw new InvalidOperationException("save/load context precedes final catalog publication");
        string cwd = CanonicalPath(host.CurrentDirectory(), "current directory");
        if (!string.Equals(cwd, Gate.GameRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("working directory escaped the fixture GameRoot");
        string native = ResolveRuntimePath(host.NativeSaveRoot(), "native save root");
        string managed = ResolveRuntimePath(host.ManagedSaveRoot(), "managed save root");
        if (!string.Equals(native, Gate.SaveRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("native File.PATH escaped the fixture save root");
        if (!string.Equals(managed, Gate.SaveRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("managed FolderInfo.SaveRoot escaped the fixture save root");
        if (host.CurrentSlot() is not 0)
            throw new InvalidOperationException("only disposable save slot 0 is admitted");
        RequireNoReparse(host, Gate.SaveRoot, "fixture save root");
        RequireNoReparse(host, Gate.GameRoot, "fixture GameRoot");
        RequireNoReparse(host, Gate.FixtureRoot, "fixture root");
    }

    private string NativeSavePath()
    {
        string name = host.NativeSaveFileName();
        if (string.IsNullOrWhiteSpace(name) || name == "." || name == ".." ||
            name.IndexOfAny(['\\', '/', ':']) >= 0 || !string.Equals(Path.GetFileName(name), name, StringComparison.Ordinal))
            throw new InvalidDataException($"native save filename is invalid: '{name}'");
        string combined = host.GetFullPath(Path.Combine(Gate.SaveRoot, name));
        RequirePathInsideSaveRoot(combined);
        return combined;
    }

    private void RequirePathInsideSaveRoot(string path)
    {
        string full = host.GetFullPath(path).TrimEnd('\\', '/');
        string root = CanonicalPath(Gate.SaveRoot, "fixture save root");
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("native save path escaped the fixture save root");
        RequireNoReparse(host, full, "native save path");
    }

    private static string CanonicalPath(string raw, string label)
    {
        if (string.IsNullOrWhiteSpace(raw) || !Path.IsPathFullyQualified(raw))
            throw new InvalidOperationException($"{label} is not an absolute path");
        return Path.GetFullPath(raw).TrimEnd('\\', '/');
    }

    private string ResolveRuntimePath(string raw, string label)
    {
        if (string.IsNullOrWhiteSpace(raw)) throw new InvalidOperationException($"{label} is empty");
        string full = host.GetFullPath(raw).TrimEnd('\\', '/');
        string expected = CanonicalPath(Gate.SaveRoot, "fixture save root");
        if (!string.Equals(full, expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"{label} is '{full}', expected '{expected}'");
        return full;
    }

    private static void RequireNoReparse(IsolationHost host, string path, string label)
    {
        string current = host.GetFullPath(path).TrimEnd('\\', '/');
        while (!string.IsNullOrEmpty(current))
        {
            if (host.IsReparsePoint(current)) throw new InvalidOperationException($"{label} traverses a symlink or junction: {current}");
            string? parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase)) break;
            current = parent;
        }
    }
}
