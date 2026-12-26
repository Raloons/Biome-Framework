using System.Text;

namespace BiomeFramework;

public enum IssueSeverity
{
    Warning,
    Error,
}

public sealed record ValidationIssue(IssueSeverity Severity, string Code, string Path, string Message)
{
    public override string ToString() =>
        $"{Severity.ToString().ToUpperInvariant()} {Code} [{Path}] {Message}";
}

/// <summary>Stable validation codes. New codes may be added; existing codes do not change meaning.</summary>
public static class ValidationCodes
{
    public const string InvalidBiomeId = "BF0001";
    public const string InvalidPassageId = "BF0002";
    public const string InvalidDisplayName = "BF0003";
    public const string InvalidPassageName = "BF0004";
    public const string InvalidRoomPrefix = "BF0005";
    public const string InvalidPicturesFolder = "BF0006";
    public const string DuplicateBiomeId = "BF0007";
    public const string InvalidMusicPath = "BF0008";
    public const string InvalidColor = "BF0009";
    public const string InvalidRoomIndexBase = "BF0010";
    public const string InvalidModVersion = "BF0011";
    public const string MissingExit = "BF0020";
    public const string UnknownExit = "BF0021";
    public const string MissingEntrance = "BF0022";
    public const string UnknownEntrance = "BF0023";
    public const string UnknownPassageBase = "BF0024";
    public const string UnknownDifficultyDonor = "BF0025";
    public const string UnknownLookBiome = "BF0026";
    public const string SelfTransition = "BF0027";
    public const string StockIdCollision = "BF0028";
    public const string EntranceSourceUnsupported = "BF0029";
    public const string EntranceDestinationInvalid = "BF0030";
    public const string InvalidEntranceUid = "BF0031";
    public const string InvalidEntranceColor = "BF0032";
    public const string ConflictingEntranceSource = "BF0033";
    public const string InvalidEntranceCondition = "BF0034";
    public const string DuplicateEntranceSource = "BF0035";
    public const string DuplicateEntranceUid = "BF0036";
    public const string InvalidPassageService = "BF0037";
    public const string DuplicatePassageService = "BF0038";

    public const string MissingFloorPattern = "BF1001";
    public const string UnsafeAssetPath = "BF1002";
    public const string MissingAsset = "BF1003";
    public const string UnsupportedAssetType = "BF1004";
    public const string InvalidPng = "BF1005";
    public const string InvalidFloorPattern = "BF1006";
    public const string MissingBackground = "BF1007";
    public const string InvalidLayer = "BF1008";
    public const string InvalidSpriteDefinition = "BF1009";
    public const string DuplicateAssetName = "BF1010";
    public const string InvalidPlacement = "BF1011";
    public const string MissingPlacementTarget = "BF1012";
    public const string PlacementOutOfBounds = "BF1013";
    public const string TooManyDecorations = "BF1014";
    public const string InvalidSkyColor = "BF1015";
    public const string InvalidDecoratorAsset = "BF1016";

    public const string InvalidRoomName = "BF2001";
    public const string MissingRooms = "BF2002";
    public const string RoomFileMissing = "BF2003";
    public const string RoomFileInvalid = "BF2004";
    public const string RoomSizeInvalid = "BF2005";
    public const string RoomRowCount = "BF2006";
    public const string RoomRowWidth = "BF2007";
    public const string RoomInvalidSymbol = "BF2008";
    public const string RoomUnsupportedCell = "BF2009";
    public const string RoomDoorInvalid = "BF2010";
    public const string RoomDoorBlocked = "BF2011";
    public const string RoomFloorLeak = "BF2012";
    public const string RoomThinFloorOnStone = "BF2013";
    public const string RoomMarkerUnsupported = "BF2014";
    public const string RoomMarkerBounds = "BF2015";
    public const string RoomMarkerInStone = "BF2016";
    public const string RoomMarkerNeedsFloor = "BF2017";
    public const string RoomMarkerTextMissing = "BF2018";
    public const string RoomMarkerInvalid = "BF2019";
    public const string RoomIndoorInvalid = "BF2020";
    public const string RoomIndoorNotAir = "BF2021";
    public const string RoomMassInvalid = "BF2022";
    public const string RoomMassNeedsStone = "BF2023";
    public const string RoomIndoorWithoutMass = "BF2024";
    public const string RoomUnsafePath = "BF2025";
    public const string RoomTooLarge = "BF2026";
    public const string RoomTypeUnsupported = "BF2027";
    public const string RoomStairInvalid = "BF2028";
    public const string RoomLadderInvalid = "BF2029";
    public const string RoomLiftInvalid = "BF2030";
    public const string RoomPlankInvalid = "BF2031";
    public const string RoomWalkDisconnected = "BF2032";
    public const string RoomReturnRouteBroken = "BF2033";
    public const string RoomUnreachablePlatform = "BF2034";
    public const string RoomLadderExperimental = "BF2035";
    public const string RoomStairMarkerMismatch = "BF2036";
    public const string RoomMarkerUnreachable = "BF2037";

