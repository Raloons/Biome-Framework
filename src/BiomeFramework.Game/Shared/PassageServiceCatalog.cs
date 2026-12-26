namespace BiomeFramework.Game;

public sealed record PassageServiceInfo(
    string Id,
    string Template,
    string Uid,
    string Description,
    bool DefaultEnabled,
    bool ObservedInNativeSession);

public static class PassageServiceCatalog
{
    public static readonly PassageServiceInfo[] All =
    [
        new("collector", "Collector_LR1", "t-collector",
            "Stock collector service room (passage default).", true, true),
        new("fountain", "Fountain_LR1", "t-healing",
            "Stock healing fountain service room (passage default).", true, true),
        new("shop", "Shop_LR1", "t-shop",
            "Stock merchant/shop room; opt-in only because it restores the passage merchant removed from the default.",
            false, true),
    ];

    public static readonly PassageServiceInfo[] Defaults =
        [.. All.Where(s => s.DefaultEnabled)];

    public static readonly string[] DefaultIds = [.. Defaults.Select(s => s.Id)];

    public static PassageServiceInfo? Find(string? idOrTemplate)
    {
        if (string.IsNullOrWhiteSpace(idOrTemplate)) return null;
        string value = idOrTemplate.Trim();
        return All.FirstOrDefault(s =>
            string.Equals(s.Id, value, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(s.Template, value, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(s.Uid, value, StringComparison.OrdinalIgnoreCase));
    }

    public static string Summary => string.Join(", ", All.Select(s => $"{s.Id} ({s.Template})"));

    public static PassageServiceSpec[] ResolveSpecs(IEnumerable<string> ids)
    {
        var result = new List<PassageServiceSpec>();
        foreach (string id in ids)
        {
            var info = Find(id) ?? throw new InvalidDataException($"Unknown passage service '{id}'. Supported: {Summary}.");
            result.Add(new PassageServiceSpec(info.Template, info.Uid));
        }
        return [.. result];
    }
}

public sealed record PassageServiceSpec(string Template, string Uid);
