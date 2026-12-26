using System.Diagnostics;
using System.Text.Json;
using BiomeFramework.Building;
using ExampleBiome;

namespace BiomeFramework.Tests;

public static class StagingTests
{
    private static void Write(string root, string relative, string text)
    {
        string full = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private static void WriteBytes(string root, string relative, byte[] bytes)
    {
        string full = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, bytes);
    }

    private static string FakeBuild(string root)
    {
        Write(root, "game/biome.json", "{\"level\":\"BF_StageDemo\",\"passage\":\"T_BF_StageDemo\"}\n");
        Write(root, "mods/playable/modinfo.json", "{\"name\":\"BF_StageDemoPlayable\",\"version\":\"0.2.0\",\"type\":\"mod\",\"dccmversion\":\"35.13.8\"}\n");
        Write(root, "mods/environment/modinfo.json", "{\"name\":\"BF_StageDemoEnv\",\"version\":\"0.2.0\",\"type\":\"mod\",\"dccmversion\":\"35.13.8\"}\n");
        WriteBytes(root, "mods/playable/BF_StageDemoPlayable.dll", [1, 2, 3]);
        WriteBytes(root, "mods/environment/BF_StageDemoEnv.dll", [4, 5, 6]);
        WriteBytes(root, "mods/environment/biome_environment.pak", [7, 8, 9]);
        WriteBytes(root, "mods/content/biome_rooms.pak", [10, 11, 12]);
        return root;
    }

