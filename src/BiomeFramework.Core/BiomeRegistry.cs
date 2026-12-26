using System.Text.RegularExpressions;
using BiomeFramework.Game;

namespace BiomeFramework;

public static class BiomeIdentityRules
{
    private static readonly Regex VersionPattern = new(@"^\d+\.\d+\.\d+$", RegexOptions.CultureInvariant);

    public static void Validate(Biome biome, ValidationReport report)
    {
        string path = "biome:" + biome.Id;
        if (!StockCatalog.IsAvailable)
        {
            report.Error(ValidationCodes.StockCatalogUnavailable, "catalog:stock-levels", StockCatalog.AvailabilityError);
            return;
        }
        if (!PathRules.IsIdentifier(biome.Id, 3, 48) || biome.Id.StartsWith("T_", StringComparison.Ordinal))
            report.Error(ValidationCodes.InvalidBiomeId, path, $"Biome id '{biome.Id}' is not valid.");
        else if (StockCatalog.LevelIds.Contains(biome.Id))
            report.Error(ValidationCodes.StockIdCollision, path, $"Biome id '{biome.Id}' is already a stock level id.");

        bool displayNameOk = !string.IsNullOrEmpty(biome.DisplayName) && PathRules.IsDisplayName(biome.DisplayName, 64);
        if (!displayNameOk)
            report.Error(ValidationCodes.InvalidDisplayName, path + ".DisplayName",
                "DisplayName must be 1-64 printable characters without leading or trailing whitespace.");
        if (!string.IsNullOrEmpty(biome.PassageName))
        {
            if (!PathRules.IsDisplayName(biome.PassageName, 64))
                report.Error(ValidationCodes.InvalidPassageName, path + ".PassageName",
                    "PassageName must be 1-64 printable characters without leading or trailing whitespace.");
        }
        else if (displayNameOk && !PathRules.IsDisplayName(biome.EffectivePassageName, 64))
        {
            report.Error(ValidationCodes.InvalidPassageName, path + ".PassageName",
                "The automatic passage name is longer than 64 characters; set PassageName explicitly.");
        }

        if (!biome.PassageId.StartsWith("T_", StringComparison.Ordinal) ||
            !PathRules.IsIdentifier(biome.PassageId[2..], 2, 45) ||
            biome.PassageId == biome.Id)
            report.Error(ValidationCodes.InvalidPassageId, path + ".PassageId",
                "PassageId must look like 'T_Name' (T_ followed by 2-45 identifier characters) and differ from the biome id.");
        else if (StockCatalog.LevelIds.Contains(biome.PassageId))
            report.Error(ValidationCodes.StockIdCollision, path + ".PassageId", $"Passage id '{biome.PassageId}' is already a stock level id.");

        if (!PathRules.IsRoomPrefix(biome.RoomPrefix))
            report.Error(ValidationCodes.InvalidRoomPrefix, path + ".RoomPrefix",
                "RoomPrefix must be an identifier ending with '_' (for example 'BF_MyBiome_').");
        if (!PathRules.IsPicturesFolder(biome.PicturesFolder))
            report.Error(ValidationCodes.InvalidPicturesFolder, path + ".PicturesFolder",
                "PicturesFolder must be a relative slash-separated folder ending in '/' using letters, digits, '_' and '-' only.");

        if (!IsSafeMusicPath(biome.MusicIntro)) report.Error(ValidationCodes.InvalidMusicPath, path + ".MusicIntro", $"MusicIntro '{biome.MusicIntro}' is not a safe relative .ogg path.");
        if (!IsSafeMusicPath(biome.MusicLoop)) report.Error(ValidationCodes.InvalidMusicPath, path + ".MusicLoop", $"MusicLoop '{biome.MusicLoop}' is not a safe relative .ogg path.");

        CheckColor(biome.DoorColor, "DoorColor", report, path);
        CheckColor(biome.ZDoorColor, "ZDoorColor", report, path);
        CheckColor(biome.ViewerColor, "ViewerColor", report, path);
        CheckColor(biome.LoadingColor, "LoadingColor", report, path);
        CheckColor(biome.LoadingDescColor, "LoadingDescColor", report, path);
        CheckColor(biome.ChromaColor, "ChromaColor", report, path);

        if (biome.RoomIndexBase is < 0 or > 900_000)
            report.Error(ValidationCodes.InvalidRoomIndexBase, path + ".RoomIndexBase", "RoomIndexBase must be between 0 and 900000.");
        if (!VersionPattern.IsMatch(biome.ModVersion))
            report.Error(ValidationCodes.InvalidModVersion, path + ".ModVersion", "ModVersion must look like 'major.minor.patch' (for example '0.1.0').");

        if (string.IsNullOrWhiteSpace(biome.Exit))
            report.Error(ValidationCodes.MissingExit, path + ".Exit", "Call ConnectTo(...) with a stock level or passage id.");
        else if (!StockCatalog.IsStockLevel(biome.Exit) && !IsCustomBiomePassageId(biome.Exit))
            report.Error(ValidationCodes.UnknownExit, path + ".Exit", $"Exit '{biome.Exit}' is not a known stock level or passage id.");
        else if (biome.Exit == biome.Id || biome.Exit == biome.PassageId)
            report.Error(ValidationCodes.SelfTransition, path + ".Exit", "The exit cannot lead back to this biome or its own passage.");

        string entranceSource = biome.EffectiveEntranceSource;
        var physicalEntrances = biome.PhysicalEntrances;
        if (physicalEntrances.Count == 0)
        {
            // Logical-only edge: ConnectFrom names a stock source level, not a passage.
            if (string.IsNullOrWhiteSpace(entranceSource))
                report.Error(ValidationCodes.MissingEntrance, path + ".Entrance",
                    "Set Entrance (physical adapter) or call ConnectFrom(...) with a stock level id for a logical edge.");
            else if (!StockCatalog.IsStockLevel(entranceSource))
            {
                string hint = EntranceAdapters.SuggestSource(entranceSource) is { } suggestion
                    ? $" Did you mean '{suggestion}'?"
                    : "";
                report.Error(ValidationCodes.UnknownEntrance, path + ".Entrance",
                    $"Entrance source '{entranceSource}' is not a known stock level id in the supplied stock catalog.{hint}");
            }
            else if (entranceSource.StartsWith("T_", StringComparison.Ordinal))
                report.Error(ValidationCodes.UnknownEntrance, path + ".Entrance",
                    $"Entrance source '{entranceSource}' is a passage id; logical ConnectFrom requires a stock level id, not a passage.");
            else if (entranceSource == biome.Id || entranceSource == biome.PassageId)
                report.Error(ValidationCodes.SelfTransition, path + ".Entrance", "The entrance cannot come from this biome or its own passage.");
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(biome.EntranceFrom) &&
                !physicalEntrances.Any(e => string.Equals(e.SourceLevel, biome.EntranceFrom, StringComparison.Ordinal)))
                report.Error(ValidationCodes.ConflictingEntranceSource, path + ".Entrance",
                    $"ConnectFrom('{biome.EntranceFrom}') conflicts with the configured physical entrance source(s) ({string.Join(", ", physicalEntrances.Select(e => e.SourceLevel))}); use one source per entrance or remove ConnectFrom.");

            var seenSources = new HashSet<string>(StringComparer.Ordinal);
            var seenUids = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < physicalEntrances.Count; i++)
            {
                var entrance = physicalEntrances[i];
                string entrancePath = i == 0 ? path + ".Entrance" : $"{path}.Entrances[{i}]";
                string source = entrance.SourceLevel ?? "";
                if (string.IsNullOrWhiteSpace(source))
                {
                    report.Error(ValidationCodes.MissingEntrance, entrancePath + ".SourceLevel",
                        "Physical entrance SourceLevel is empty; use a supported stock level id.");
                }
                else
                {
                    if (!seenSources.Add(source))
                        report.Error(ValidationCodes.DuplicateEntranceSource, entrancePath + ".SourceLevel",
                            $"Physical entrance source '{source}' is configured more than once; each stock source supports one entrance into this biome.");
                    EntranceSourceKind kind = EntranceAdapters.Classify(source);
                    if (kind == EntranceSourceKind.UnsupportedStock)
                    {
                        string reason = EntranceAdapters.UnsupportedReason(source)
                            ?? "no verified physical entrance adapter is implemented for this stock level.";
                        report.Error(ValidationCodes.EntranceSourceUnsupported, entrancePath + ".SourceLevel",
                            $"Physical entrance source '{source}' is not supported: {reason} Supported physical source levels: {EntranceAdapters.SupportedSummary}. Remove Entrance for a logical-only connection.");
                    }
                    else if (kind == EntranceSourceKind.Unknown)
                    {
                        string hint = EntranceAdapters.SuggestSource(source) is { } suggestion
                            ? $" Did you mean '{suggestion}'?"
                            : "";
                        report.Error(ValidationCodes.UnknownEntrance, entrancePath + ".SourceLevel",
                            $"Physical entrance source '{source}' is not a known stock level id in the supplied stock catalog.{hint} Known unsupported stock ids are rejected with BF0029; unknown/descriptive ids are rejected with BF0023.");
                    }
                    if (source == biome.Id || source == biome.PassageId)
                        report.Error(ValidationCodes.SelfTransition, entrancePath + ".SourceLevel",
                            "The entrance cannot come from this biome or its own passage.");
                }
                if (!string.IsNullOrWhiteSpace(entrance.Destination) && entrance.Destination != biome.PassageId)
                    report.Error(ValidationCodes.EntranceDestinationInvalid, entrancePath + ".Destination",
                        $"Physical entrance destination '{entrance.Destination}' must be this biome's passage id '{biome.PassageId}' (or null).");
                string uid = biome.EntranceUidFor(entrance);
                if (!PathRules.IsIdentifier(uid, 1, 40, allowHyphen: true))
                    report.Error(ValidationCodes.InvalidEntranceUid, entrancePath + ".Uid",
                        $"Entrance uid '{uid}' is invalid: use 1-40 letters, digits, '_' or '-', starting with a letter.");
                else if (!seenUids.Add(uid))
                    report.Error(ValidationCodes.DuplicateEntranceUid, entrancePath + ".Uid",
                        $"Entrance uid '{uid}' is used by more than one physical entrance; give each entrance a distinct uid.");
                if (entrance.ExitColor is < 0 or > 0xFFFFFF)
                    report.Error(ValidationCodes.InvalidEntranceColor, entrancePath + ".ExitColor",
                        "Entrance.ExitColor must be an RGB value between 0 and 16777215.");
                if (!Enum.IsDefined(entrance.Condition) || entrance.Condition != EntranceCondition.Always)
                    report.Error(ValidationCodes.InvalidEntranceCondition, entrancePath + ".Condition",
                        $"EntranceCondition '{entrance.Condition}' is not supported; only Always is implemented. Additional native gate/switch/difficulty conditions are not yet verified and are rejected rather than silently ignored.");
            }
        }

        var seenServices = new HashSet<string>(StringComparer.Ordinal);
        foreach (string serviceId in biome.PassageServiceIds)
        {
            var service = PassageServiceCatalog.Find(serviceId);
            if (service is null)
            {
                report.Error(ValidationCodes.InvalidPassageService, path + ".PassageServices",
                    $"Unknown passage service '{serviceId}'. Supported services: {PassageServiceCatalog.Summary}.");
                continue;
            }
            if (!seenServices.Add(service.Id))
                report.Error(ValidationCodes.DuplicatePassageService, path + ".PassageServices",
                    $"Passage service '{service.Id}' ({service.Template}) is listed more than once.");
        }

        if (!StockCatalog.IsStockPassage(biome.PassageBase))
            report.Error(ValidationCodes.UnknownPassageBase, path + ".PassageBase", $"PassageBase '{biome.PassageBase}' is not a known stock passage id.");
        if (!StockCatalog.IsStockLevel(biome.DifficultyDonor) || biome.DifficultyDonor.StartsWith("T_", StringComparison.Ordinal))
            report.Error(ValidationCodes.UnknownDifficultyDonor, path + ".DifficultyDonor", $"DifficultyDonor '{biome.DifficultyDonor}' is not a known stock level id.");
        if (!StockCatalog.IsStockLevel(biome.LookBiome) || biome.LookBiome.StartsWith("T_", StringComparison.Ordinal))
            report.Error(ValidationCodes.UnknownLookBiome, path + ".LookBiome", $"LookBiome '{biome.LookBiome}' is not a known stock level id.");
    }

    /// <summary>
    /// Framework-generated biomes use BF_ ids and T_BF_* passages, so a T_BF_* exit can reference
    /// another BF biome's passage even though it is not in the stock catalog. Other unknown stock or
    /// passage ids are still rejected (BF0021) to catch typos.
    /// </summary>
    private static bool IsCustomBiomePassageId(string value) =>
        value.StartsWith("T_BF_", StringComparison.Ordinal) &&
        PathRules.IsIdentifier(value[2..], 2, 45);

    private static void CheckColor(int value, string name, ValidationReport report, string path)
    {
        if (value is < 0 or > 0xFFFFFF)
            report.Error(ValidationCodes.InvalidColor, path + "." + name, $"{name} must be an RGB value between 0 and 16777215.");
    }

    private static bool IsSafeMusicPath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.StartsWith('/') || value.Contains('\\') || value.Contains(':') || !value.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase))
            return false;
        return !value.Split('/').Any(s => s is "" or "." or "..");
    }
}

