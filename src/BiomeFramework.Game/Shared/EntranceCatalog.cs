namespace BiomeFramework.Game;

public sealed record EntranceSourceInfo(string Id, string NativeClass, string LevelName, bool NativeVerified);

/// <summary>
/// Shared source-of-truth catalog used by both validation (Core) and the Playable module.
/// Supported sources are ordinary campaign levels whose native buildMainRooms returns a
/// normal root room and whose map generation uses the generic MapGenerator/MapBuilder path.
/// Equal supported sources share one late-route insertion mechanism: the vanilla main exit is
/// kept and one Exit node is inserted immediately before it (createExit + addBefore).
/// </summary>
public static class EntranceCatalog
{
    public const string DefaultSource = "PrisonStart";

    public static readonly EntranceSourceInfo[] Supported =
    [
        new("PrisonStart", "PrisonStart", "Prisoners' Quarters", true),
        new("PrisonCourtyard", "PrisonCourtyard", "Promenade of the Condemned", false),
        new("SewerShort", "SewerShort", "Toxic Sewers", false),
        new("PrisonRoof", "PrisonRoof", "Ramparts", false),
        new("Ossuary", "Ossuary", "Ossuary", false),
        new("SewerDepths", "SewerDepths", "Ancient Sewers", false),
        new("PrisonDepths", "PrisonDepths (CursedLevel builder)", "Prison Depths", false),
        new("PrisonCorrupt", "PrisonCorrupt (CursedLevel builder)", "Corrupted Prison", false),
        new("AncientTemple", "AncientTemple", "Slumbering Sanctuary", false),
        new("Cemetery", "Cemetery", "Graveyard", false),
        new("Crypt", "Crypt", "Forgotten Sepulcher", false),
        new("Swamp", "Swamp", "Morass of the Banished", false),
        new("Cavern", "Cavern", "Cavern", false),
        new("Castle", "Castle", "High Peak Castle", false),
        new("Distillery", "Distillery", "Derelict Distillery", false),
        new("PurpleGarden", "PurpleGarden", "Dilapidated Arboretum", false),
    ];

    private static readonly Dictionary<string, string> UnsupportedReasons = new(StringComparer.Ordinal)
    {
        ["BeholderPit"] = "boss arena (Insufferable Crypt) uses a fixed encounter graph, not an ordinary progression room graph.",
        ["Bridge"] = "boss arena (Black Bridge) uses a fixed encounter graph, not an ordinary progression room graph.",
        ["SwampHeart"] = "boss arena (Swamp Heart) uses a fixed encounter graph, not an ordinary progression room graph.",
        ["TopClockTower"] = "boss arena (Clock Room) uses a fixed encounter graph, not an ordinary progression room graph.",
        ["Giant"] = "boss arena (Guardian's Haven) uses a fixed encounter graph, not an ordinary progression room graph.",
        ["Throne"] = "final boss arena (Throne Room) uses a scripted encounter graph, not an ordinary progression room graph.",
        ["QueenArena"] = "DLC final boss arena (The Crown) uses a scripted encounter graph.",
        ["DeathArena"] = "DLC boss arena uses a fixed encounter graph.",
        ["DookuArena"] = "DLC boss arena uses a fixed encounter graph.",
        ["BossRushHUB"] = "boss-rush hub uses a special mode graph.",
        ["GardenerStage"] = "special stage/arena level with dedicated encounter logic.",
        ["BoatDock"] = "special/story DLC level with dedicated staging logic.",
        ["Astrolab"] = "endgame/story level after the Throne; not an ordinary progression biome.",
        ["Observatory"] = "final endgame encounter level; not an ordinary progression biome.",
        ["ClockTower"] = "uses a dedicated ClockTower map builder; room-chain insertion is not verified for its tower layout.",
        ["Greenhouse"] = "uses a dedicated Greenhouse map builder; room-chain insertion is not verified for its maze layout.",
        ["Bank"] = "uses the dedicated Bank map builder; room-chain insertion is not verified for its fixed vault layout.",
        ["Cliff"] = "uses a dedicated map generator/builder; room-chain insertion is not verified for its cliff layout.",
        ["Tumulus"] = "uses a dedicated map generator/builder; room-chain insertion is not verified for its shrine layout.",
        ["StiltVillage"] = "uses the dedicated StiltVillage map builder; room-chain insertion is not verified for its water layout.",
        ["Shipwreck"] = "uses the dedicated Shipwreck map builder; room-chain insertion is not verified for its ship layout.",
        ["Lighthouse"] = "uses a dedicated map generator/builder; room-chain insertion is not verified for its lighthouse layout.",
        ["DookuCastle"] = "uses a dedicated DLC map generator/builder; room-chain insertion is not verified.",
        ["DookuCastleHard"] = "uses a dedicated DLC map generator/builder; room-chain insertion is not verified.",
        ["RichterCastle"] = "uses the dedicated RichterCastle map builder; room-chain insertion is not verified.",
        ["Challenge"] = "challenge-room level has special generation rules.",
        ["TrainingDojo"] = "tutorial/training level has scripted generation rules.",
        ["VerticalPit"] = "special vertical-pit level has dedicated generation rules.",
        ["IllegalLevel"] = "developer/placeholder level.",
        ["LabArt"] = "developer/art test level.",
        ["Custom"] = "custom/scripted level placeholder.",
        ["CustomOutside"] = "custom/scripted level placeholder.",
        ["ModedLevel"] = "scripted ModedLevel placeholder is not an ordinary campaign biome.",
        ["PrisonRoofCorrupt"] = "corrupted/alternate variant with dedicated graph handling; not the ordinary Ramparts source.",
    };

    private static readonly HashSet<string> SupportedIds = new(Supported.Select(s => s.Id), StringComparer.Ordinal);

    public static bool IsSupported(string? sourceId) => sourceId is not null && SupportedIds.Contains(sourceId);

    public static string? UnsupportedReason(string? sourceId)
    {
        if (string.IsNullOrWhiteSpace(sourceId) || IsSupported(sourceId)) return null;
        if (sourceId.StartsWith("T_", StringComparison.Ordinal))
            return "transition passage IDs are generated route rows, not physical source biomes.";
        if (sourceId.StartsWith("Debug", StringComparison.Ordinal))
            return "debug/test level.";
        if (sourceId.StartsWith("S_", StringComparison.Ordinal))
            return "scoring/sublevel variant, not an ordinary campaign biome.";
        if (UnsupportedReasons.TryGetValue(sourceId, out string? reason)) return reason;
        return "no verified physical entrance adapter is implemented for this stock level.";
    }

    public static string SupportedSummary => string.Join(", ", Supported.Select(s => s.Id));
}
