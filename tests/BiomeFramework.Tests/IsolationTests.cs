using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BiomeFramework.Playable;
using ModCore.Modules;

namespace BiomeFramework.Tests;

public sealed class IsolationAbortException(string message, Exception inner) : Exception(message, inner);

internal sealed class IsolationFixture : IDisposable
{
    public string Root { get; }
    public string GameRoot { get; }
    public string SaveRoot { get; }
    public string DccmRoot { get; }
    public string PlayablePath { get; }
    public string ProxyPath { get; }
    public string HlbootPath { get; }
    public string ManifestPath { get; }
    public Dictionary<string, string?> Env { get; }
    public List<(string Kind, object? Data)> Logs { get; } = [];
    public List<(string Message, Exception Ex)> Failures { get; } = [];
    public string CurrentDirectoryValue { get; set; }
    public string NativeSaveRootValue { get; set; }
    public string ManagedSaveRootValue { get; set; }
    public string NativeSaveFileNameValue { get; set; } = "user_0.dat";
    public int? CurrentSlotValue { get; set; } = 0;
    public bool CatalogReadyValue { get; set; } = true;
    public Func<string, bool>? ReparsePredicate { get; set; }
    public bool FailFastThrows { get; set; } = true;
    public bool LogThrows { get; set; }
    public string Schema { get; set; } = DisposableIsolation.SchemaName;

    public IsolationFixture(bool writeValidManifest = true)
    {
        Root = Path.Combine(Path.GetTempPath(), "bf-iso-" + Guid.NewGuid().ToString("N"));
        GameRoot = Path.Combine(Root, "GameRoot");
        SaveRoot = Path.Combine(GameRoot, "save");
        DccmRoot = Path.Combine(Root, "dccm");
        PlayablePath = Path.Combine(DccmRoot, "mods", "BF_TestPlayable", "BF_TestPlayable.dll");
        ProxyPath = Path.Combine(DccmRoot, "cache", "GameProxy.dll");
        HlbootPath = Path.Combine(DccmRoot, "cache", "hlboot.dat");
        ManifestPath = Path.Combine(Root, "fixture.json");
        foreach (string dir in new[]
        {
            GameRoot, SaveRoot, Path.Combine(GameRoot, "logs"),
            DccmRoot, Path.Combine(DccmRoot, "mods"), Path.Combine(DccmRoot, "logs"),
            Path.Combine(DccmRoot, "config"), Path.Combine(DccmRoot, "cache"),
            Path.Combine(DccmRoot, "data"), Path.Combine(DccmRoot, "temp"),
            Path.GetDirectoryName(PlayablePath)!,
        }) Directory.CreateDirectory(dir);
        File.WriteAllBytes(PlayablePath, Encoding.UTF8.GetBytes("test-playable-assembly-v1"));
        File.WriteAllBytes(ProxyPath, Encoding.UTF8.GetBytes("test-proxy-assembly-v1"));
        File.WriteAllBytes(HlbootPath, Encoding.UTF8.GetBytes("test-hlboot-v1"));
        CurrentDirectoryValue = GameRoot;
        NativeSaveRootValue = SaveRoot;
        ManagedSaveRootValue = SaveRoot;
        Env = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (writeValidManifest) WriteManifest();
        BuildEnvironment();
    }

