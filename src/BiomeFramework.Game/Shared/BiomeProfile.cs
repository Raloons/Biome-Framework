using System.Text.Json;

namespace BiomeFramework.Game;

public sealed record EntranceSpec(string Source, string Destination, string Uid, int Color, string Condition);

public sealed record BiomeProfile(
    string Level,
    string Passage,
    string Name,
    string PassageName,
    string Exit,
    string RoomPrefix,
    string Pictures,
    string Entrance,
    string PassageBase,
    string DifficultyDonor,
    string LookBiome,
    string EntranceMode = "logical",
    string EntranceUid = "",
    int EntranceColor = 0x8B2BE2,
    string EntranceCondition = "Always",
    EntranceSpec[]? Entrances = null,
    PassageServiceSpec[]? PassageServices = null)
{
    public static readonly BiomeProfile Current = Read();

    private static BiomeProfile Read()
    {
        using var file = typeof(BiomeProfile).Assembly.GetManifestResourceStream("biome.json")
            ?? throw new InvalidDataException("biome.json is missing");
        var profile = JsonSerializer.Deserialize<BiomeProfile>(file, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (profile is null ||
            new[] { profile.Level, profile.Passage, profile.Name, profile.PassageName, profile.Exit, profile.RoomPrefix, profile.Pictures, profile.Entrance, profile.PassageBase, profile.DifficultyDonor, profile.LookBiome }
                .Any(string.IsNullOrWhiteSpace) ||
            !profile.Pictures.EndsWith('/'))
            throw new InvalidDataException("biome.json is not complete");
        if (profile.Entrances is { } entrances)
        {
            if (entrances.Length == 0 || entrances.Any(e => e is null || string.IsNullOrWhiteSpace(e.Source) ||
                    string.IsNullOrWhiteSpace(e.Destination) || string.IsNullOrWhiteSpace(e.Uid) ||
                    string.IsNullOrWhiteSpace(e.Condition) || e.Color is < 0 or > 0xFFFFFF))
                throw new InvalidDataException("biome.json entrances are incomplete");
        }
        if (profile.PassageServices is { } services &&
            services.Any(s => s is null || string.IsNullOrWhiteSpace(s.Template) || string.IsNullOrWhiteSpace(s.Uid)))
            throw new InvalidDataException("biome.json passage services are incomplete");
        return profile;
    }
}
