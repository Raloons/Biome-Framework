using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace BiomeFramework;

public static class GameplayCodes
{
    public const string InvalidProperties = "BF5801";
    public const string InvalidRegion = "BF5802";
    public const string LimitExceeded = "BF5803";
    public const string InvalidTrigger = "BF5804";
    public const string ExtensionOnly = "BF5890";
}

public sealed class GameplayFeature : IBiomeValidationFeature, IBiomeArtifactFeature
{
    public const int MaxRegions = 64;
    public const int MaxEffects = 16;
    public const int MaxTriggers = 8;

    public string Name => "gameplay";

    public void Validate(BiomeValidationContext context)
    {
        var biome = context.Biome;
        if (biome.Gameplay is null) return;
        var properties = biome.Gameplay;
        var report = context.Report;
        const string basePath = "gameplay:biome";

        CheckScale(report, basePath + ".GravityScale", "GravityScale", properties.GravityScale, allowZero: true);
        CheckScale(report, basePath + ".MovementSpeedScale", "MovementSpeedScale", properties.MovementSpeedScale, allowZero: false);
        CheckScale(report, basePath + ".JumpScale", "JumpScale", properties.JumpScale, allowZero: false);
        CheckScale(report, basePath + ".FrictionScale", "FrictionScale", properties.FrictionScale, allowZero: true);
        if (!double.IsFinite(properties.DamagePerSecond) || properties.DamagePerSecond is < 0 or > 1000)
            report.Error(GameplayCodes.InvalidProperties, basePath + ".DamagePerSecond", "DamagePerSecond must be finite and between 0 and 1000.");
        CheckIdentifiers(report, GameplayCodes.InvalidProperties, basePath + ".Effects", properties.Effects, MaxEffects, "effect", "Effects");

        var regions = properties.Regions;
        if (regions is null)
        {
            report.Error(GameplayCodes.InvalidProperties, basePath + ".Regions", "Regions must be a list (use an empty list when unused).");
            regions = [];
        }
        if (regions.Count > MaxRegions)
            report.Error(GameplayCodes.LimitExceeded, basePath + ".Regions", $"At most {MaxRegions} gameplay regions are supported (got {regions.Count}).");

        var names = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < regions.Count; i++)
        {
            var region = regions[i];
            string path = $"gameplay:{(string.IsNullOrWhiteSpace(region?.Name) ? "region[" + i + "]" : region.Name)}";
            if (region is null)
            {
                report.Error(GameplayCodes.InvalidRegion, path, "Gameplay region is null.");
                continue;
            }
            if (string.IsNullOrEmpty(region.Name) || !PathRules.IsIdentifier(region.Name, 1, 32, allowHyphen: true))
                report.Error(GameplayCodes.InvalidRegion, path, $"Gameplay region name '{region.Name}' is invalid: use 1-32 letters, digits, '_' or '-', starting with a letter.");
            else if (!names.Add(region.Name))
                report.Error(GameplayCodes.InvalidRegion, path, $"Gameplay region name '{region.Name}' is used more than once.");

            var regionTarget = GeneratedRoomExpansion.Resolve(context, region.Room);
            if (regionTarget.IsLogicalGenerated)
            {
                report.Error(GameplayCodes.InvalidRegion, path,
                    GeneratedRoomExpansion.UnsupportedCoordinateMessage($"Gameplay region '{region.Name}'", regionTarget));
            }
            else if (string.IsNullOrEmpty(region.Room) || regionTarget.Kind == GeneratedRoomResolutionKind.Unknown ||
                     !regionTarget.IsSingleResolvedRoom)
            {
                report.Error(GameplayCodes.InvalidRegion, path, $"Gameplay region refers to room '{region.Room}', which is not defined in this biome.");
            }
            else
            {
                var room = regionTarget.Rooms[0];
                if (region.X < 0 || region.Y < 0 || region.Width < 1 || region.Height < 1 ||
                    region.X + region.Width > room.Width || region.Y + region.Height > room.Height)
                    report.Error(GameplayCodes.InvalidRegion, path,
                        $"Gameplay region rectangle ({region.X},{region.Y}) {region.Width} x {region.Height} must fit inside room '{region.Room}' ({room.Width} x {room.Height} cells).");
            }
            CheckScale(report, path + ".GravityScale", "GravityScale", region.GravityScale, allowZero: true, GameplayCodes.InvalidRegion);
            CheckScale(report, path + ".MovementSpeedScale", "MovementSpeedScale", region.MovementSpeedScale, allowZero: false, GameplayCodes.InvalidRegion);
            CheckScale(report, path + ".JumpScale", "JumpScale", region.JumpScale, allowZero: false, GameplayCodes.InvalidRegion);
            CheckScale(report, path + ".FrictionScale", "FrictionScale", region.FrictionScale, allowZero: true, GameplayCodes.InvalidRegion);
            if (!double.IsFinite(region.DamagePerSecond) || region.DamagePerSecond is < 0 or > 1000)
                report.Error(GameplayCodes.InvalidRegion, path + ".DamagePerSecond", "DamagePerSecond must be finite and between 0 and 1000.");
            if (!Enum.IsDefined(region.Surface))
                report.Error(GameplayCodes.InvalidRegion, path + ".Surface", $"Gameplay surface '{region.Surface}' is not supported.");
            if (region.DamageType is not null && !PathRules.IsIdentifier(region.DamageType, 1, 32, allowDot: true, allowHyphen: true))
                report.Error(GameplayCodes.InvalidRegion, path + ".DamageType", $"DamageType '{region.DamageType}' is invalid: use 1-32 letters, digits, '_', '.' or '-', starting with a letter.");
            CheckIdentifiers(report, GameplayCodes.InvalidRegion, path + ".Effects", region.Effects, MaxEffects, "effect", "Effects");
            CheckIdentifiers(report, GameplayCodes.InvalidTrigger, path + ".Triggers", region.Triggers, MaxTriggers, "trigger", "Triggers");
        }

