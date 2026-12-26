using BiomeFramework.Game;

namespace BiomeFramework;

public sealed record SdkTileInfo(string Symbol, string Name, string Description);

public sealed record SdkMarkerInfo(string Type, string Purpose, string Restrictions);

public sealed record SdkEntranceInfo(string Id, string NativeClass, string LevelName, bool NativeVerified, string Verification);

public sealed record SdkEntranceExplanation(string Id, string Status, SdkEntranceInfo? Source, string Explanation);

public sealed record SdkTrapInfo(string Type, string Marker, string Purpose, string Restrictions);

public sealed record SdkFeatureInfo(string Name, string TypeName, bool Validates, bool EmitsArtifacts);

public sealed record SdkCapabilityInfo(string Name, string Description);

public static class SdkDiscovery
{
    public const string NativeVerifiedLabel = "native-verified";
    public const string OfflineStructuralLabel = "offline/structural (not native-verified)";

    public static IReadOnlyList<SdkEntranceInfo> EntranceSources { get; } =
        EntranceAdapters.Sources
            .Select(s => new SdkEntranceInfo(
                s.Id,
                s.NativeClass,
                s.LevelName,
                s.NativeVerified,
                s.NativeVerified ? NativeVerifiedLabel : OfflineStructuralLabel))
            .ToArray();

    /// <summary>
    /// Room markers currently accepted by validation. Keep this list in sync with
    /// <c>RoomRules.SupportedMarkers</c>; the CLI/DX test suite compares both lists.
    /// </summary>
    public static IReadOnlyList<SdkMarkerInfo> RoomMarkers { get; } =
    [
        new("Examinable",
            "Readable notice whose title/caption comes from AddText, shown at this cell.",
            "1x1 cell in open air directly above stone; properties customId (required, must match an AddText id), xr and yr (optional numbers, defaults 0.5 and 0); must be reachable from the west door; cannot share a room with an Elevator."),
        new("Elevator",
            "Vertical lift shaft spanned by the marker rectangle.",
            "h >= 2; top floor row y+1 >= 5; bottom floor row y+h < height; shaft columns x..x+w-1 must be air from row top-5 through bottom-1; stone pit floor at bottom; stone chain hold above every shaft column; landing beside the top floor; optional property customId must be \"top\"; requires MultiPressurePlate calls for top and bottom floors; no Examinable in the same room."),
        new("MultiPressurePlate",
            "Pressure plate that calls the nearest lift to its floor.",
            "1x1 cell in open air directly above stone; no properties; requires at least one Elevator in the room; must be clearly nearest to one lift; not in a door zone; reachable from the west door even with planks; each lift needs a plate at both its top and bottom floors."),
        new("UnstablePF",
            "Breakable plank bridge added by the game from the marker.",
            "h = 1; width spans air cells in the row below (y+1); no properties; plank cells are excluded from the no-plank door connectivity check and emitted as loose cells in the plan."),
        new("InvisibleSlopes",
            "Invisible slope collider for a stair flight.",
            "No properties; generated automatically for every valid stair flight; an explicit marker must exactly match a flight rectangle (x = min(footX, headX), y = headY, w = h = flight length) or validation rejects it (BF2036)."),
    ];

    public static IReadOnlyList<SdkTrapInfo> Traps { get; } =
        Enum.GetValues<HazardType>().Select(type => type switch
        {
            HazardType.UnstablePF => new SdkTrapInfo(
                nameof(HazardType.UnstablePF), "UnstablePF",
                "Breakable plank bridge/ground emitted as a native UnstablePF marker (loose cells in the plan).",
                "Marker height 1, width spans an air plank row above stone/thin floor; explicit or procedural; preserves routes and other markers."),
            HazardType.Spikes => new SdkTrapInfo(
                nameof(HazardType.Spikes), "Spikes",
                "Floor spike strip emitted as a native Spikes marker.",
                "Horizontal 1-cell-high strip in open air directly above stone cells; no properties; floor orientation only."),
            HazardType.LightningWall => new SdkTrapInfo(
                nameof(HazardType.LightningWall), "LightningWall",
                "Electrical floor trap emitted as a native LightningWall marker.",
                "1x1 marker cell in open air directly above a stone floor cell; no properties; floor orientation only."),
            _ => new SdkTrapInfo(type.ToString(), type.ToString(),
                "Registered hazard marker.", "See docs/campaign/hazards.md."),
        }).ToArray();

