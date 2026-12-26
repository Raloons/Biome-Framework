using BiomeFramework.Building;

namespace BiomeFramework;

public static class BiomePackager
{
    /// <summary>Zips a build directory reproducibly (sorted entries, fixed timestamp, no bin/obj intermediates).</summary>
    public static byte[] ZipBuildDirectory(string buildDirectory)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(buildDirectory));
        var entries = new List<(string Path, byte[] Bytes)>();
        foreach (string file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.Split('/').Any(segment => segment is "bin" or "obj")) continue;
            entries.Add((relative, File.ReadAllBytes(file)));
        }
        return DeterministicZip.Create(entries);
    }
}
