using System.Text;
using System.Text.Json.Nodes;

namespace BiomeFramework;

public interface IBiomeFeature
{
    string Name { get; }
}

public interface IBiomeValidationFeature : IBiomeFeature
{
    void Validate(BiomeValidationContext context);
}

public interface IBiomeArtifactFeature : IBiomeFeature
{
    void EmitArtifacts(BiomeArtifactContext context);
}

public sealed class BiomeValidationContext
{
    private readonly Dictionary<string, int> plannedPictures = new(StringComparer.Ordinal);

    public required Biome Biome { get; init; }
    public required string ProjectRoot { get; init; }
    public required IReadOnlyList<ResolvedRoom> Rooms { get; init; }
    public required IReadOnlyDictionary<string, ResolvedRoom> RoomByName { get; init; }
    public required ValidationReport Report { get; init; }

    /// <summary>
    /// Plan pictures already used by a resolved room plus pictures reserved by earlier feature
    /// validators. All picture-emitting features share this per-room 64-picture budget so combined
    /// contributions cannot exceed the runtime plan limit.
    /// </summary>
    internal int PictureUsage(ResolvedRoom room) =>
        room.Pictures.Count + room.Indoors.Length + plannedPictures.GetValueOrDefault(room.Name);

    internal void ReservePictures(ResolvedRoom room, int count)
    {
        if (count <= 0) return;
        plannedPictures[room.Name] = plannedPictures.GetValueOrDefault(room.Name) + count;
    }
}

public sealed record PlanPictureContribution(
    string File,
    int X,
    int Y,
    int Width,
    int Height,
    double Rate = 1,
    double Size = 1,
    string Depth = "room",
    double Alpha = 1,
    double Pulse = 0);

public sealed class BiomeArtifactContext
{
    public required ResolvedBiome Resolved { get; init; }

    internal Dictionary<string, byte[]> Files { get; init; } = new(StringComparer.Ordinal);
    internal HashSet<string> ReservedPaths { get; init; } = new(StringComparer.Ordinal);
    internal Dictionary<string, List<PlanPictureContribution>> PlanPictures { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, JsonNode?> PlanExtensions { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, JsonNode?> GenerationExtensions { get; } = new(StringComparer.Ordinal);
    internal List<KeyValuePair<string, JsonNode?>> LevelFields { get; } = [];

    public string PicturesFolder => Resolved.Biome.PicturesFolder;

    public void Put(string path, byte[] bytes)
    {
        string normalized = Normalize(path);
        if (Files.TryGetValue(normalized, out var existing))
        {
            if (!existing.AsSpan().SequenceEqual(bytes))
                throw new InvalidOperationException($"Artifact '{normalized}' is already present with different content.");
            return;
        }
        if (ReservedPaths.Contains(normalized))
            throw new InvalidOperationException($"Artifact '{normalized}' is reserved for the compiler's base output.");
        Files[normalized] = bytes;
    }

    public void PutText(string path, string text) =>
        Put(path, Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n")));

    public void PutPlanAsset(string fileName, byte[] bytes)
    {
        if (!IsSimpleFileName(fileName))
            throw new ArgumentException($"Plan asset name '{fileName}' must be a single safe file name.", nameof(fileName));
        Put("plan/" + PicturesFolder + fileName, bytes);
    }

    public void PutPlanTextAsset(string fileName, string text) =>
        PutPlanAsset(fileName, Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n")));

    public void AddPlanPicture(string roomName, string fileName, int x, int y, int width, int height,
        double rate = 1, double size = 1, string depth = "room", double alpha = 1, double pulse = 0)
    {
        if (!Resolved.RoomByName.TryGetValue(roomName, out var room))
            throw new ArgumentException($"Plan picture targets unknown room '{roomName}'.", nameof(roomName));
        if (!IsSimpleFileName(fileName))
            throw new ArgumentException($"Plan picture file '{fileName}' must be a single safe file name.", nameof(fileName));
        if (!Files.ContainsKey("plan/" + PicturesFolder + fileName))
            throw new InvalidOperationException($"Plan picture asset '{PicturesFolder}{fileName}' has not been written with PutPlanAsset.");
        if (!PlanPictures.TryGetValue(roomName, out var list)) PlanPictures[roomName] = list = [];
        int existing = room.Pictures.Count + room.Indoors.Length + list.Count;
        if (existing + 1 > 64)
            throw new InvalidOperationException(
                $"Room '{roomName}' already has {existing} plan picture(s); adding '{fileName}' would exceed the 64-picture plan limit.");
        list.Add(new PlanPictureContribution(PicturesFolder + fileName, x, y, width, height, rate, size, depth, alpha, pulse));
    }

    public void AddPlanExtension(string key, JsonNode? value)
    {
        ValidateKey(key, nameof(key));
        if (!PlanExtensions.TryAdd(key, value))
            throw new InvalidOperationException($"Plan extension '{key}' was already added.");
    }

    public void AddGenerationExtension(string key, JsonNode? value)
    {
        ValidateKey(key, nameof(key));
        if (!GenerationExtensions.TryAdd(key, value))
            throw new InvalidOperationException($"Generation extension '{key}' was already added.");
    }

    public void AddLevelField(string key, JsonNode? value)
    {
        ValidateKey(key, nameof(key));
        if (LevelFields.Any(f => f.Key == key))
            throw new InvalidOperationException($"Level field '{key}' was already added.");
        LevelFields.Add(new(key, value));
    }

    private static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Artifact path is empty.", nameof(path));
        string normalized = path.Replace('\\', '/');
        if (normalized.StartsWith('/') || normalized.Contains(':'))
            throw new ArgumentException($"Artifact path '{path}' must be relative without a drive.", nameof(path));
        foreach (string segment in normalized.Split('/'))
        {
            if (segment.Length == 0 || segment is "." or ".." || segment.Any(char.IsControl) ||
                segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException($"Artifact path '{path}' is not a safe relative path.", nameof(path));
        }
        return normalized;
    }

    private static bool IsSimpleFileName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name == Path.GetFileName(name) && !name.Contains('\\') && !name.Contains('/') &&
        !name.Contains("..", StringComparison.Ordinal) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private static void ValidateKey(string key, string parameter)
    {
        if (!PathRules.IsIdentifier(key, 1, 48, allowDot: true, allowHyphen: true))
            throw new ArgumentException($"Extension key '{key}' is invalid.", parameter);
    }
}

public static class BiomeFeatures
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, IBiomeFeature> Registered = new(StringComparer.Ordinal);

    public static void Register(IBiomeFeature feature)
    {
        ArgumentNullException.ThrowIfNull(feature);
        if (!PathRules.IsIdentifier(feature.Name, 1, 48, allowDot: true, allowHyphen: true))
            throw new ArgumentException($"Feature name '{feature.Name}' is not a valid identifier.", nameof(feature));
        lock (Gate)
        {
            if (Registered.TryGetValue(feature.Name, out var existing))
            {
                if (ReferenceEquals(existing, feature) || existing.GetType() == feature.GetType()) return;
                throw new InvalidOperationException($"Feature '{feature.Name}' is already registered by {existing.GetType().FullName}.");
            }
            Registered.Add(feature.Name, feature);
        }
    }

    public static IReadOnlyList<IBiomeFeature> All
    {
        get { lock (Gate) return [.. Registered.Values.OrderBy(f => f.Name, StringComparer.Ordinal)]; }
    }

    public static IEnumerable<IBiomeValidationFeature> Validators => All.OfType<IBiomeValidationFeature>();
    public static IEnumerable<IBiomeArtifactFeature> ArtifactWriters => All.OfType<IBiomeArtifactFeature>();
}
