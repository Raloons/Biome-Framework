using System.Diagnostics;

namespace BiomeFramework.Building;

internal static class DccmTool
{
    public static string? Find(string? mdkRoot)
    {
        string? root = mdkRoot ?? Environment.GetEnvironmentVariable("DCCM_MDK_ROOT");
        if (string.IsNullOrWhiteSpace(root)) return null;
        string candidate = Path.Combine(root, "tools", "DCCMTool.exe");
        return File.Exists(candidate) ? Path.GetFullPath(candidate) : null;
    }

    public static string Run(string tool, params string[] args)
    {
        var info = new ProcessStartInfo
        {
            FileName = tool,
            WorkingDirectory = Path.GetDirectoryName(tool)!,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        Process? started;
        try { started = Process.Start(info) ?? throw new BiomeBuildException("could not start " + tool); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            throw new BiomeBuildException($"could not start DCCMTool '{tool}': {ex.Message}", ex);
        }
        using var process = started;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120_000))
        {
            try { process.Kill(true); } catch { }
            throw new BiomeBuildException($"DCCMTool timed out: {string.Join(' ', args)}");
        }
        string output = stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult();
        if (process.ExitCode != 0)
            throw new BiomeBuildException($"DCCMTool failed ({process.ExitCode}): {string.Join(' ', args)}\n{output.Trim()}");
        return output;
    }

    public static string RunDotnet(string workingDirectory, IDictionary<string, string?> environment, TimeSpan timeout, params string[] args)
    {
        var info = new ProcessStartInfo
        {
            FileName = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet",
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        foreach (var (key, value) in environment) info.Environment[key] = value;
        Process? started;
        try { started = Process.Start(info) ?? throw new BiomeBuildException("could not start dotnet"); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            throw new BiomeBuildException($"could not start dotnet: {ex.Message}", ex);
        }
        using var process = started;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit((int)timeout.TotalMilliseconds))
        {
            try { process.Kill(true); } catch { }
            throw new BiomeBuildException("dotnet timed out: " + string.Join(' ', args));
        }
        string output = stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult();
        if (process.ExitCode != 0)
            throw new BiomeBuildException($"dotnet failed ({process.ExitCode}): {string.Join(' ', args)}\n{output.Trim()}");
        return output;
    }
}
