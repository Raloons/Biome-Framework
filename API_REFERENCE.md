# API Reference

This document contains examples of how the Biome Framework API can be used. For individual function definitions and arguments, see the [API Dictionary](API_DICTIONARY.md).

## Example Biome

```csharp
using BiomeFramework;

public static class BiomeDefinition
{
    public static Biome Create()
    {
        var biome = new Biome("BF_ExampleBiome") {
            DisplayName = "Example Biome",
            FloorPattern = "assets/floor.png",
            Background = "assets/background.png",
            EnemyCatalog = "data/enemy-catalog.json"
        };

        biome.UsePhysicalEntrance("PrisonStart");
        biome.ConnectTo("T_Courtyard");

        biome.AddRoom("Entrance", "rooms/entrance.json");
        biome.AddRoom("Courtyard", "rooms/courtyard.json");
        biome.AddRoom("Hall", "rooms/hall.json");
        biome.AddRoom("Exit", "rooms/exit.json");

        biome.AddPool("start", "Entrance");
        biome.AddPool("combat", "Courtyard", "Hall");
        biome.AddPool("end", "Exit");
        biome.AddWay("start", "combat", "end");

        biome.AddEnemy("Zombie", quantityFactor: 1);
        biome.AddText("starter.notice", "Welcome", "Enjoy the test!");

        biome.AddReward(RewardKind.PowerScroll, "Hall", column: 16, row: 17);
        biome.AddRewardRule(RewardKind.DualStatScroll,
            minCount: 1, maxCount: 1, roomPools: ["combat"]);

        return biome;
    }
}
```

This defines a biome accessible from Prisoners' Quarters, with an entrance, one of two combat rooms, an exit, enemies, scrolls and examinable text. The biome exits into the passage to Promenade.

## Entrances & Exits

```csharp
biome.UsePhysicalEntrance("PrisonStart");
biome.ConnectTo("T_Courtyard");
```

`UsePhysicalEntrance()` determines where the biome can be entered from, while `ConnectTo()` determines where its exit leads.

Multiple physical entrances can be registered for the same biome.

```csharp
biome.UsePhysicalEntrance("PrisonStart");
biome.AddPhysicalEntrance("PrisonCourtyard");
```

This makes the biome accessible from both Prisoners' Quarters and Promenade.

## Rooms, Pools & Ways

```csharp
biome.AddRoom("Hall", "rooms/hall.json");
biome.AddRoom("Courtyard", "rooms/courtyard.json");

biome.AddPool("combat", "Hall", "Courtyard");
biome.AddWay("start", "combat", "end");
```

Rooms define individual layouts, pools contain collections of rooms, and ways define the order in which pools are visited.

Reusing a pool within a way allows multiple rooms from that pool to appear in one run.

```csharp
biome.AddWay("start", "combat", "combat", "end");
```

## Room Format

Room layouts use JSON files containing a grid of 24x24 pixel cells.

| Property | Definition |
| --- | --- |
| `width` | Width of the room in cells. |
| `height` | Height of the room in cells. |
| `west` | Western door's floor row. |
| `east` | Eastern door's floor row. |
| `rows` | The room's collision layout. |
| `markers` | Objects and interactive elements within the room. |

Room dimensions must be between 16 and 200 cells. Every row must match the room's width.

Doorways require a 5x5 opening above the floor, with eight solid floor cells at each edge. The bottom row and edges below the doors must be solid. Both doors must be connected by a walkable path.

The supported terrain symbols can be found under [Room Mapping](README.md#room-mapping).

## Enemies & Rewards

```csharp
biome.AddEnemy("Zombie", quantityFactor: 1);

biome.AddReward(
    RewardKind.PowerScroll, "Hall",
    column: 16, row: 17
);

biome.AddRewardRule(
    RewardKind.DualStatScroll,
    minCount: 1, maxCount: 1,
    roomPools: ["combat"]
);
```

Enemies are defined at biome level using the enemy catalog.

Rewards can either be placed at specific coordinates or distributed using rules. Fixed rewards only appear if their associated room is selected.

`RewardKind` represents a built-in reward category. Not every category has native spawning support yet.

## Examinable Text

```csharp
biome.AddText(
    "starter.notice",
    "Welcome",
    "Watch your step."
);
```

The text ID corresponds to the `customId` of an `Examinable` marker within a room.

## Artwork

```csharp
FloorPattern = "assets/floor.png",
Background = "assets/background.png"
```

Artwork paths are relative to the biome project.

- Images must be 8-bit, non-interlaced PNGs, up to 2048x2048 pixels
- Floor patterns must be opaque, with dimensions that are multiples of 24
- BF supports up to 16 background layers
- Picture and animation placement use pixel coordinates
- Tile and floor placement use cell coordinates
- Custom tile artwork does not modify collision

For additional functions, arguments and CLI commands, see the [API Dictionary](API_DICTIONARY.md).