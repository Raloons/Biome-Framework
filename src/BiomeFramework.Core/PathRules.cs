using System.Text;

namespace BiomeFramework;

public static class PathRules
{
    public static bool IsIdentifier(string? value, int minLength = 1, int maxLength = 48, bool allowDot = false, bool allowHyphen = false)
    {
        if (string.IsNullOrEmpty(value) || value.Length < minLength || value.Length > maxLength) return false;
        if (!char.IsAsciiLetter(value[0])) return false;
        for (int i = 1; i < value.Length; i++)
        {
            char c = value[i];
            if (char.IsAsciiLetterOrDigit(c) || c == '_') continue;
            if (allowDot && c == '.') continue;
            if (allowHyphen && c == '-') continue;
            return false;
        }
        return true;
    }

    public static bool IsRoomPrefix(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 48 || !value.EndsWith('_')) return false;
        return IsIdentifier(value[..^1], 1, 47);
    }

    /// <summary>A pictures folder is a relative, slash-separated folder ending in '/', without traversal.</summary>
    public static bool IsPicturesFolder(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 80 || !value.EndsWith('/')) return false;
        if (value.Contains('\\') || value.Contains(':') || value.StartsWith('/')) return false;
        foreach (var segment in value[..^1].Split('/'))
        {
            if (segment.Length is < 1 or > 32 || segment is "." or "..") return false;
            foreach (char c in segment)
                if (!(char.IsAsciiLetterOrDigit(c) || c is '_' or '-')) return false;
        }
        return true;
    }

    public static bool IsDisplayName(string? value, int maxLength = 64)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > maxLength) return false;
        if (value != value.Trim()) return false;
        foreach (char c in value)
            if (char.IsControl(c)) return false;
        return true;
    }

    public static string? SafeFileStem(string value)
    {
        var text = new StringBuilder();
        foreach (char c in value.ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c) || c is '_' or '-') text.Append(c);
            else if (text.Length > 0 && text[^1] != '-') text.Append('-');
        }
        var stem = text.ToString().Trim('-');
        return stem.Length == 0 ? null : stem[..Math.Min(stem.Length, 32)];
    }

    /// <summary>
    /// Resolves a relative file path under a project root. Absolute paths, drive/colon prefixes and
    /// any '..' segment are refused before touching the file system; the final full path is checked
    /// again so that the result cannot escape the root.
    /// </summary>
    public static bool TryResolveFile(string root, string? relative, out string relativePath, out string fullPath, out string error)
    {
        relativePath = "";
        fullPath = "";
        error = "";
        if (string.IsNullOrWhiteSpace(relative))
        {
            error = "path is empty";
            return false;
        }
        string normalized = relative.Replace('\\', '/');
        if (normalized.StartsWith('/') || normalized.Contains(':') || Path.IsPathRooted(relative))
        {
            error = $"'{relative}' must be a path relative to the project root";
            return false;
        }
        var segments = new List<string>();
        foreach (var segment in normalized.Split('/'))
        {
            if (segment.Length == 0 || segment == ".")
            {
                continue;
            }
            if (segment == "..")
            {
                error = $"'{relative}' contains a '..' traversal segment; paths must be relative to the project root without leaving it";
                return false;
            }
            if (segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || segment.Any(char.IsControl))
            {
                error = $"'{relative}' contains characters that are not allowed in a file name";
                return false;
            }
            segments.Add(segment);
        }
        if (segments.Count == 0)
        {
            error = $"'{relative}' does not name a file";
            return false;
        }
        string rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string candidate = Path.GetFullPath(Path.Combine(rootFull, string.Join(Path.DirectorySeparatorChar, segments)));
        string prefix = rootFull + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!candidate.StartsWith(prefix, comparison))
        {
            error = $"'{relative}' resolves outside the project root";
            return false;
        }
        relativePath = string.Join('/', segments);
        fullPath = candidate;
        return true;
    }
}