    public static IReadOnlyList<SdkTileInfo> RoomTiles { get; } =
    [
        new(".", "air", "empty open cell"),
        new("#", "stone", "solid terrain cell"),
        new("=", "thin floor", "one-way jump-through platform; may not sit directly on stone"),
        new("H", "ladder", "climbable ladder cell; experimental warning BF2035; native endpoint rules apply"),
        new("/", "stair rising right", "diagonal stair flight cell rising to the right; auto-generates an InvisibleSlopes marker"),
        new("\\", "stair rising left", "diagonal stair flight cell rising to the left; auto-generates an InvisibleSlopes marker"),
    ];

    public static IReadOnlyList<SdkFeatureInfo> RegisteredFeatures =>
        BiomeFeatures.All
            .Select(f => new SdkFeatureInfo(
                f.Name,
                f.GetType().FullName ?? f.GetType().Name,
                f is IBiomeValidationFeature,
                f is IBiomeArtifactFeature))
            .ToArray();

    public static IReadOnlyList<SdkCapabilityInfo> BuiltInCapabilities { get; } =
    [
        new("room-templates", "Compact room JSON with width/height/west/east/rows, markers, indoors, mass and allowUnreachablePlatforms."),
        new("room-features", "Geometry validation for stairs, ladders, lifts (Elevator + MultiPressurePlate), breakable planks and reachability."),
        new("deterministic-selection", "Deterministic pool/way room selection (GraphPlanBuilder) shared between the CLI and exported game modules."),
        new("room-graph", "Pools, ways, variety count and sample seed runs."),
        new("enemy-planning-estimate", "Planning-only enemy crowd simulation against an explicitly supplied bf-enemy-catalog/1 file (no bundled enemy database)."),
        new("physical-entrance-adapters", "16 supported stock source adapters with one shared late-route insertion before the vanilla main exit; PrisonStart native-verified, the other 15 offline/structural only."),
        new("stock-id-catalog", "Bundled stock level/passage identifier catalog (data/stock-levels.json) with BIOME_FRAMEWORK_STOCK_LEVELS override."),
        new("offline-build-package", "In-memory generation, staged build output, deterministic zip packaging, reproducibility verification and DCCM mod staging with automatic content modinfo.json generation."),
        new("cli-preview", "Offline static HTML/SVG/ASCII preview report under preview/ (no GUI and no game launch)."),
        new("tmx-room-export-import", "Tiled 1.4 TMX export/import for col/lnk layers, marker objects and map properties (west/east/indoors/mass/allowUnreachablePlatforms)."),
        new("sdk-feature-pipeline", "Process-wide BiomeFeatures registry for optional validation and artifact-emitting features."),
        new("custom-tiles-materials", "Tile/material definitions with separate artwork and collision semantics, deterministic variants/edge selection and pre-rendered overlay plan pictures."),
        new("hazards-traps", "Explicit and procedural native hazard placement for UnstablePF, Spikes and LightningWall with protected-route validation."),
        new("multi-source-entrances", "UsePhysicalEntrance + AddPhysicalEntrance for multiple distinct supported stock sources into one biome (offline/structural; only PrisonStart native-verified)."),
        new("passage-services", "Configurable transition-room service selection from PassageServiceCatalog (Collector/Fountain default, Shop opt-in, or direct passage)."),
        new("procedural-hybrid-geometry", "Rule-driven procedural room generation plus masked hybrid rooms with deterministic per-run variant libraries (room-variants.json) and offline preview/validation."),
        new("decorations-objects", "Baked decoration pictures (rotation/flip/tint), weighted variants, anchor rules, exclusions, Examinable notices and metadata-only object extension points."),
        new("advanced-routes-weighted-selection", "Route declarations compiled into weighted linear ways, variable counts, mandatory/optional/alternate-exit branches and offline route graph metadata (dead-end/reconnect topology stays offline-only; native playthrough unverified)."),
        new("rewards-planning", "Explicit and rule-generated reward planning, default distribution, special-room role metadata, verified native level-row reward fields and native runtime reward spawn artifacts; native playthrough unverified."),
        new("enemy-expansion", "Weighted per-biome/room enemy pools, difficulty/composition/elite/guaranteed placement planning, native mob rows, externals enemy-type registry and native runtime enemy spawn artifacts; native playthrough unverified."),
        new("atmosphere-weather", "Runtime-wired rain/snow/dust/fog/mist particles, height/zone transitions, ambient tint, local lights, staged custom music and native ambient-cue playback (loops/one-shots via level.lAudio; unverified in-game)."),
        new("gameplay-properties", "Declarative gameplay property regions and triggers published as extension-point metadata with a pure Core lifecycle; no base physics mutation."),
        new("encounter-extension-point", "Generic scoped encounter metadata and a pure Core lifecycle host for external runtimes; distinct from the native arenas feature (native boss barriers and spawns), and this extension point itself wires no bosses or gates; native playthrough unverified."),
        new("native-boss-arena-barriers", "Declarative boss arenas (arenas feature: BossArenaDefinition/AddBossArena) with validation, build artifacts, profile biome.json arenas and native barrier open/restore hooks in the exported Playable module; native playthrough unverified."),
        new("native-enemy-spawns", "Enemies emit native runtime spawn artifacts (enemy-spawns.json) and runtime placement hooks in the exported Playable module, including generated-room targets; native playthrough unverified."),
        new("native-reward-spawns", "Rewards emit native runtime spawn artifacts (reward-spawns.json) and runtime placement hooks in the exported Playable module, including generated-room targets; native playthrough unverified."),
        new("generated-room-targeting", "Enemy, reward and arena placements can target concrete generated room variants deterministically alongside authored rooms; native playthrough unverified."),
        new("sdk-cli-inventory", "SDK catalog listings (entrances, markers, traps, features, capabilities) from live registries plus project inspect --room, offline preview, TMX room round-trip and DCCM mod staging commands."),
    ];