        report.Warning(GameplayCodes.ExtensionOnly, "gameplay:" + biome.Id,
            "Gameplay properties are validated and published in the plan 'gameplay' extension as declarative extension-point data; the base framework does not enforce gravity, friction, movement, damage or triggers in game. An external runtime using IBiomeGameplayRuntime/GameplayLifecycle (or consuming the extension) is required.");
    }

    private static void CheckScale(ValidationReport report, string path, string label, double value, bool allowZero, string code = GameplayCodes.InvalidProperties)
    {
        bool ok = double.IsFinite(value) && value <= 4 && (allowZero ? value >= 0 : value > 0);
        if (!ok) report.Error(code, path, $"{label} must be finite and {(allowZero ? "between 0 and 4" : "greater than 0 and at most 4")}.");
    }

    private static void CheckIdentifiers(ValidationReport report, string code, string path, IReadOnlyList<string>? values, int max, string what, string label)
    {
        if (values is null)
        {
            report.Error(code, path, $"{label} must be a list (use an empty list when unused).");
            return;
        }
        if (values.Count > max)
            report.Error(code, path, $"{label} may list at most {max} {what} identifiers (got {values.Count}).");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string? value in values)
        {
            if (string.IsNullOrEmpty(value) || !PathRules.IsIdentifier(value, 1, 32, allowDot: true, allowHyphen: true))
                report.Error(code, path, $"{what} identifier '{value}' is invalid: use 1-32 letters, digits, '_', '.' or '-', starting with a letter.");
            else if (!seen.Add(value))
                report.Error(code, path, $"{what} identifier '{value}' is listed more than once.");
        }
    }

    public void EmitArtifacts(BiomeArtifactContext context)
    {
        var resolved = context.Resolved;
        var biome = resolved.Biome;
        if (biome.Gameplay is not { } properties) return;

        var effects = StringArray(properties.Effects);
        var biomeObject = new JsonObject
        {
            ["gravityScale"] = properties.GravityScale,
            ["movementSpeedScale"] = properties.MovementSpeedScale,
            ["jumpScale"] = properties.JumpScale,
            ["frictionScale"] = properties.FrictionScale,
            ["damagePerSecond"] = properties.DamagePerSecond,
            ["effects"] = effects,
        };
        var regionArray = new JsonArray();
        foreach (var region in properties.Regions ?? [])
        {
            var target = GeneratedRoomExpansion.Resolve(resolved, region.Room);
            var room = target.SingleRoom
                ?? throw new InvalidOperationException(
                    $"Gameplay region '{region.Name}' refers to room '{region.Room}', which did not resolve to a single room.");
            regionArray.Add(new JsonObject
            {
                ["name"] = region.Name,
                ["room"] = room.Id,
                ["x"] = region.X,
                ["y"] = region.Y,
                ["width"] = region.Width,
                ["height"] = region.Height,
                ["gravityScale"] = region.GravityScale,
                ["movementSpeedScale"] = region.MovementSpeedScale,
                ["jumpScale"] = region.JumpScale,
                ["frictionScale"] = region.FrictionScale,
                ["surface"] = region.Surface.ToString(),
                ["damagePerSecond"] = region.DamagePerSecond,
                ["damageType"] = region.DamageType,
                ["effects"] = StringArray(region.Effects),
                ["triggers"] = StringArray(region.Triggers),
            });
        }

        context.AddPlanExtension("gameplay", new JsonObject
        {
            ["schema"] = "bf-gameplay/1",
            ["mode"] = "extension-point",
            ["baseRuntimeEnforced"] = false,
            ["enforcedBy"] = "external gameplay runtime consuming this extension or IBiomeGameplayRuntime/GameplayLifecycle",
            ["biome"] = biomeObject,
            ["regions"] = regionArray,
        });
        context.AddGenerationExtension("gameplay", new JsonObject
        {
            ["schema"] = "bf-gameplay/1",
            ["mode"] = "extension-point",
            ["baseRuntimeEnforced"] = false,
            ["regions"] = properties.Regions?.Count ?? 0,
            ["biomeEffects"] = properties.Effects?.Count ?? 0,
        });
    }

    private static JsonArray StringArray(IReadOnlyList<string>? values)
    {
        var array = new JsonArray();
        if (values is not null)
            foreach (string? value in values) array.Add(value);
        return array;
    }

#pragma warning disable CA2255
    [ModuleInitializer]
    internal static void Register() => BiomeFeatures.Register(new GameplayFeature());
#pragma warning restore CA2255
}
