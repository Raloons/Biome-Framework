using System.Globalization;
using System.Text;

namespace BiomeFramework;

/// <summary>
/// Stable seed derivation for procedural and hybrid rooms. Seeds depend only on the biome id,
/// logical room name, variant index and optional salt - never on decorations, artwork or other
/// visual settings. FNV-1a and SplitMix64 use explicit integer arithmetic so results are identical
/// on every runtime.
/// </summary>
public static class StableSeeds
{
    private const ulong FnvOffset = 14695981039346656037UL;
    private const ulong FnvPrime = 1099511628211UL;

    public static int Derive(string biomeId, string roomName, int variantIndex, string? salt = null)
    {
        ArgumentNullException.ThrowIfNull(biomeId);
        ArgumentNullException.ThrowIfNull(roomName);
        string material = string.Join('\u001f',
            biomeId,
            roomName,
            variantIndex.ToString(CultureInfo.InvariantCulture),
            salt ?? "");
        ulong hash = FnvOffset;
        foreach (byte b in Encoding.UTF8.GetBytes(material))
        {
            hash ^= b;
            hash *= FnvPrime;
        }
        return unchecked((int)(hash ^ (hash >> 32)));
    }

    public static int AttemptSeed(int variantSeed, int attempt)
    {
        ulong z = unchecked((uint)variantSeed + (ulong)attempt * 0x9E3779B97F4A7C15UL);
        return Mix(z);
    }

    public static int Mix(int seed, int value)
    {
        ulong z = unchecked((uint)seed * 0x9E3779B97F4A7C15UL + (uint)value * 0xBF58476D1CE4E5B9UL);
        return Mix(z);
    }

    private static int Mix(ulong z)
    {
        unchecked
        {
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            z ^= z >> 31;
            return (int)(z ^ (z >> 32));
        }
    }
}
