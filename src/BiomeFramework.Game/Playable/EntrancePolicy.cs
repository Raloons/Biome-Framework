using BiomeFramework.Game;

namespace BiomeFramework.Playable;

public static class EntrancePolicy
{
    public const string DefaultSource = "PrisonStart";
    public const string SupportedCondition = "Always";

    public static bool IsPhysical(BiomeProfile profile) => profile.EntranceMode == "physical";

    /// <summary>
    /// Returns every declared physical entrance. Profiles written before multi-entrance support
    /// only carry the legacy scalar fields, which are treated as a single entrance.
    /// </summary>
    public static IReadOnlyList<EntranceSpec> Entrances(BiomeProfile profile)
    {
        if (profile.Entrances is { Length: > 0 })
            return profile.Entrances;
        return
        [
            new EntranceSpec(
                profile.Entrance,
                profile.Passage,
                string.IsNullOrWhiteSpace(profile.EntranceUid) ? "bf-entrance-" + profile.Passage : profile.EntranceUid,
                profile.EntranceColor,
                profile.EntranceCondition),
        ];
    }

    public static bool IsSupportedSpec(EntranceSpec? spec) =>
        spec is not null && !string.IsNullOrWhiteSpace(spec.Source) &&
        spec.Condition == SupportedCondition && EntranceCatalog.IsSupported(spec.Source);

    public static bool IsSupported(BiomeProfile profile) =>
        IsPhysical(profile) && Entrances(profile).Any(IsSupportedSpec);

    public static EntranceSpec? Find(BiomeProfile profile, string? source)
    {
        if (!IsPhysical(profile) || string.IsNullOrWhiteSpace(source)) return null;
        return Entrances(profile).FirstOrDefault(e =>
            string.Equals(e.Source, source, StringComparison.Ordinal) && IsSupportedSpec(e));
    }

    public static string Uid(BiomeProfile profile)
    {
        if (profile.Entrances is { Length: > 0 } entrances && !string.IsNullOrWhiteSpace(entrances[0].Uid))
            return entrances[0].Uid;
        return string.IsNullOrWhiteSpace(profile.EntranceUid) ? "bf-entrance-" + profile.Passage : profile.EntranceUid;
    }

    public static int ExitColor(BiomeProfile profile)
    {
        if (profile.Entrances is { Length: > 0 } entrances) return entrances[0].Color;
        return profile.EntranceColor;
    }

    public static bool ShouldAttach(BiomeProfile profile, bool enabled, bool destinationReady, IReadOnlyCollection<string> existingUids)
    {
        var spec = IsPhysical(profile) ? Entrances(profile).FirstOrDefault() : null;
        return enabled && IsSupportedSpec(spec) && destinationReady && !existingUids.Contains(spec!.Uid);
    }

    public static bool ShouldAttach(BiomeProfile profile, string? source, bool enabled, bool destinationReady, IReadOnlyCollection<string> existingUids)
    {
        var spec = Find(profile, source);
        return enabled && destinationReady && spec is not null && !existingUids.Contains(spec.Uid);
    }
}