    public static SdkEntranceExplanation ExplainEntranceSource(string? id)
    {
        string value = id ?? "";
        if (string.IsNullOrWhiteSpace(value))
            return new(value, "unknown", null, "An entrance source id is required.");

        if (EntranceAdapters.IsSupportedSource(value))
        {
            var source = EntranceSources.First(s => s.Id == value);
            return new(value, "supported", source,
                $"supported physical entrance source ({source.Verification}); native class {source.NativeClass}, level {source.LevelName}.");
        }

        string? reason = EntranceAdapters.UnsupportedReason(value);
        if (StockCatalog.IsAvailable && StockCatalog.IsStockLevel(value))
            return new(value, "rejected", null,
                $"known stock id without a physical adapter; UsePhysicalEntrance(\"{value}\") is rejected with BF0029: {reason}");

        string catalogNote = StockCatalog.IsAvailable
            ? "not a known stock level id in the supplied stock catalog; validation rejects it with BF0023 (unknown entrance)."
            : $"not a known stock level id (stock catalog unavailable: {StockCatalog.AvailabilityError}).";
        return new(value, "unknown", null, $"{catalogNote} {reason}".TrimEnd());
    }

    public static IReadOnlyList<(string Id, string Reason)> KnownRejectedSources()
    {
        if (!StockCatalog.IsAvailable) return [];
        return StockCatalog.LevelIds
            .Where(id => !EntranceAdapters.IsSupportedSource(id))
            .OrderBy(id => id, StringComparer.Ordinal)
            .Select(id => (id, EntranceAdapters.UnsupportedReason(id) ?? "no verified physical entrance adapter is implemented for this stock level."))
            .ToArray();
    }
}
