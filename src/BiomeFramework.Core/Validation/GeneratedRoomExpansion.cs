namespace BiomeFramework;

internal enum GeneratedRoomResolutionKind
{
    Unknown,
    Authored,
    GeneratedLogical,
    GeneratedVariant,
}

internal sealed class GeneratedRoomTarget
{
    public required string RequestedName { get; init; }
    public required GeneratedRoomResolutionKind Kind { get; init; }
    public required IReadOnlyList<ResolvedRoom> Rooms { get; init; }

    public bool IsKnown => Kind != GeneratedRoomResolutionKind.Unknown;
    public bool IsLogicalGenerated => Kind == GeneratedRoomResolutionKind.GeneratedLogical;
    public bool IsSingleResolvedRoom =>
        Rooms.Count == 1 && Kind is GeneratedRoomResolutionKind.Authored or GeneratedRoomResolutionKind.GeneratedVariant;
    public ResolvedRoom? SingleRoom => IsSingleResolvedRoom ? Rooms[0] : null;
}

internal static class GeneratedRoomExpansion
{
    public static GeneratedRoomTarget Resolve(BiomeValidationContext context, string? roomName) =>
        Resolve(context.Biome, context.Rooms, context.RoomByName, roomName);

    public static GeneratedRoomTarget Resolve(ResolvedBiome resolved, string? roomName) =>
        Resolve(resolved.Biome, resolved.Rooms, resolved.RoomByName, roomName);

    public static GeneratedRoomTarget Resolve(
        Biome biome,
        IReadOnlyList<ResolvedRoom> rooms,
        IReadOnlyDictionary<string, ResolvedRoom> roomByName,
        string? roomName)
    {
        string name = roomName ?? "";
        if (name.Length == 0)
            return new GeneratedRoomTarget
            {
                RequestedName = name,
                Kind = GeneratedRoomResolutionKind.Unknown,
                Rooms = [],
            };

        // Logical generated names must be classified before RoomByName lookup: variant 0 uses the
        // logical local name, so a dictionary hit alone would silently target only variant 0.
        if (biome.IsGeneratedRoom(name))
        {
            var variants = rooms
                .Where(room => room.GeneratedKind != GeneratedRoomKind.None &&
                               string.Equals(room.LogicalRoomName, name, StringComparison.Ordinal))
                .OrderBy(room => room.VariantIndex)
                .ThenBy(room => room.Name, StringComparer.Ordinal)
                .ToArray();
            return new GeneratedRoomTarget
            {
                RequestedName = name,
                Kind = GeneratedRoomResolutionKind.GeneratedLogical,
                Rooms = variants,
            };
        }

        if (biome.Rooms.Any(room => string.Equals(room.Name, name, StringComparison.Ordinal)))
        {
            if (roomByName.TryGetValue(name, out var authored) && authored.GeneratedKind == GeneratedRoomKind.None)
                return new GeneratedRoomTarget
                {
                    RequestedName = name,
                    Kind = GeneratedRoomResolutionKind.Authored,
                    Rooms = [authored],
                };
            // Declared authored room whose template failed validation: keep the target known but
            // unresolved so callers can suppress duplicate diagnostics for the core room failure.
            return new GeneratedRoomTarget
            {
                RequestedName = name,
                Kind = GeneratedRoomResolutionKind.Authored,
                Rooms = [],
            };
        }

        if (roomByName.TryGetValue(name, out var exact) && exact.GeneratedKind != GeneratedRoomKind.None)
            return new GeneratedRoomTarget
            {
                RequestedName = name,
                Kind = GeneratedRoomResolutionKind.GeneratedVariant,
                Rooms = [exact],
            };

        return new GeneratedRoomTarget
        {
            RequestedName = name,
            Kind = GeneratedRoomResolutionKind.Unknown,
            Rooms = [],
        };
    }

    public static string UnsupportedCoordinateMessage(string what, GeneratedRoomTarget target)
    {
        string? example = target.Rooms.FirstOrDefault(room => room.VariantIndex > 0)?.Name;
        string hint = example is null
            ? "Target an authored room or a concrete generated variant name instead."
            : $"Target an authored room or a concrete variant name such as '{example}' instead.";
        return $"{what} targets logical generated room '{target.RequestedName}', whose variants differ in geometry; " +
               $"coordinate-fixed declarations cannot target a logical generated room. {hint}";
    }
}
