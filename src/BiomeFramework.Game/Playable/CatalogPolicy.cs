namespace BiomeFramework.Playable;

/// <summary>
/// Pure native-integration gates mirrored from the research-backed registration contract:
/// the game reads CDBManager_Override exactly twice; the factory must only accept the final
/// projected level row, and save/load admission must wait for that final catalog.
/// </summary>
internal static class CatalogPolicy
{
    public const int RequiredProjections = 2;

    internal static bool IsCatalogReady(bool enabled, int projections, bool hasLevelRow, bool hasPassageRow) =>
        enabled && projections == RequiredProjections && hasLevelRow && hasPassageRow;

    internal static bool IsCurrentFactoryRow(bool catalogReady, nint rowPointer, nint currentRowPointer) =>
        catalogReady && rowPointer != 0 && rowPointer == currentRowPointer;

    internal static bool IsExpectedGenerationFlags(string? rowId, string levelId, int actual, int expected) =>
        rowId != levelId || actual == expected;
}