    public void WriteManifest(string? schema = null, string? destination = null, bool stagedOnly = true, bool launched = false, string[]? rawHooks = null, string[]? managedHooks = null, string? module = null, bool required = true)
    {
        string dllHash = Hash(PlayablePath);
        string hlbootHash = Hash(HlbootPath);
        string relative = Path.GetRelativePath(Root, PlayablePath).Replace('\\', '/');
        var doc = new Dictionary<string, object?>
        {
            ["schema"] = schema ?? Schema,
            ["stagedOnly"] = stagedOnly,
            ["launched"] = launched,
            ["destination"] = destination ?? Root,
            ["isolation"] = new Dictionary<string, object?>
            {
                ["cache"] = new object[]
                {
                    new Dictionary<string, object?> { ["path"] = "dccm/cache/hlboot.dat", ["sha256"] = hlbootHash, ["bytes"] = new FileInfo(HlbootPath).Length },
                },
                ["saveIsolation"] = new Dictionary<string, object?>
                {
                    ["required"] = required,
                    ["module"] = module ?? DisposableIsolation.ModuleName,
                    ["gameRoot"] = GameRoot,
                    ["saveRoot"] = SaveRoot,
                    ["requiredRawHooks"] = rawHooks ?? DisposableIsolation.RequiredRawHooks,
                    ["requiredManagedHooks"] = managedHooks ?? DisposableIsolation.RequiredManagedHooks,
                },
            },
            ["payload"] = new object[]
            {
                new Dictionary<string, object?> { ["path"] = relative, ["sha256"] = dllHash, ["bytes"] = new FileInfo(PlayablePath).Length },
            },
        };
        File.WriteAllText(ManifestPath, JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true }) + "\n", new UTF8Encoding(false));
        if (Env.Count > 0) BuildEnvironment();
    }

    public void BuildEnvironment()
    {
        Env["BIOME_FRAMEWORK_ENABLE"] = "1";
        Env["BIOME_FRAMEWORK_ISOLATE"] = "1";
        Env["BIOME_FRAMEWORK_FIXTURE_ROOT"] = Root;
        Env["BIOME_FRAMEWORK_FIXTURE_SHA256"] = Hash(ManifestPath);
        Env["BIOME_FRAMEWORK_PROXY_SHA256"] = Hash(ProxyPath);
        Env["BIOME_FRAMEWORK_TRACE"] = Path.Combine(GameRoot, "logs");
        Env["DCCM_OverridePath_GAME_ROOT"] = GameRoot;
        Env["DCCM_OverridePath_SAVE_ROOT"] = SaveRoot;
        Env["DCCM_OverridePath_CORE_MODS"] = Path.Combine(DccmRoot, "mods");
        Env["DCCM_OverridePath_CORE_LOGS"] = Path.Combine(DccmRoot, "logs");
        Env["DCCM_OverridePath_CORE_CONFIG"] = Path.Combine(DccmRoot, "config");
        Env["DCCM_OverridePath_CORE_CACHE"] = Path.Combine(DccmRoot, "cache");
        Env["DCCM_OverridePath_CORE_DATA"] = Path.Combine(DccmRoot, "data");
        Env["DCCM_HLBOOT_PATH"] = HlbootPath;
        Env["DCCM_EXTRA_MODS_PATHS"] = ";";
        Env["DCCM_EXTRA_PLUGINS_PATHS"] = ";";
    }

    public IsolationHost Host => new()
    {
        Environment = Env,
        CurrentDirectory = () => CurrentDirectoryValue,
        PlayableAssemblyPath = PlayablePath,
        ProxyAssemblyPath = ProxyPath,
        ReadBytes = File.ReadAllBytes,
        Sha256File = Hash,
        FileExists = File.Exists,
        DirectoryExists = Directory.Exists,
        IsReparsePoint = p => (ReparsePredicate?.Invoke(p) ?? false) || ActualReparse(p),
        GetFullPath = p => Path.IsPathFullyQualified(p) ? Path.GetFullPath(p) : Path.GetFullPath(p, CurrentDirectoryValue),
        NativeSaveRoot = () => NativeSaveRootValue,
        ManagedSaveRoot = () => ManagedSaveRootValue,
        CurrentSlot = () => CurrentSlotValue,
        NativeSaveFileName = () => NativeSaveFileNameValue,
        CatalogReady = () => CatalogReadyValue,
        Log = (kind, data) =>
        {
            if (LogThrows) throw new IOException("log unavailable");
            Logs.Add((kind, data));
        },
        FailFast = (message, ex) =>
        {
            Failures.Add((message, ex));
            if (FailFastThrows) throw new IsolationAbortException(message, ex);
        },
    };

    private static bool ActualReparse(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch { return false; }
    }

    public static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    public static string HashBytes(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public void Dispose()
    {
        DisposableIsolation.ResetForTests();
        HashlinkHooks.Instance.Reset();
        dc.tool.Hook__Save.tryLoad = null;
        try { Directory.Delete(Root, true); } catch { }
    }
}

public static class IsolationTests
{
    private static void Reset()
    {
        DisposableIsolation.ResetForTests();
        HashlinkHooks.Instance.Reset();
        dc.tool.Hook__Save.tryLoad = null;
    }

    private static DisposableIsolationSession Install(IsolationFixture f)
    {
        Reset();
        var session = DisposableIsolation.InstallIfRequested(f.Host);
        Check.True(session is not null, "expected isolation session");
        return session!;
    }

    private static T Hook<T>(string type, string method) where T : Delegate
    {
        var h = HashlinkHooks.Instance.Find(type, method) ?? throw new AssertionException($"missing hook {type}.{method}");
        Check.True(h.Enabled, $"{type}.{method} should be enabled");
        return (T)h.Hook;
    }

    private static void ExpectAbort(IsolationFixture f, Action action, string logKind)
    {
        int before = f.Failures.Count;
        Check.Throws<IsolationAbortException>(action);
        Check.Equal(before + 1, f.Failures.Count, "exactly one fail-closed decision");
        Check.True(f.Logs.Any(l => l.Kind == logKind), $"expected log {logKind}; got {string.Join(", ", f.Logs.Select(l => l.Kind))}");
    }

