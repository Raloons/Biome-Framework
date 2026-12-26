namespace BiomeFramework.Playable;

internal static class OutdoorPolicy
{
    // CDB level@flagsProps.genFlags, NOT level.RoomFlag or CDB room.flags.
    // Stock Astrolab: Outside | DisableTopCollExt | DisableBottomCollExt | EmptySideCols.
    // Keep room-row NoFlip=4 and existing link constraints.
    internal const int GenerationFlags = 1 | 4 | 8 | 512;
}
