# API Dictionary

A list of what BF's functions do. These are the function names, not the full argument lists. Most are called on `biome` in `BiomeDefinition.cs`. See [API Reference](API_REFERENCE.md) for examples and links to the definitions.

## Biome setup

| Function | What it does |
| --- | --- |
| `new Biome(id)` | Creates a biome with its own ID. |
| `UsePhysicalEntrance()` | Sets the main physical entrance near the stock main exit (defaults to Prisoners' Quarters). |
| `AddPhysicalEntrance()` | Adds another physical entrance from a different supported source. |
| `ConnectFrom()` | Adds a logical connection from a stock level, without creating an actual door. |
| `ConnectTo()` | Sets the level or passage reached after exiting the biome. |
| `UsePassageServices()` | Chooses passage services: Collector, Fountain, Shop, or none. |
| `ResetPassageServices()` | Restores the default Collector and Fountain. |
| `ResolvePassageServices()` | Returns the service rooms that will be used in the passage. |
| `EntranceUidFor()` | Returns the explicit or generated UID for an entrance. |

Entrances are placed before the first reachable vanilla exit; BF skips the door if no anchor is found. The corrected late placement still needs native verification.

## Rooms & Routes

| Function | What it does |
| --- | --- |
| `AddRoom()` | Registers a named room from a JSON template. |
| `AddPool()` | Creates a collection of rooms which can be chosen from. |
| `AddWay()` | Sets a possible order in which the pools will be visited. |
| `AddRoute()` | Defines a more advanced route using a route builder or route definition. |
| `SetRoomWeight()` | Changes how likely a room is to be chosen from a pool. |
| `SetRoomWeights()` | Changes several room weights in a pool at once. |
| `GetRoomWeights()` | Returns a copy of a pool's configured weights, or null. |
| `BuildWayTable()` | Returns the biome's room pools and possible ways. |
| `BuildRouteWayTable()` | Returns the room selection table derived from route configuration. |
| `PlanRoute()` | Returns the planned route for a given seed. |
| `Select()` | Returns the rooms and way chosen for a given seed. |
| `Variety()` | Returns the number of possible room sequences. |

A pool contains room names. A way contains pool names.

## Procedural Rooms

| Function | What it does |
| --- | --- |
| `AddProceduralRoom()` | Registers a room whose geometry is generated from rules. |
| `AddHybridRoom()` | Registers a room that combines handmade and generated geometry. |
| `IsGeneratedRoom()` | Checks if a room is procedural or hybrid. |
| `VariantRoomIds()` | Gets the room IDs of the variants of a generated room. |
| `Biome.VariantRoomName()` | Gets the name of a particular generated room variant. |
| `SelectWithVariants()` | Selects a run and resolves the generated room variants. |
| `PreviewProceduralRoom()` | Generates a preview of one procedural room variant. |
| `PreviewHybridRoom()` | Generates a preview of one hybrid room variant from its source template. |
| `PreviewRoom()` | Previews either type of generated room. |
| `PreviewRoomJson()` | Returns the preview of a generated room as JSON. |
| `TryPreviewRoom()` | Attempts to preview a room and returns the outcome and validation report. |

## Graphics & Particles

| Function | What it does |
| --- | --- |
| `AddPicture()` | Registers a static image. |
| `PlacePicture()` | Places a registered image at a position inside a room. |
| `PlacePictureOnFloor()` | Anchors a registered image to a specified solid floor cell. |
| `AddMoving()` | Registers a sprite sheet with frame dimensions and animation speed. |
| `PlaceMoving()` | Places a registered animated decoration in a room (no moving collision). |
| `AddDrop()` | Registers a falling visual particle sprite, not loot. |
| `PlaceDrop()` | Places an emitter with a width, fall distance, particle count and lifetime. |
| `AddBackgroundLayer()` | Adds a background layer with its own parallax and drift. |

Note: `AddMovingPlatform()` and `PlaceMovingPlatform()` don't exist. `AddMoving()` is for sprite sheet animations, not platforms. Elevators and pressure plates are made using [room markers](API_REFERENCE.md#room-files--artwork).

## Tiles & Decorations

| Function | What it does |
| --- | --- |
| `AddTile()` | Registers a custom tile texture. |
| `AddMaterial()` | Registers terrain graphics with deterministic texture variants. |
| `PaintTile()` | Applies a tile to a specified cell or region. |
| `PaintMaterial()` | Applies a material to a specified cell or region. |
| `FillRoomMaterial()` | Applies a material to matching terrain cells throughout a room. |
| `UseMaterialForRole()` | Uses a material for a particular terrain role throughout the biome. |
| `AddDecoration()` | Defines a decoration with variants and appearance settings. |
| `AddDecorationRule()` | Controls where decorations are placed automatically. |
| `PlaceDecoration()` | Places a specific decoration in a room. |
| `AddDecorationRegion()` | Defines an area for decoration rules to target. |
| `AddObjectType()` | Registers a decoration object type, such as Examinable. |
| `DecorationObjectType.Examinable()` | Creates an examinable object type tied to a text ID. |
| `DecorationObjectType.MetadataOnly()` | Creates an object type for an external runtime. |

Painting tiles or materials changes how the terrain looks, not its collision.

## Enemies & Hazards

| Function | What it does |
| --- | --- |
| `AddEnemy()` | Adds a stock enemy spawn rule to the biome. |
| `AddEnemyPool()` | Defines a weighted collection of enemies for the biome. |
| `AddRoomEnemyPool()` | Defines a weighted collection of enemies for specific rooms or room pools. |
| `PlaceEnemy()` | Adds a spawn for an enemy at a particular room cell. |
| `AddEnemySpawnRule()` | Controls generated enemy placement, counts and difficulty. |
| `AddEliteEncounter()` | Configures elite encounters, including their chance of appearing. |
| `AddGuaranteedEncounter()` | Configures a required enemy encounter. |
| `AddEnemyComposition()` | Defines desired enemy group composition (planning only). |
| `ExcludeEnemySpawnRegion()` | Marks a region where enemies must not be spawned by the SDK's placement planner. |
| `AddHazard()` | Adds a supported native trap at a room cell rectangle. |
| `AddHazardRule()` | Defines rules for generating traps automatically. |

Certain enemy rules only generate planning data. Supported hazards are `UnstablePF`, `Spikes` and `LightningWall`.

## Rewards

| Function | What it does |
| --- | --- |
| `ConfigureRewards()` | Configures placements and rules using RewardOptions (defaults on). |
| `EnableDefaultRewards()` | Enables or disables default reward distribution. |
| `AddReward()` | Adds a reward to a room, optionally at a specified cell. |
| `AddRewardPlacement()` | Adds a reward using a placement definition. |
| `AddRewardRule()` | Controls how rewards are distributed based on counts, chance and difficulty. |
| `AssignRewardRoom()` | Marks a special reward room, such as a shop (planning only). |
| `SetRewardLevelFields()` | Sets supported native reward fields on the level. |

Native reward support varies by reward type. Assigning a special room role doesn't create a working shop or Challenge Rift.

## Atmosphere, Gameplay & Encounters

| Function | What it does |
| --- | --- |
| `AddAtmosphere()` | Adds weather, lighting, music or ambient sound configuration. |
| `AddText()` | Registers a notice title and caption by the marker's text ID. |
| `AddGameplay()` | Defines gameplay changes for an external runtime. |
| `AddEncounter()` | Defines an encounter for an external runtime. |
| `AddBossArena()` | Configures a native boss spawn and temporary arena barriers. |

The previous native boss run verified spawning, health bar, barriers and progression. The current AI activation correction awaits a native retest.

## Validation & Registry

| Function | What it does |
| --- | --- |
| `Validate()` | Checks the biome's configuration, rooms, assets and other requirements. |
| `BiomeRegistry.Register()` | Registers the biome after checking its identity and connections. |
| `BiomeRegistry.TryRegister()` | Attempts registration and returns a report rather than throwing for validation errors. |
| `BiomeRegistry.IsRegistered()` | Checks if a biome ID is registered. |
| `BiomeRegistry.Find()` | Gets a registered biome by its ID. |
| `BiomeRegistry.Clear()` | Clears the in-memory registry (for tools and tests). |

## RouteBuilder

| Function | What it does |
| --- | --- |
| `Room()` | Adds a specific room to a route. |
| `Entrance()` | Adds a room designated as the entrance. |
| `Landmark()` | Adds a landmark room. |
| `Exit()` | Adds a room designated as the exit. |
| `Pool()` | Chooses rooms from a pool with a configurable minimum and maximum. |
| `Rooms()` | Chooses rooms from a supplied list. |
| `OptionalRoom()` | Adds a room that is included according to a probability. |
| `OptionalPool()` | Adds a pool that is included according to a probability. |
| `OptionalRooms()` | Adds a list of rooms that can be included according to a probability. |
| `Branch()` | Adds a branch with a chosen branch type. |
| `OptionalBranch()` | Adds an optional path which rejoins the route. |
| `AlternateExitBranch()` | Adds a path with its own exit. |
| `DeadEndBranch()` | Describes a dead-end path (planning only). |
| `ReconnectBranch()` | Describes a path reconnecting later in the route (planning only). |

These functions are used inside `AddRoute()`. The branch functions that compile to native room selections produce alternative linear routes.

## RewardOptions

| Function | What it does |
| --- | --- |
| `AddPlacement()` | Adds a reward placement definition. |
| `AddReward()` | Adds an individual room reward. |
| `AddRule()` | Adds a reward distribution rule. |
| `AssignRoom()` | Marks a special reward room. |
| `SetLevelFields()` | Sets the native reward level fields. |

These are used inside `ConfigureRewards()`. `UseDefaults` is a property, not a function.

## RoomRegion

| Function | What it does |
| --- | --- |
| `RoomRegion.Cell()` | Defines a region covering a single cell. |
| `RoomRegion.FromInclusive()` | Creates a rectangular region from inclusive corner coordinates. |
| `Contains()` | Checks if a cell falls inside that region. |

These helpers describe rectangular cell regions, for example in a hybrid room definition.

## Other SDK Methods

| Function | What it does |
| --- | --- |
| `RoomTemplateLoader.TryParse()` | Reads room JSON into a room template or reports a parsing error. |
| `RoomTemplateLoader.Serialize()` | Writes a room template to JSON. |
| `EntranceAdapters.IsSupportedSource()` | Checks if a stock source has a physical entrance adapter. |
| `EntranceAdapters.UnsupportedReason()` | Returns why a source does not have a supported adapter. |
| `EntranceAdapters.Classify()` | Distinguishes supported, unsupported stock and unknown source IDs. |
| `EntranceAdapters.FindSource()` | Returns the matching supported source's information. |
| `EntranceAdapters.SuggestSource()` | Suggests a known source ID for a supplied name. |
| `EntranceAdapters.DefaultUid()` | Generates the default UID for a biome entrance. |
| `EnemyExtensionRegistry.Register()` | Registers a provider of external enemy types. |
| `EnemyExtensionRegistry.TryResolve()` | Looks up a mob type from external providers. |
| `EnemyExtensionRegistry.Unregister()` | Removes an external enemy type provider. |
| `EnemyExtensionRegistry.Clear()` | Clears external enemy type providers. |
| `RewardKinds.IsSpecialRoom()` | Checks if a reward kind is a special room role. |
| `BiomeCompiler.Validate()` | Validates the biome and its project. |
| `BiomeCompiler.CreateFiles()` | Generates build files in memory. |
| `BiomeCompiler.Build()` | Generates and writes the build, optionally compiling mods. |
| `BiomePackager.ZipBuildDirectory()` | Creates deterministic ZIP bytes from a build. |
| `BiomeStager.Stage()` | Copies compiled mods and paks and generates the installed Content descriptor. |

For working with the SDK directly. External enemy providers describe enemy types; registering a provider doesn't implement new AI.

## Biome Properties

These are properties, not functions. Set them on the biome unless marked read-only.

| Property | What it does |
| --- | --- |
| `Id` | The biome's ID, set when it is created (read-only). |
| `DisplayName` | The name players see. |
| `PassageId / PassageName` | The ID and name of the biome's transition level. |
| `RoomPrefix` | The prefix for the biome's generated room IDs. |
| `PicturesFolder` | The output folder prefix for biome graphics. |
| `FloorPattern / Background` | Paths to the floor texture pattern and background image. |
| `Sky / SkyTop / SkyBottom` | A sky image or the colors used to generate the sky. |
| `MusicIntro / MusicLoop` | The music paths used in the level. |
| `Entrance` | The primary physical entrance configuration. |
| `EntranceFrom / Exit` | The configured incoming and outgoing connections (read-only). |
| `EnemyCatalog` | Path to the project's enemy planning catalog. |
| `PassageBase` | The stock passage used as the basis for the new passage. |
| `DifficultyDonor / LookBiome` | Stock biomes used for difficulty and visual defaults. |
| `DoorColor / ZDoorColor` | Door colors. |
| `ViewerColor / LoadingColor / LoadingDescColor / ChromaColor` | Presentation colors. |
| `MobDensity` | The biome's native enemy density setting. |
| `RoomIndexBase` | Base index for the generated room rows. |
| `ModVersion / DccmVersion` | The mod's version and targeted DCCM version. |
| `BiomeRegistry.All` | The currently registered biomes (read-only). |

## CLI Commands

These are commands used in a terminal, not in the C# definition.

| Command | What it does |
| --- | --- |
| `biome new` | Creates a new biome project from a template. |
| `biome validate` | Checks the project's configuration, rooms and assets. |
| `biome build` | Generates the build and normally a ZIP package; compiling game DLLs is optional. |
| `biome inspect` | Displays information about the biome, rooms and room selection. |
| `biome preview` | Generates an offline visual and text preview of the biome. |
| `biome export-room` | Exports an authored room as a Tiled TMX file or JSON. |
| `biome import-room` | Converts a Tiled TMX to room JSON, without registering it. |
| `biome test` | Runs the project's supported automated checks. |
| `biome package` | Creates the distributable mod package and checks reproducibility by default. |
| `biome stage` | Stages the compiled mods and paks and generates the Content descriptor. |
| `biome entrances` | Lists supported physical entrance source IDs. |
| `biome markers` | Lists supported room markers. |
| `biome traps` | Lists supported hazards. |
| `biome features` | Lists the framework's features. |
| `biome list / biome inventory` | Lists available SDK capabilities and catalogs, or project content. |
| `biome list capabilities` | Lists the built-in SDK capabilities and their status. |
| `biome help` | Displays help for the CLI. |

The SDK also supports the `biome list entrances`, `biome list markers`, `biome list traps`, `biome list features`, `biome list all` and `biome list inventory` aliases.
`biome build --compile --require-tools --stage-mods <mods-dir>` builds and stages automatically.
For an existing build, use `biome stage --build-dir <build-dir> --mods-root <mods-dir>` from the SDK.