    public static void Register(TestRunner runner)
    {
        runner.Case("isolation: contract metadata and delegate ABI shapes", () =>
        {
            Check.Equal(12, DisposableIsolation.RequiredRawHooks.Length, "12 raw hooks");
            Check.Equal(12, DisposableIsolation.HookContracts.Length, "12 contracts");
            Check.Equal(12, DisposableIsolation.HookContracts.Select(c => c.Type + "." + c.Method).Distinct().Count(), "unique contracts");
            Check.SequenceEqual(DisposableIsolation.RequiredRawHooks, DisposableIsolation.HookContracts.Select(c => c.Type + "." + c.Method));
            Check.SequenceEqual(["dc.tool.Hook__Save.tryLoad"], DisposableIsolation.RequiredManagedHooks);
            var contracts = new (Type DelegateType, Type[] Parameters, Type Return)[]
            {
                (typeof(DisposableIsolation.OrigWrite), [typeof(dc.String), typeof(dc.haxe.io.Bytes)], typeof(bool)),
                (typeof(DisposableIsolation.OrigNameBool), [typeof(dc.String)], typeof(bool)),
                (typeof(DisposableIsolation.OrigRead), [typeof(dc.String)], typeof(dc.haxe.io.Bytes)),
                (typeof(DisposableIsolation.OrigEnable), [typeof(bool)], typeof(void)),
                (typeof(DisposableIsolation.OrigBool), [], typeof(bool)),
                (typeof(DisposableIsolation.OrigStatus), [], typeof(bool?)),
                (typeof(DisposableIsolation.OrigBackup), [typeof(bool), typeof(dc.String)], typeof(void)),
                (typeof(DisposableIsolation.OrigSave), [typeof(dc.User), typeof(bool)], typeof(void)),
            };
            foreach (var (delegateType, parameters, returnType) in contracts)
            {
                var invoke = delegateType.GetMethod("Invoke")!;
                Check.Equal(returnType, invoke.ReturnType, delegateType.Name + " return");
                Check.SequenceEqual(parameters, invoke.GetParameters().Select(p => p.ParameterType), delegateType.Name + " parameters");
            }
            Check.True(typeof(DisposableIsolation.WriteHook).GetMethod("Invoke")!.GetParameters()[0].ParameterType == typeof(DisposableIsolation.OrigWrite), "WriteHook orig");
            Check.True(typeof(DisposableIsolation.BackupHook).GetMethod("Invoke")!.GetParameters()[0].ParameterType == typeof(DisposableIsolation.OrigBackup), "BackupHook orig");
            Check.True(typeof(DisposableIsolation.SaveHook).GetMethod("Invoke")!.GetParameters()[0].ParameterType == typeof(DisposableIsolation.OrigSave), "SaveHook orig");
            Check.Equal(8, DisposableIsolation.HookContracts.Select(c => c.DelegateName).Distinct().Count(), "unique orig delegate shapes");
        });

        runner.Case("isolation: disabled/ordinary environment installs nothing", () =>
        {
            using var f = new IsolationFixture();
            Reset();
            f.Env.Remove("BIOME_FRAMEWORK_ISOLATE");
            f.Env.Remove("BIOME_FRAMEWORK_FIXTURE_ROOT");
            f.Env.Remove("BIOME_FRAMEWORK_FIXTURE_SHA256");
            f.Env.Remove("BIOME_FRAMEWORK_PROXY_SHA256");
            Check.False(DisposableIsolation.ShouldAttempt(f.Env), "ordinary environment must not attempt isolation");
            Check.True(DisposableIsolation.InstallIfRequested(f.Host) is null, "no session in ordinary mode");
            Check.Equal(0, HashlinkHooks.Instance.Hooks.Count, "ordinary mode must not register hooks");
            Check.True(dc.tool.Hook__Save.tryLoad is null, "ordinary mode must not hook tryLoad");
            f.Env["BIOME_FRAMEWORK_ISOLATE"] = "0";
            Check.False(DisposableIsolation.ShouldAttempt(f.Env), "explicit 0 is disabled");
            Check.True(DisposableIsolation.InstallIfRequested(f.Host) is null, "0 yields no session");
            Check.Equal(0, HashlinkHooks.Instance.Hooks.Count, "0 registers no hooks");
        });

        runner.Case("isolation: verified fixture arms all hooks in deterministic order and cleans up", () =>
        {
            using var f = new IsolationFixture();
            f.Env["DCCM_CoreLoaded"] = "true"; // ModCore host marker observed in the first native launch
            var session = Install(f);
            Check.True(session.Ready, "session ready");
            Check.Equal(12, HashlinkHooks.Instance.Hooks.Count, "raw hooks");
            Check.Equal(12, HashlinkHooks.Instance.Hooks.Count(h => h.Enabled), "raw hooks enabled");
            Check.Equal(12, HashlinkHooks.Instance.Hooks.Count(h => h.EnableCalls == 1), "each hook enabled once");
            Check.SequenceEqual(DisposableIsolation.RequiredRawHooks, HashlinkHooks.Instance.EnabledOrder, "enable order");
            Check.SequenceEqual(DisposableIsolation.RequiredRawHooks, HashlinkHooks.Instance.Hooks.Select(h => h.Type + "." + h.Method), "registration order");
            Check.True(dc.tool.Hook__Save.tryLoad is not null, "managed tryLoad subscribed");
            Check.True(f.Logs.Any(l => l.Kind == "armed"), "armed log");
            Check.Equal(Path.Combine(f.Root, "GameRoot", "save"), session.Gate.SaveRoot, "save root pin");
            Check.True(ReferenceEquals(session, DisposableIsolation.Active), "active session published");

            session.Shutdown("test");
            Check.False(session.Ready, "not ready after shutdown");
            Check.Equal(12, HashlinkHooks.Instance.Hooks.Count(h => !h.Enabled), "all raw hooks disabled");
            Check.True(dc.tool.Hook__Save.tryLoad is null, "managed hook removed");
            Check.True(DisposableIsolation.Active is null, "active cleared");
            Check.Equal(1, f.Logs.Count(l => l.Kind == "shutdown"), "shutdown logged once");
            session.Shutdown("again");
            Check.Equal(1, f.Logs.Count(l => l.Kind == "shutdown"), "shutdown idempotent");
        });

        runner.Case("isolation: all Cloud payload/status/transfer operations are denied without calling orig", () =>
        {
            using var f = new IsolationFixture();
            var session = Install(f);
            var write = Hook<DisposableIsolation.WriteHook>("steam.$Cloud", "write");
            var delete = Hook<DisposableIsolation.NameBoolHook>("steam.$Cloud", "delete");
            var read = Hook<DisposableIsolation.ReadHook>("steam.$Cloud", "read");
            var exists = Hook<DisposableIsolation.NameBoolHook>("steam.$Cloud", "exists");
            var enable = Hook<DisposableIsolation.EnableHook>("steam.$Cloud", "enable");
            var isEnabled = Hook<DisposableIsolation.BoolHook>("steam.$Cloud", "isEnabled");
            var isEnabledApp = Hook<DisposableIsolation.BoolHook>("steam.$Cloud", "isEnabledForApp");
            var status = Hook<DisposableIsolation.StatusHook>("tool.$File", "getSteamCloudStatus");
            var toCloud = Hook<DisposableIsolation.BoolHook>("tool.$File", "transferLocalToCloud");
            var toLocal = Hook<DisposableIsolation.BoolHook>("tool.$File", "transferCloudToLocal");
            int origCalls = 0;
            DisposableIsolation.OrigWrite ow = (n, b) => { origCalls++; return true; };
            DisposableIsolation.OrigNameBool onb = n => { origCalls++; return true; };
            DisposableIsolation.OrigRead or = n => { origCalls++; return new dc.haxe.io.Bytes("cloud"); };
            DisposableIsolation.OrigEnable oe = e => { origCalls++; };
            DisposableIsolation.OrigBool ob = () => { origCalls++; return true; };
            DisposableIsolation.OrigStatus os = () => { origCalls++; return true; };

            var name = new dc.String("user_0.dat");
            var bytes = new dc.haxe.io.Bytes("payload");
            Check.False(write(ow, name, bytes), "Cloud write denied");
            Check.False(delete(onb, name), "Cloud delete denied");
            Check.True(read(or, name) is null, "Cloud read returns null");
            Check.False(exists(onb, name), "Cloud exists denied");
            enable(oe, true);
            Check.False(isEnabled(ob), "Cloud isEnabled false");
            Check.False(isEnabledApp(ob), "Cloud isEnabledForApp false");
            Check.Equal<bool?>(false, status(os), "File cloud status false");
            Check.False(toCloud(ob), "File transferLocalToCloud denied");
            Check.False(toLocal(ob), "File transferCloudToLocal denied");
            Check.Equal(0, origCalls, "no original Cloud operation invoked");
            foreach (string kind in new[]
            {
                "cloud.write.denied", "cloud.delete.denied", "cloud.read.denied", "cloud.exists.denied",
                "cloud.enable.suppressed", "file.transfer.local_to_cloud.denied", "file.transfer.cloud_to_local.denied",
            }) Check.True(f.Logs.Any(l => l.Kind == kind), "missing log " + kind);
            session.Shutdown("done");
        });

        runner.Case("isolation: backup creation is forced local and original errors are not swallowed", () =>
        {
            using var f = new IsolationFixture();
            var session = Install(f);
            var backup = Hook<DisposableIsolation.BackupHook>("tool.$File", "makeBackupZip");
            bool? seenCloud = null;
            string? seenReason = null;
            DisposableIsolation.OrigBackup orig = (cloud, reason) => { seenCloud = cloud; seenReason = reason?.ToString(); };
            backup(orig, true, new dc.String("daily"));
            Check.Equal<bool?>(false, seenCloud, "original called with useCloud=false");
            Check.Equal("daily", seenReason, "reason preserved");
            Check.True(f.Logs.Any(l => l.Kind == "file.backup.forced_local"), "local backup logged");

            bool origRan = false;
            DisposableIsolation.OrigBackup throwing = (cloud, reason) => { origRan = true; throw new IOException("disk full"); };
            Check.Throws<IOException>(() => backup(throwing, true, new dc.String("x")), "disk full");
            Check.True(origRan, "original exception propagated");
            Check.True(f.Logs.Any(l => l.Kind == "file.backup.error"), "exception logged");
            Check.Equal(0, f.Failures.Count, "native backup exception was not misreported as isolation failure");
            session.Shutdown("done");
        });

        runner.Case("isolation: fixture-local save writes are accepted without touching escaped targets", () =>
        {
            using var f = new IsolationFixture();
            string escaped = Path.Combine(Path.GetTempPath(), "bf-iso-escape-" + Guid.NewGuid().ToString("N") + ".dat");
            try
            {
                // relative native root must resolve under verified CWD to the fixture save root.
                f.NativeSaveRootValue = "save";
                f.ManagedSaveRootValue = f.SaveRoot;
                var session = Install(f);
                var save = Hook<DisposableIsolation.SaveHook>("tool.$Save", "save");
                int origCalls = 0;
                DisposableIsolation.OrigSave orig = (user, only) =>
                {
                    origCalls++;
                    string target = Path.Combine(f.SaveRoot, "user_0.dat");
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.WriteAllBytes(target, [1, 2, 3, 4]);
                };
                save(orig, new dc.User(), false);
                Check.Equal(1, origCalls, "original save called once");
                Check.True(File.Exists(Path.Combine(f.SaveRoot, "user_0.dat")), "save exists in fixture");
                Check.False(File.Exists(escaped), "no escaped write");
                Check.True(f.Logs.Any(l => l.Kind == "save.local" && ((dynamic)l.Data!).path == Path.Combine(f.SaveRoot, "user_0.dat")), "local save log");
                Check.Equal(0, f.Failures.Count, "no fail-closed event");
                session.Shutdown("done");
            }
            finally
            {
                try { File.Delete(escaped); } catch { }
            }
        });

        runner.Case("isolation: save/load paths, roots, slots and pre-existing files fail closed", () =>
        {
            using var f = new IsolationFixture();
            var session = Install(f);
            var save = Hook<DisposableIsolation.SaveHook>("tool.$Save", "save");
            var handler = dc.tool.Hook__Save.tryLoad ?? throw new AssertionException("missing tryLoad handler");
            string native = Path.Combine(f.SaveRoot, "user_0.dat");
            int origCalls = 0;
            DisposableIsolation.OrigSave writeOrig = (u, b) =>
            {
                origCalls++;
                File.WriteAllBytes(native, [1, 2, 3, 4]);
            };
            dc.tool.Hook__Save.orig_tryLoad loadOrig = () => { origCalls++; return new dc.User(); };

            // nonzero slot
            f.CurrentSlotValue = 1;
            ExpectAbort(f, () => save(writeOrig, new dc.User(), false), "save.pre.failure");
            Check.Equal(0, origCalls, "no save orig on slot 1");
            f.CurrentSlotValue = 0;

            // native save root escape
            f.NativeSaveRootValue = Path.Combine(Path.GetTempPath(), "production-save");
            ExpectAbort(f, () => save(writeOrig, new dc.User(), false), "save.pre.failure");
            Check.Equal(0, origCalls, "no save orig on native root escape");
            f.NativeSaveRootValue = f.SaveRoot;

            // managed save root escape
            f.ManagedSaveRootValue = Path.Combine(Path.GetTempPath(), "production-save");
            ExpectAbort(f, () => save(writeOrig, new dc.User(), false), "save.pre.failure");
            Check.Equal(0, origCalls, "no save orig on managed root escape");
            f.ManagedSaveRootValue = f.SaveRoot;

            // cwd escape
            f.CurrentDirectoryValue = Path.GetTempPath();
            ExpectAbort(f, () => save(writeOrig, new dc.User(), false), "save.pre.failure");
            Check.Equal(0, origCalls, "no save orig on CWD escape");
            f.CurrentDirectoryValue = f.GameRoot;

            // filename traversal
            f.NativeSaveFileNameValue = "..\\escaped.dat";
            ExpectAbort(f, () => save(writeOrig, new dc.User(), false), "save.pre.failure");
            Check.Equal(0, origCalls, "no save orig on traversal filename");
            f.NativeSaveFileNameValue = "user_0.dat";

            // pre-existing old save is refused before orig
            File.WriteAllBytes(native, [9, 9]);
            File.SetLastWriteTimeUtc(native, DateTime.UtcNow.AddHours(-1));
            ExpectAbort(f, () => handler(loadOrig), "save.load.failure");
            Check.Equal(0, origCalls, "pre-existing old save not loaded");

            // A new timestamp does not launder a save this process did not write.
            File.SetLastWriteTimeUtc(native, DateTime.UtcNow.AddMinutes(1));
            ExpectAbort(f, () => handler(loadOrig), "save.load.failure");
            Check.Equal(0, origCalls, "new-timestamp pre-existing save not loaded");

            // Save/load is refused until the final projected catalog is published.
            f.CatalogReadyValue = false;
            ExpectAbort(f, () => save(writeOrig, new dc.User(), false), "save.pre.failure");
            ExpectAbort(f, () => handler(loadOrig), "save.load.failure");
            Check.Equal(0, origCalls, "no save/load orig before final catalog");
            f.CatalogReadyValue = true;

            // A save written by this process may be loaded back.
            save(writeOrig, new dc.User(), false);
            Check.Equal(1, origCalls, "genuine save called orig once");
            var user = handler(loadOrig);
            Check.True(user is not null, "load result returned");
            Check.Equal(2, origCalls, "load orig called after process save");
            Check.True(f.Logs.Any(l => l.Kind == "save.admitted"), "load admitted logged");

            // missing file on fresh slot is admitted
            File.Delete(native);
            handler(loadOrig);
            Check.Equal(3, origCalls, "missing-slot load orig called");
            Check.Equal(9, f.Failures.Count, "nine injected fail-closed cases were recorded");
            session.Shutdown("done");
        });

        runner.Case("isolation: hook-create, null-handle and enable failures roll back and fail closed", () =>
        {
            using (var f = new IsolationFixture())
            {
                Reset();
                HashlinkHooks.Instance.FailCreateAt = 5;
                ExpectAbort(f, () => DisposableIsolation.InstallIfRequested(f.Host), "install.failed");
                Check.Equal(5, HashlinkHooks.Instance.Hooks.Count, "five hooks created before failure");
                Check.Equal(5, HashlinkHooks.Instance.Hooks.Count(h => h.DisableCalls == 1), "created hooks disabled during rollback");
                Check.Equal(0, HashlinkHooks.Instance.Hooks.Count(h => h.Enabled), "no hook left enabled");
                Check.True(dc.tool.Hook__Save.tryLoad is null, "managed hook not subscribed");
                Check.True(DisposableIsolation.Active is null, "no active session");
            }
            using (var f = new IsolationFixture())
            {
                Reset();
                HashlinkHooks.Instance.NullCreateAt = 2;
                ExpectAbort(f, () => DisposableIsolation.InstallIfRequested(f.Host), "install.failed");
                Check.Equal(2, HashlinkHooks.Instance.Hooks.Count, "null handle stopped registration");
                Check.Equal(2, HashlinkHooks.Instance.Hooks.Count(h => h.DisableCalls == 1), "created hooks disabled");
                Check.True(DisposableIsolation.Active is null, "no active session");
            }
            using (var f = new IsolationFixture())
            {
                Reset();
                HashlinkHooks.Instance.FailEnableAt = 3;
                ExpectAbort(f, () => DisposableIsolation.InstallIfRequested(f.Host), "install.failed");
                Check.Equal(12, HashlinkHooks.Instance.Hooks.Count, "all hooks created before enable failure");
                Check.Equal(0, HashlinkHooks.Instance.Hooks.Count(h => h.Enabled), "all hooks disabled after rollback");
                Check.True(dc.tool.Hook__Save.tryLoad is null, "managed hook not subscribed");
                Check.True(DisposableIsolation.Active is null, "no active session");
            }
        });

        runner.Case("isolation: duplicate initialization is idempotent; conflicting fixture is refused", () =>
        {
            using var f1 = new IsolationFixture();
            var first = Install(f1);
            var second = DisposableIsolation.InstallIfRequested(f1.Host);
            Check.True(ReferenceEquals(first, second), "same session returned");
            Check.Equal(12, HashlinkHooks.Instance.Hooks.Count, "no duplicate hook registration");
            Check.True(f1.Logs.Any(l => l.Kind == "duplicate.ignored"), "duplicate noted");
            Check.Equal(0, f1.Failures.Count, "duplicate same fixture not fatal");

            using var f2 = new IsolationFixture();
            ExpectAbort(f2, () => DisposableIsolation.InstallIfRequested(f2.Host), "duplicate.conflict");
            Check.True(ReferenceEquals(first, DisposableIsolation.Active), "original session remains active");
            Check.Equal(12, HashlinkHooks.Instance.Hooks.Count, "no second hook set");
            first.Shutdown("done");
        });

        runner.Case("isolation: invalid schema/tamper/pins and environment injection are refused", () =>
        {
            void GateFail(Action<IsolationFixture> mutate)
            {
                using var f = new IsolationFixture();
                mutate(f);
                Reset();
                ExpectAbort(f, () => DisposableIsolation.InstallIfRequested(f.Host), "gate.rejected");
                Check.Equal(0, HashlinkHooks.Instance.Hooks.Count, "gate failure installs no hooks");
                Check.True(dc.tool.Hook__Save.tryLoad is null, "no managed hook on gate failure");
            }

            GateFail(f => f.Env["BIOME_FRAMEWORK_ISOLATE"] = "true");
            GateFail(f => f.Env["BIOME_FRAMEWORK_ISOLATE"] = "0");
            GateFail(f => f.Env.Remove("BIOME_FRAMEWORK_ENABLE"));
            GateFail(f => f.Env["BIOME_FRAMEWORK_FIXTURE_SHA256"] = new string('0', 64));
            GateFail(f => f.Env["BIOME_FRAMEWORK_PROXY_SHA256"] = new string('0', 64));
            GateFail(f => f.Env["DCCM_MDK_ROOT"] = @"C:\Program Files (x86)\Steam\steamapps\common\Dead Cells\coremod\core\mdk");
            GateFail(f => f.Env["DCCM_MDK_BIN_ROOT"] = @"C:\x");
            GateFail(f => f.Env["BTD_M139_ENABLED"] = "1");
            GateFail(f => f.Env["BIOME_FRAMEWORK_EXTRA"] = "1");
            GateFail(f => f.Env["DCCM_OverridePath_CORE_PLUGINS"] = @"C:\production\plugins");
            GateFail(f => f.Env["DCCM_EXTRA_MODS_PATHS"] = @"C:\production\mods");
            GateFail(f => f.Env["DCCM_EXTRA_PLUGINS_PATHS"] = "x");
            GateFail(f => f.Env["DCCM_CoreLoaded"] = "false");
            GateFail(f => f.Env["DCCM_CoreLoaded"] = "1");
            GateFail(f => f.Env["DCCM_CoreLoaded"] = "");
            GateFail(f => f.Env["BIOME_FRAMEWORK_TRACE"] = Path.Combine(Path.GetTempPath(), "outside-trace"));
            GateFail(f => f.WriteManifest(schema: "bf-m002-fixture/1"));
            GateFail(f => f.WriteManifest(stagedOnly: false));
            GateFail(f => f.WriteManifest(launched: true));
            GateFail(f => f.WriteManifest(destination: Path.GetTempPath()));
            GateFail(f => f.WriteManifest(module: "SomethingElse"));
            GateFail(f => f.WriteManifest(required: false));
            GateFail(f => f.WriteManifest(rawHooks: DisposableIsolation.RequiredRawHooks[..^1]));
            GateFail(f => f.WriteManifest(managedHooks: []));
            GateFail(f => File.WriteAllBytes(f.PlayablePath, Encoding.UTF8.GetBytes("tampered-playable")));
            GateFail(f => File.WriteAllBytes(f.HlbootPath, Encoding.UTF8.GetBytes("tampered-hlboot")));
            GateFail(f => f.Env["BIOME_FRAMEWORK_ISOLATE"] = "0"); // partial fixture env remains -> refused
            GateFail(f => f.Env.Remove("BIOME_FRAMEWORK_ISOLATE"));
        });

        runner.Case("isolation: path traversal and linked roots are refused", () =>
        {
            using (var f = new IsolationFixture())
            {
                f.Env["DCCM_OverridePath_SAVE_ROOT"] = f.SaveRoot + "\\..\\..\\escaped";
                Reset();
                ExpectAbort(f, () => DisposableIsolation.InstallIfRequested(f.Host), "gate.rejected");
                Check.Equal(0, HashlinkHooks.Instance.Hooks.Count, "no hooks on traversal");
            }
            using (var f = new IsolationFixture())
            {
                f.Env["BIOME_FRAMEWORK_FIXTURE_ROOT"] = f.Root + "\\GameRoot\\..";
                Reset();
                ExpectAbort(f, () => DisposableIsolation.InstallIfRequested(f.Host), "gate.rejected");
                Check.Equal(0, HashlinkHooks.Instance.Hooks.Count, "no hooks on non-canonical root");
            }
            using (var f = new IsolationFixture())
            {
                f.ReparsePredicate = p => string.Equals(Path.GetFullPath(p), Path.GetFullPath(f.SaveRoot), StringComparison.OrdinalIgnoreCase);
                Reset();
                ExpectAbort(f, () => DisposableIsolation.InstallIfRequested(f.Host), "gate.rejected");
                Check.Equal(0, HashlinkHooks.Instance.Hooks.Count, "no hooks on linked save root");
            }
            using (var f = new IsolationFixture())
            {
                f.ReparsePredicate = p => string.Equals(Path.GetFullPath(p), Path.GetFullPath(f.PlayablePath), StringComparison.OrdinalIgnoreCase);
                Reset();
                ExpectAbort(f, () => DisposableIsolation.InstallIfRequested(f.Host), "gate.rejected");
                Check.Equal(0, HashlinkHooks.Instance.Hooks.Count, "no hooks on linked assembly");
            }
            using (var f = new IsolationFixture())
            {
                // Actual NTFS junction for the trace directory if the host allows it; otherwise use
                // the injected reparse predicate through the same implementation path.
                string link = Path.Combine(f.Root, "junction-logs");
                string target = Path.Combine(f.GameRoot, "logs");
                bool junction = false;
                try
                {
                    var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
                    { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true });
                    p!.WaitForExit(10000);
                    junction = p.ExitCode == 0 && Directory.Exists(link);
                }
                catch { }
                if (junction) f.Env["BIOME_FRAMEWORK_TRACE"] = link;
                else f.ReparsePredicate = p => string.Equals(Path.GetFullPath(p), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase);
                Reset();
                ExpectAbort(f, () => DisposableIsolation.InstallIfRequested(f.Host), "gate.rejected");
                Check.Equal(0, HashlinkHooks.Instance.Hooks.Count, "no hooks on linked/junction path");
                if (junction) { try { Directory.Delete(link); } catch { } }
            }
        });

