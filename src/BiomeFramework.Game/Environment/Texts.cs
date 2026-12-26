using System.Text.Json;
using BiomeFramework.Game;
using ModCore.Utilities;

namespace BiomeFramework.Environment;

public sealed record Entry(string Id, string Title, string Caption);
public static class Texts
{
    public static Dictionary<string, Entry> Parse(Stream stream)
    {
        var entries = JsonSerializer.Deserialize<Entry[]>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? throw new InvalidDataException("no texts");
        if (entries.Any(e => e is null || string.IsNullOrWhiteSpace(e.Id) || string.IsNullOrWhiteSpace(e.Title) || e.Title.Length > 64 ||
                             string.IsNullOrWhiteSpace(e.Caption) || e.Caption.Length > 420 || e.Id.Any(c => c is ' ' or '\t' or '\r' or '\n')))
            throw new InvalidDataException("a text out of bounds");
        return entries.ToDictionary(e => e.Id, StringComparer.Ordinal);
    }

    public static Entry? Find(IReadOnlyDictionary<string, Entry> entries, string? level, string? id) =>
        level == BiomeProfile.Current.Level && id is not null && entries.TryGetValue(id, out var e) ? e : null;
}

// The game makes, saves and restores the thing one examines, from the marker in the room. We only say what it says.
internal static class NativeTexts
{
    private static Dictionary<string, Entry> entries = [];

    internal static void Install()
    {
        using var file = typeof(NativeTexts).Assembly.GetManifestResourceStream("texts.json") ?? throw new InvalidDataException("texts.json is missing");
        entries = Texts.Parse(file);
        dc.en.inter.Hook_Examinable.initGfx += InitGfx;
        dc.en.inter.Hook_Examinable.onActivate += Activate;
    }

    private static Entry? Of(dc.en.inter.Examinable thing) => Texts.Find(entries, thing._level?.map?.id?.ToString(), thing.customId?.ToString());

    private static void InitGfx(dc.en.inter.Hook_Examinable.orig_initGfx orig, dc.en.inter.Examinable thing)
    {
        orig(thing);
        if (Of(thing) is not { } entry) return;
        thing.setTip(("Examine: " + entry.Title).AsHaxeString());
        EnvironmentMod.Emit("text.ready", new { entry.Id, x = thing.cx, y = thing.cy });
    }

    private static void Activate(dc.en.inter.Hook_Examinable.orig_onActivate orig, dc.en.inter.Examinable thing, dc.en.Hero by, bool longPress)
    {
        // The game's own way, without a story of its own behind it, would switch the thing off for good.
        // narrate closes the text before it, and the game closes it when the level ends.
        if (Of(thing) is not { } entry) { orig(thing, by, longPress); return; }
        thing.narrate(by, entry.Caption.AsHaxeString(), null);
        EnvironmentMod.Emit("text.read", new { entry.Id });
    }
}