    public static void Register(TestRunner runner)
    {
        runner.Case("staging: compiled build stages three mod folders and generates a DCCM res content descriptor", () =>
        {
            using var temp = new TempDir();
            string build = FakeBuild(Path.Combine(temp.Path, "build"));
            string mods = Path.Combine(temp.Path, "fresh disposable", "dccm", "mods");

            var staged = BiomeStager.Stage(build, mods);

            string playable = Path.Combine(mods, "BF_StageDemoPlayable");
            string environment = Path.Combine(mods, "BF_StageDemoEnv");
            string content = Path.Combine(mods, "BF_StageDemoContent");
            Check.Equal(Path.GetFullPath(playable), staged.PlayableDirectory, "playable folder");
            Check.Equal(Path.GetFullPath(environment), staged.EnvironmentDirectory, "environment folder");
            Check.Equal(Path.GetFullPath(content), staged.ContentDirectory, "content folder");
            foreach (string file in new[]
                     {
                         "BF_StageDemoPlayable/modinfo.json", "BF_StageDemoPlayable/BF_StageDemoPlayable.dll",
                         "BF_StageDemoEnv/modinfo.json", "BF_StageDemoEnv/BF_StageDemoEnv.dll", "BF_StageDemoEnv/biome_environment.pak",
                         "BF_StageDemoContent/biome_rooms.pak", "BF_StageDemoContent/modinfo.json",
                     })
                Check.True(File.Exists(Path.Combine(mods, file.Replace('/', Path.DirectorySeparatorChar))), "staged file " + file);
            Check.SequenceEqual(new byte[] { 10, 11, 12 }, File.ReadAllBytes(staged.ContentPakPath), "content pak bytes preserved");
            Check.Equal(7, staged.Files.Count, "staged file count");

            using var document = JsonDocument.Parse(File.ReadAllText(staged.ContentModInfoPath));
            var root = document.RootElement;
            Check.Equal("BF_StageDemoContent", root.GetProperty("name").GetString(), "content mod name");
            Check.Equal("0.2.0", root.GetProperty("version").GetString(), "content mod version");
            Check.Equal("res", root.GetProperty("type").GetString(), "DCCM side-resource type");
            Check.Equal("35.13.8", root.GetProperty("dccmversion").GetString(), "DCCM version");
            Check.Equal(0, root.GetProperty("dependencies").GetArrayLength(), "content has no dependencies");
            var paks = root.GetProperty("paks");
            Check.Equal(1, paks.GetArrayLength(), "single content pak");
            string pakPath = paks[0].GetString()!;
            Check.True(Path.IsPathRooted(pakPath), "DCCM pak path is absolute");
            Check.Equal(Path.GetFullPath(Path.Combine(content, "biome_rooms.pak")), pakPath, "pak path points at installed staged pak");
            Check.True(File.Exists(pakPath), "descriptor pak exists");
            Check.False(pakPath.StartsWith(build, StringComparison.OrdinalIgnoreCase), "descriptor does not leak the build directory");
            Check.True(staged.Files.All(f => f.StartsWith(Path.GetFullPath(mods) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)), "staged files stay under mods root");
        });

        runner.Case("staging: re-staging into another mods root rewrites only that root's absolute content path", () =>
        {
            using var temp = new TempDir();
            string build = FakeBuild(Path.Combine(temp.Path, "build"));
            string modsA = Path.Combine(temp.Path, "copyA", "mods");
            string modsB = Path.Combine(temp.Path, "copyB", "mods");
            var first = BiomeStager.Stage(build, modsA);
            var second = BiomeStager.Stage(build, modsB);
            Check.True(first.ContentModInfoPath != second.ContentModInfoPath, "descriptors live in each mods root");
            string firstText = File.ReadAllText(first.ContentModInfoPath);
            string secondText = File.ReadAllText(second.ContentModInfoPath);
            Check.Contains(firstText, Path.GetFullPath(Path.Combine(modsA, "BF_StageDemoContent", "biome_rooms.pak")).Replace("\\", "\\\\"), "first descriptor path");
            Check.Contains(secondText, Path.GetFullPath(Path.Combine(modsB, "BF_StageDemoContent", "biome_rooms.pak")).Replace("\\", "\\\\"), "second descriptor path");
            Check.NotContains(firstText, modsB, "second staging did not rewrite first descriptor");
        });

        runner.Case("staging: missing compiled artifacts fail with actionable errors and no descriptor", () =>
        {
            using var temp = new TempDir();
            string build = FakeBuild(Path.Combine(temp.Path, "build"));
            File.Delete(Path.Combine(build, "mods", "content", "biome_rooms.pak"));
            string mods = Path.Combine(temp.Path, "mods");
            var error = Check.Throws<BiomeBuildException>(() => BiomeStager.Stage(build, mods), "content pak");
            Check.Contains(error.Message, "--require-tools", "actionable tool guidance");
            Check.False(File.Exists(Path.Combine(mods, "BF_StageDemoContent", "modinfo.json")), "no descriptor without pak");

            string build2 = FakeBuild(Path.Combine(temp.Path, "build2"));
            File.Delete(Path.Combine(build2, "mods", "playable", "BF_StageDemoPlayable.dll"));
            var dllError = Check.Throws<BiomeBuildException>(() => BiomeStager.Stage(build2, mods), "Playable");
            Check.Contains(dllError.Message, "--compile", "actionable compile guidance");

            Check.Throws<BiomeBuildException>(() => BiomeStager.Stage(Path.Combine(temp.Path, "missing"), mods), "not found");
        });

        runner.Case("staging: CLI stage requires --mods-root and writes the descriptor with the target root's pak path", () =>
        {
            using var temp = new TempDir();
            string build = FakeBuild(Path.Combine(temp.Path, "build"));
            string mods = Path.Combine(temp.Path, "mods");
            var biome = ExampleDefinition.Create();
            var stdout = new StringWriter();
            var stderr = new StringWriter();
            var priorOut = Console.Out;
            var priorErr = Console.Error;
            try
            {
                Console.SetOut(stdout);
                Console.SetError(stderr);
                int missing = BiomeCommandLine.Run(biome, ["stage", "--root", temp.Path, "--output", build], temp.Path);
                Check.Equal(2, missing, "missing --mods-root exit code");
                Check.Contains(stderr.ToString(), "--mods-root", "missing mods root explained");
                stdout.GetStringBuilder().Clear();
                stderr.GetStringBuilder().Clear();

                int code = BiomeCommandLine.Run(biome, ["stage", "--root", temp.Path, "--output", build, "--mods-root", mods], temp.Path);
                Check.Equal(0, code, "stage succeeds");
                string output = stdout.ToString();
                Check.Contains(output, "Staged mods into " + Path.GetFullPath(mods), "stage summary");
                Check.Contains(output, "content descriptor:", "descriptor path printed");
                Check.True(File.Exists(Path.Combine(mods, "BF_StageDemoContent", "modinfo.json")), "descriptor written");
            }
            finally
            {
                Console.SetOut(priorOut);
                Console.SetError(priorErr);
            }
        });

        runner.Case("staging: CLI exposes global stage and writes the descriptor through the built CLI", () =>
        {
            using var temp = new TempDir();
            string build = FakeBuild(Path.Combine(temp.Path, "build"));
            string mods = Path.Combine(temp.Path, "cli mods");
            string tfmDir = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
            string configuration = Path.GetFileName(Path.GetDirectoryName(tfmDir)!);
            string cli = Path.Combine(Fixtures.RepoRoot(), "src", "BiomeFramework.Cli", "bin", configuration, "net10.0", "biome.dll");
            Check.True(File.Exists(cli), "CLI assembly built: " + cli);
            static (int Code, string Out, string Err) RunCli(string cli, params string[] args)
            {
                var info = new ProcessStartInfo
                {
                    FileName = System.Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet",
                    WorkingDirectory = Path.GetDirectoryName(cli)!,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = System.Text.Encoding.UTF8,
                    StandardErrorEncoding = System.Text.Encoding.UTF8,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                info.ArgumentList.Add(cli);
                foreach (string arg in args) info.ArgumentList.Add(arg);
                using var process = Process.Start(info) ?? throw new AssertionException("could not start CLI process");
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                process.WaitForExit();
                return (process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
            }

            var helpResult = RunCli(cli, "--help");
            Check.Equal(0, helpResult.Code, "help exit code");
            Check.Contains(helpResult.Out, "stage --build-dir", "global stage command in CLI help");
            Check.Contains(helpResult.Out, "content-only", "descriptor generation described");

            var missing = RunCli(cli, "stage", "--build-dir", build);
            Check.Equal(2, missing.Code, "missing mods root rejected");
            Check.Contains(missing.Err, "--mods-root", "missing mods root explained");

            var staged = RunCli(cli, "stage", "--build-dir", build, "--mods-root", mods);
            Check.Equal(0, staged.Code, "global stage succeeds: " + staged.Err);
            Check.Contains(staged.Out, "Staged mods into", "stage summary printed");
            string descriptor = Path.Combine(mods, "BF_StageDemoContent", "modinfo.json");
            Check.True(File.Exists(descriptor), "content descriptor generated by CLI");
            string text = File.ReadAllText(descriptor);
            Check.Contains(text, "\"type\": \"res\"", "res descriptor written");
            string expectedPak = Path.GetFullPath(Path.Combine(mods, "BF_StageDemoContent", "biome_rooms.pak"));
            Check.Contains(text, expectedPak.Replace("\\", "\\\\"), "descriptor contains absolute installed pak path");
        });
    }
}