        runner.Case("isolation: shutdown and unexpected native exceptions fail safely", () =>
        {
            using var f = new IsolationFixture();
            var session = Install(f);
            var save = Hook<DisposableIsolation.SaveHook>("tool.$Save", "save");
            var write = Hook<DisposableIsolation.WriteHook>("steam.$Cloud", "write");
            var handler = dc.tool.Hook__Save.tryLoad!;
            int origCalls = 0;
            DisposableIsolation.OrigSave okOrig = (u, b) => { origCalls++; };
            DisposableIsolation.OrigWrite ow = (n, b) => { origCalls++; return true; };
            dc.tool.Hook__Save.orig_tryLoad loadOrig = () => { origCalls++; return new dc.User(); };

            // native save exception propagates without fail-fast and without cloud fallback
            DisposableIsolation.OrigSave throwingSave = (u, b) => { origCalls++; throw new InvalidOperationException("native save failed"); };
            Check.Throws<InvalidOperationException>(() => save(throwingSave, new dc.User(), false), "native save failed");
            Check.Equal(0, f.Failures.Count, "native save error is not reclassified");

            // logging failure must not open Cloud
            f.LogThrows = true;
            Check.False(write(ow, new dc.String("user_0.dat"), new dc.haxe.io.Bytes("x")), "Cloud stays denied when logging fails");
            f.LogThrows = false;

            // after shutdown hooks are disabled and stale callbacks remain fail-closed
            session.Shutdown("exit");
            Check.Throws<IsolationAbortException>(() => handler(loadOrig));
            Check.Throws<IsolationAbortException>(() => save(okOrig, new dc.User(), false));
            Check.Equal(0, f.Failures.Count - 2, "shutdown failures recorded as fail-closed");
            Check.True(f.Logs.Any(l => l.Kind == "shutdown"), "shutdown logged");
        });

        runner.Case("isolation: fixture manifest contract lists exactly the preflight/raw hook set", () =>
        {
            using var f = new IsolationFixture();
            using var doc = JsonDocument.Parse(File.ReadAllText(f.ManifestPath));
            var iso = doc.RootElement.GetProperty("isolation").GetProperty("saveIsolation");
            Check.Equal(DisposableIsolation.SchemaName, doc.RootElement.GetProperty("schema").GetString());
            Check.SequenceEqual(DisposableIsolation.RequiredRawHooks, iso.GetProperty("requiredRawHooks").EnumerateArray().Select(e => e.GetString()!));
            Check.SequenceEqual(DisposableIsolation.RequiredManagedHooks, iso.GetProperty("requiredManagedHooks").EnumerateArray().Select(e => e.GetString()!));
            var session = Install(f);
            Check.True(session.Ready, "valid fixture arms");
            session.Shutdown("done");
        });
    }
}