    public const string NoPools = "BF2101";
    public const string NoWays = "BF2102";
    public const string EmptyPool = "BF2103";
    public const string UnknownPoolRoom = "BF2104";
    public const string RoomNotInAnyPool = "BF2105";
    public const string RoomInMultiplePools = "BF2106";
    public const string WayEmpty = "BF2107";
    public const string WayUnknownPool = "BF2108";
    public const string PoolTooSmall = "BF2109";
    public const string PoolUnused = "BF2110";
    public const string DuplicateWay = "BF2111";
    public const string DuplicatePoolRoom = "BF2112";

    public const string NoEnemies = "BF3001";
    public const string UnsupportedEnemy = "BF3002";
    public const string InvalidEnemyQuantity = "BF3003";
    public const string InvalidEnemyDifficulty = "BF3004";
    public const string InvalidEnemyCombatRooms = "BF3005";
    public const string InvalidEnemyPackSize = "BF3006";
    public const string DuplicateEnemy = "BF3007";
    public const string InvalidMobDensity = "BF3008";
    public const string EnemyCrowdEstimate = "BF3009";
    public const string EnemyCatalogMissing = "BF3010";
    public const string EnemyCatalogInvalid = "BF3011";
    public const string EnemyNotInCatalog = "BF3012";
    public const string EnemyInactive = "BF3013";
    public const string EnemyDlc = "BF3014";
    public const string EnemyNeverSpawns = "BF3015";
    public const string EnemySpawnVariance = "BF3016";

    public const string InvalidTextId = "BF4001";
    public const string InvalidTextTitle = "BF4002";
    public const string InvalidTextCaption = "BF4003";
    public const string DuplicateTextId = "BF4004";
    public const string TextWithoutMarker = "BF4005";

    public const string ProjectRootInvalid = "BF9001";
    public const string BuildError = "BF9002";
    public const string StockCatalogUnavailable = "BF9003";
    public const string FeatureFailed = "BF9004";
}

public sealed class ValidationReport
{
    private readonly List<ValidationIssue> issues = [];

    public IReadOnlyList<ValidationIssue> Issues => issues;

    public bool IsValid => !issues.Any(i => i.Severity == IssueSeverity.Error);

    public bool HasWarnings => issues.Any(i => i.Severity == IssueSeverity.Warning);

    public int ErrorCount => issues.Count(i => i.Severity == IssueSeverity.Error);

    public int WarningCount => issues.Count(i => i.Severity == IssueSeverity.Warning);

    public void Error(string code, string path, string message) =>
        issues.Add(new ValidationIssue(IssueSeverity.Error, code, path, message));

    public void Warning(string code, string path, string message) =>
        issues.Add(new ValidationIssue(IssueSeverity.Warning, code, path, message));

    public void Add(ValidationIssue issue) => issues.Add(issue);

    public void AddRange(ValidationReport other) => issues.AddRange(other.issues);

    public string Format()
    {
        if (issues.Count == 0) return "No issues.";
        var text = new StringBuilder();
        foreach (var issue in issues) text.AppendLine(issue.ToString());
        text.Append($"{ErrorCount} error(s), {WarningCount} warning(s).");
        return text.ToString();
    }
}

public sealed class BiomeValidationException : Exception
{
    public ValidationReport Report { get; }

    public BiomeValidationException(string message) : base(message)
    {
        Report = new ValidationReport();
        Report.Error(ValidationCodes.BuildError, "biome", message);
    }

    public BiomeValidationException(ValidationReport report)
        : base(report.Format())
    {
        Report = report;
    }
}