/// <summary>
/// Process-wide registry of biome definitions with unique ids. Registration checks identity
/// basics; full validation (files, rooms, assets) is done by <see cref="BiomeValidator"/>.
/// </summary>
public static class BiomeRegistry
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Biome> Registered = new(StringComparer.Ordinal);

    public static void Register(Biome biome)
    {
        ArgumentNullException.ThrowIfNull(biome);
        var report = new ValidationReport();
        BiomeIdentityRules.Validate(biome, report);
        if (!report.IsValid) throw new BiomeValidationException(report);
        lock (Gate)
        {
            if (Registered.ContainsKey(biome.Id))
            {
                var duplicate = new ValidationReport();
                duplicate.Error(ValidationCodes.DuplicateBiomeId, "biome:" + biome.Id, $"A biome with id '{biome.Id}' is already registered.");
                throw new BiomeValidationException(duplicate);
            }
            Registered.Add(biome.Id, biome);
        }
    }

    public static bool TryRegister(Biome biome, out ValidationReport report)
    {
        try
        {
            Register(biome);
            report = new ValidationReport();
            return true;
        }
        catch (BiomeValidationException ex)
        {
            report = ex.Report;
            return false;
        }
    }

    public static bool IsRegistered(string id)
    {
        lock (Gate) return Registered.ContainsKey(id);
    }

    public static Biome? Find(string id)
    {
        lock (Gate) return Registered.GetValueOrDefault(id);
    }

    public static IReadOnlyCollection<Biome> All
    {
        get { lock (Gate) return [.. Registered.Values]; }
    }

    public static void Clear()
    {
        lock (Gate) Registered.Clear();
    }
}
