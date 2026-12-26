using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace BiomeFramework.Building;

public sealed class BiomeBuildOptions
{
    public string? MdkRoot { get; set; }
    public bool UseGameTools { get; set; } = true;
    public bool RequireGameTools { get; set; }
    public bool CompileMods { get; set; }
    /// <summary>Delete the output directory before writing.</summary>
    public bool CleanOutput { get; set; } = true;
}

public sealed class BiomeBuildResult
{
    public required ValidationReport Report { get; init; }
    public bool Success { get; init; }
    public string? OutputDirectory { get; init; }
    public IReadOnlyDictionary<string, byte[]> Files { get; init; } = new Dictionary<string, byte[]>();
    public string? ManifestSha256 { get; init; }
    public bool PaksBuilt { get; init; }
    public bool ModsCompiled { get; init; }
    public IReadOnlyList<string> Notes { get; init; } = [];
}

public sealed class BiomeBuildException : Exception
{
    public BiomeBuildException(string message) : base(message) { }
    public BiomeBuildException(string message, Exception inner) : base(message, inner) { }
}

public static class DeterministicZip
{
    public static byte[] Create(IEnumerable<(string Path, byte[] Bytes)> entries)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8))
        {
            foreach (var (path, bytes) in entries.OrderBy(e => e.Path, StringComparer.Ordinal))
            {
                var entry = archive.CreateEntry(path.Replace('\\', '/'), CompressionLevel.Optimal);
                entry.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var stream = entry.Open();
                stream.Write(bytes);
            }
        }
        return memory.ToArray();
    }

    public static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
