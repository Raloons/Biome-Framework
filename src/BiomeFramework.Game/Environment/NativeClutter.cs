using BiomeFramework.Game;
using dc.level;
using HaxeProxy.Runtime;

namespace BiomeFramework.Environment;

// The level borrows a stock look (`biome` in level.json), and with it that level's clutter: barrels, bones,
// wall junk, front plants, ceiling stamps, torches with their light and sound, hanging cages. The game
// scatters it by chance, so this biome goes without. Each hook asks for the level first; every other
// level is untouched. Kept on purpose: the candles on ladders, the crows and the smoke on the ground.
internal static class NativeClutter
{
    internal static void Install()
    {
        dc.pr.Hook_Level.generateBreakableProps += Props;
        Hook_BiomeDisp._addFloorJunk += FloorJunk;
        Hook_BiomeDisp._addWallJunk += WallJunk;
        Hook_BiomeDisp.renderFrontVegetation += Plants;
        Hook_BiomeDisp.addCeilingStamps += Ceiling;
        Hook_BiomeDisp.addTorch += Torch;
        dc.level.disp.Hook_Prison.addSuspendedCage += Cage;
    }

    private static bool Ours(LevelMap? map) => map?.id?.ToString() == BiomeProfile.Current.Level;

    internal static void Props(dc.pr.Hook_Level.orig_generateBreakableProps orig, dc.pr.Level level) { if (!Ours(level.map)) orig(level); }
    internal static void FloorJunk(Hook_BiomeDisp.orig__addFloorJunk orig, BiomeDisp display, DecoZone zone, double density) { if (!Ours(display.lmap)) orig(display, zone, density); }
    internal static void WallJunk(Hook_BiomeDisp.orig__addWallJunk orig, BiomeDisp display, DecoZone zone, double density, Ref<int> relax) { if (!Ours(display.lmap)) orig(display, zone, density, relax); }
    internal static void Plants(Hook_BiomeDisp.orig_renderFrontVegetation orig, BiomeDisp display) { if (!Ours(display.lmap)) orig(display); }
    internal static void Ceiling(Hook_BiomeDisp.orig_addCeilingStamps orig, BiomeDisp display, dc.String name, double? scale, double? ratio) { if (!Ours(display.lmap)) orig(display, name, scale, ratio); }
    internal static void Torch(Hook_BiomeDisp.orig_addTorch orig, BiomeDisp display, double px, double py, dc.h2d.Tile back, Ref<bool> checkWallUsed) { if (!Ours(display.lmap)) orig(display, px, py, back, checkWallUsed); }
    internal static void Cage(dc.level.disp.Hook_Prison.orig_addSuspendedCage orig, dc.level.disp.Prison display, int px, int py, int height) { if (!Ours(display.lmap)) orig(display, px, py, height); }
}
