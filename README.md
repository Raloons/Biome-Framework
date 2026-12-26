# Dead Cells Biome Framework

**Dead Cells Biome Framework** (referred to as BF) is an SDK that allows modders to create custom biomes for Dead Cells much more easily than from scratch.

When making a biome, a game modder needs to know how Dead Cells registers biomes, how rooms are connected, how terrain is generated, how transition gates are made and implemented, and so on. This framework eases that by automating technical work, turning all that hard work into simple code that Dead Cells can actually use.

# Requirements
- **.NET 10.0 SDK**
- **Dead Cells Core Modding (DCCM)**
- **DCCM MDK / DCCMTool** — required for compiling & building `.pak` files. Set `DCCM_MDK_ROOT` to your `Dead Cells/coremod/core/mdk`.

There are **three main parts** of Biome Framework:

- `BiomeFramework.Core` - manages the biome's API, room validation, graphics, generation and packaging.
- `BiomeFramework.Cli` - manages the commands developers use to make and manage biome projects.
- `BiomeFramework.Game` - contains code that gets compiled into the mods that actually run in Dead Cells.

There's also `BiomeFramework.Tests`, which does, well, tests, making sure the logic is correct.

Splitting everything up allows developers to do most of their work without launching Dead Cells over and over every five minutes.

## Setting Up

Open PowerShell in the BF folder (the one with `biome.cmd`) and do the following:

1) Run the `setup.ps1` file (or if you are in PowerShell, run `.\setup.ps1`). 

That's it.

This creates your project next to the BF folder. You will have to give a little input, but it's really simple.

## Project Structure

There are a few important files in your newly created project:

- `BiomeDefinition.cs` - defines your biome.
- `biome.project.json` - contains your project's metadata.
- `rooms/` - contains the layouts of your rooms.
- `assets/` - contains your textures, backgrounds and other graphics.
- `data/` - contains additional biome data.

Most of your work will be done in `BiomeDefinition.cs`, `rooms/` and `assets/`.

## Creating a Biome

Instead of defining a whole map, BF allows developers to make individual rooms and organize them into collections called **pools**. BF then selects and connects pools to generate a biome.

For example:

```csharp
biome.AddRoom("Entrance", "rooms/entrance.json");
biome.AddRoom("Courtyard", "rooms/courtyard.json");
biome.AddRoom("Hall", "rooms/hall.json");
biome.AddRoom("Exit", "rooms/exit.json");

biome.AddPool("start", "Entrance");
biome.AddPool("combat", "Courtyard", "Hall");
biome.AddPool("end", "Exit");

biome.AddWay("start", "combat", "end");
```

This generates an entrance, either Courtyard or Hall, and an exit.

Want both combat rooms? Just add another `combat` pool visit to `AddWay()`.

BF handles the room selection and connections for you.

## Room Mapping

Rooms are made using JSON files. Each character in a room's layout represents one 24x24 pixel cell. 
BF uses JSON room templates to define the layout of individual rooms. These can be written manually or generated using external tools. Biome Framework is not completely procedural, only somewhat with which rooms come into play.

| Symbol | What it does |
| --- | --- |
| `.` | Empty space |
| `#` | Solid terrain |
| `=` | One-way platform |
| `H` | Ladder (experimental) |
| `/` | Right-facing staircase |
| `\` | Left-facing staircase (written as `\\` in JSON) |

Rooms can be anywhere from 16 to 200 cells in width and height. All rows must match the defined room width.

The symbols determine collision, not what the terrain actually looks like. Textures, decorations, traps, moving platforms and other objects are handled separately.

BF also supports importing and exporting rooms through Tiled using TMX files. Compatible tilesets must be supplied separately.

See the [API Reference](API_REFERENCE.md) for room requirements and examples.

## Artwork

For biomes, an entire terrain tileset is not necessary. Give Biome Framework a simple image, such as a 24x24 pixel floor texture, and it will generate a 2048x2048 texture containing different terrain pieces, shading, edges, platforms, ladders and stairs. Pretty nice.

BF also supports custom backgrounds (and up to 16 layers in those! wow!), animated decorations, particles, materials and individual tiles.

## Previewing Your Biome

Run these commands from your biome project folder:

```powershell
.\biome.cmd validate
.\biome.cmd preview --seed 7
```

Open `preview/index.html` to see what your biome looks like without having to launch Dead Cells.

Change the seed to preview different room selections.

## Building & Installing

For an offline build:

```powershell
.\biome.cmd build --no-tools
```

For a playable mod:

```powershell
.\biome.cmd package --compile --require-tools
.\biome.cmd stage --mods-root "PATH_TO_MODS"
```

Replace `PATH_TO_MODS` with your Dead Cells `coremod/mods` folder.

The MDK must be configured, and the game process must have `BIOME_FRAMEWORK_ENABLE=1` in its environment. The setup script can configure these for your current PowerShell session.

Staging overwrites matching mod files. Use a test installation and back up your saves.

## Current Limitations

BF is still in its VERY VERY VERY VERY VERY early stages, I cranked this all out one day before release because I wanted to share with the world, so expect a few issues.
The current issues I know:
- Physical entrances may (and often do) generate earlier than intended
- Challenge rifts can appear inside boss arenas
- Blue bars do not spawn when in custom boss fights (like the bars at Concierge or HoTK)

Custom biomes, boss fights and progression back into vanilla biomes have been tested in-game.

## Documentation

- [API Reference](API_REFERENCE.md) - explanations and examples of how to use BF.
- [API Dictionary](API_DICTIONARY.md) - available functions, arguments and commands.