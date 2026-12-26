namespace BiomeFramework;

public static class AtmospherePackaging
{
    public static string DefinitionName(AtmosphereDefinition definition, int index)
    {
        if (!string.IsNullOrEmpty(definition.Name)) return definition.Name;
        string kind = definition.Kind.ToString().ToLowerInvariant();
        return kind + "-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    public static string PackagedMusicPath(string biomeId, string role, string sourcePath)
    {
        string folder = SafeSegment(biomeId);
        string stem = PathRules.SafeFileStem(Path.GetFileNameWithoutExtension(sourcePath.Replace('\\', '/'))) ?? "music";
        return "music/" + folder + "/" + role + "-" + stem + ".ogg";
    }

    public static string PackagedAmbientPath(string biomeId, string definitionName, string cueName)
    {
        string folder = SafeSegment(biomeId);
        string stem = PathRules.SafeFileStem(definitionName + "-" + cueName) ?? "ambient";
        return "music/" + folder + "/ambient-" + stem + ".ogg";
    }

    public static string ParticleAssetName(string definitionName) => "atmo-" + definitionName + ".png";
    public static string TintAssetName(string definitionName) => "atmo-" + definitionName + "-tint.png";
    public static string GlowAssetName(string colorHex) => "atmo-glow-" + colorHex.TrimStart('#').ToLowerInvariant() + ".png";

    private static string SafeSegment(string value)
    {
        var chars = value.ToLowerInvariant().Where(c => char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-').ToArray();
        return chars.Length == 0 ? "biome" : new string(chars);
    }
}
