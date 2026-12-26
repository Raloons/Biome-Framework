using BiomeFramework.Game;
using BiomeFramework.Selection;

namespace BiomeFramework.Playable;

public static class GraphPlan
{
    public sealed record Plan(string[] MainChain);
    private static readonly WayTable Table = Read();
    private static readonly RoomVariants? Variants = ReadVariants();
    public static readonly string[] Rooms = GraphPlanBuilder.AllRooms(Table, BiomeProfile.Current.RoomPrefix, Variants);

    private static WayTable Read()
    {
        using var file = typeof(GraphPlan).Assembly.GetManifestResourceStream("way.json") ?? throw new InvalidDataException("no way through the biome");
        return WayTable.ParseWayJson(file);
    }

    private static RoomVariants? ReadVariants()
    {
        using var file = typeof(GraphPlan).Assembly.GetManifestResourceStream("room-variants.json");
        return file is null ? null : RoomVariants.Parse(file);
    }

    public static Plan Build(int seed)
    {
        var plan = GraphPlanBuilder.BuildWithVariants(Table, seed, BiomeProfile.Current.RoomPrefix, Variants);
        return new(plan.Rooms);
    }

    public static Plan Build(int seed, WayTable table, RoomVariants? variants, string roomPrefix)
    {
        var plan = GraphPlanBuilder.BuildWithVariants(table, seed, roomPrefix, variants);
        return new(plan.Rooms);
    }
}
