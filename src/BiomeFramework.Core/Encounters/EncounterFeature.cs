using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace BiomeFramework;

public static class EncounterCodes
{
    public const string InvalidDefinition = "BF5901";
    public const string UnknownRoom = "BF5902";
    public const string InvalidConstraints = "BF5903";
    public const string LimitExceeded = "BF5904";
    public const string ExtensionOnly = "BF5990";
}

public sealed class EncounterFeature : IBiomeValidationFeature, IBiomeArtifactFeature
{
    public const int MaxEncounters = 16;
    public const int MaxRoomRoles = 8;
    public const int MaxFlagsPerList = 8;

    public string Name => "encounters";

    public void Validate(BiomeValidationContext context)
    {
        var biome = context.Biome;
        if (biome.Encounters.Count == 0) return;
        var report = context.Report;
        if (biome.Encounters.Count > MaxEncounters)
            report.Error(EncounterCodes.LimitExceeded, "encounters:definitions",
                $"At most {MaxEncounters} encounter definitions are supported (got {biome.Encounters.Count}).");

        var names = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < biome.Encounters.Count; i++)
        {
            var def = biome.Encounters[i];
            string path = "encounters:" + (string.IsNullOrWhiteSpace(def?.Name) ? "definition[" + i + "]" : def.Name);
            if (def is null)
            {
                report.Error(EncounterCodes.InvalidDefinition, path, "Encounter definition is null.");
                continue;
            }
            if (string.IsNullOrEmpty(def.Name) || !PathRules.IsIdentifier(def.Name, 1, 32, allowHyphen: true))
                report.Error(EncounterCodes.InvalidDefinition, path, $"Encounter name '{def.Name}' is invalid: use 1-32 letters, digits, '_' or '-', starting with a letter.");
            else if (!names.Add(def.Name))
                report.Error(EncounterCodes.InvalidDefinition, path, $"Encounter name '{def.Name}' is used more than once.");

            var roles = def.RoomRoles;
            if (roles is null)
            {
                report.Error(EncounterCodes.InvalidDefinition, path + ".RoomRoles", "RoomRoles must be a list.");
            }
            else
            {
                if (roles.Count == 0) report.Error(EncounterCodes.InvalidDefinition, path + ".RoomRoles", "Encounter must assign at least one room role (including exactly one Arena).");
                if (roles.Count > MaxRoomRoles)
                    report.Error(EncounterCodes.LimitExceeded, path + ".RoomRoles", $"At most {MaxRoomRoles} room role assignments are supported (got {roles.Count}).");
                int arenas = 0;
                var seen = new HashSet<(EncounterRoomRole, string)>();
                for (int ri = 0; ri < roles.Count; ri++)
                {
                    var assignment = roles[ri];
                    string rolePath = path + $".RoomRoles[{ri}]";
                    if (assignment is null)
                    {
                        report.Error(EncounterCodes.InvalidDefinition, rolePath, "Encounter room role assignment is null.");
                        continue;
                    }
                    if (!Enum.IsDefined(assignment.Role))
                        report.Error(EncounterCodes.InvalidDefinition, rolePath, $"Encounter room role '{assignment.Role}' is not supported.");
                    if (assignment.Role == EncounterRoomRole.Arena) arenas++;
                    var roomTarget = GeneratedRoomExpansion.Resolve(context, assignment.Room);
                    if (string.IsNullOrEmpty(assignment.Room) || roomTarget.Kind == GeneratedRoomResolutionKind.Unknown ||
                        (!roomTarget.IsLogicalGenerated && roomTarget.Rooms.Count == 0))
                    {
                        report.Error(EncounterCodes.UnknownRoom, rolePath, $"Encounter room role {assignment.Role} refers to room '{assignment.Room}', which is not defined in this biome.");
                    }
                    else
                    {
                        foreach (var resolvedRoleRoom in roomTarget.Rooms)
                        {
                            if (seen.Add((assignment.Role, resolvedRoleRoom.Name))) continue;
                            report.Error(EncounterCodes.InvalidDefinition, rolePath,
                                $"Encounter assigns role {assignment.Role} to room '{resolvedRoleRoom.Name}' more than once.");
                            break;
                        }
                    }
                }
                if (roles.Count > 0 && arenas != 1)
                    report.Error(EncounterCodes.InvalidDefinition, path + ".RoomRoles", $"Encounter must assign exactly one Arena room role (got {arenas}).");
            }

            var constraints = def.Constraints;
            if (constraints is null)
            {
                report.Error(EncounterCodes.InvalidConstraints, path + ".Constraints", "Encounter Constraints must not be null.");
                continue;
            }
            string cpath = path + ".Constraints";
            if (!Enum.IsDefined(constraints.StartCondition))
                report.Error(EncounterCodes.InvalidConstraints, cpath + ".StartCondition", $"Encounter start condition '{constraints.StartCondition}' is not supported.");
            CheckFlag(report, cpath + ".GateFlag", "GateFlag", constraints.GateFlag);
            CheckFlag(report, cpath + ".VictoryFlag", "VictoryFlag", constraints.VictoryFlag);
            CheckFlag(report, cpath + ".FailureFlag", "FailureFlag", constraints.FailureFlag);
            CheckFlags(report, cpath + ".EntryRequiredFlags", "EntryRequiredFlags", constraints.EntryRequiredFlags);
            CheckFlags(report, cpath + ".ExitRequiredFlags", "ExitRequiredFlags", constraints.ExitRequiredFlags);
        }
        report.Warning(EncounterCodes.ExtensionOnly, "encounters:" + biome.Id,
            "Encounter definitions are declarative extension-point metadata only: the base framework does not implement custom bosses, arena gates or native victory progression. External boss mods must drive EncounterLifecycle/IEncounterRuntime (or EncounterHost) and consume the plan 'encounters' extension.");
    }

    private static void CheckFlag(ValidationReport report, string path, string label, string? flag)
    {
        if (flag is null) return;
        if (!PathRules.IsIdentifier(flag, 1, 48, allowDot: true, allowHyphen: true))
            report.Error(EncounterCodes.InvalidConstraints, path, $"{label} '{flag}' is invalid: use 1-48 letters, digits, '_', '.' or '-', starting with a letter.");
    }

    private static void CheckFlags(ValidationReport report, string path, string label, IReadOnlyList<string>? flags)
    {
        if (flags is null)
        {
            report.Error(EncounterCodes.InvalidConstraints, path, $"{label} must be a list (use an empty list when unused).");
            return;
        }
        if (flags.Count > MaxFlagsPerList)
            report.Error(EncounterCodes.LimitExceeded, path, $"{label} may list at most {MaxFlagsPerList} flags (got {flags.Count}).");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string? flag in flags)
        {
            if (string.IsNullOrEmpty(flag) || !PathRules.IsIdentifier(flag, 1, 48, allowDot: true, allowHyphen: true))
                report.Error(EncounterCodes.InvalidConstraints, path, $"{label} entry '{flag}' is invalid: use 1-48 letters, digits, '_', '.' or '-', starting with a letter.");
            else if (!seen.Add(flag))
                report.Error(EncounterCodes.InvalidConstraints, path, $"{label} lists flag '{flag}' more than once.");
        }
    }

    public void EmitArtifacts(BiomeArtifactContext context)
    {
        var resolved = context.Resolved;
        var biome = resolved.Biome;
        if (biome.Encounters.Count == 0) return;

        var encounters = new JsonArray();
        foreach (var def in biome.Encounters)
        {
            var roles = new JsonArray();
            foreach (var assignment in def.RoomRoles ?? [])
            {
                var target = GeneratedRoomExpansion.Resolve(resolved, assignment.Room);
                if (!target.IsKnown || target.Rooms.Count == 0)
                    throw new InvalidOperationException(
                        $"Encounter '{def.Name}' role {assignment.Role} refers to room '{assignment.Room}', which did not resolve.");
                foreach (var room in target.Rooms)
                {
                    roles.Add(new JsonObject
                    {
                        ["role"] = assignment.Role.ToString(),
                        ["room"] = room.Id,
                        ["roomName"] = room.Name,
                    });
                }
            }
            var constraints = def.Constraints ?? new EncounterConstraints();
            var constraintsObject = new JsonObject
            {
                ["startCondition"] = constraints.StartCondition.ToString(),
                ["entryRequiredFlags"] = StringArray(constraints.EntryRequiredFlags),
                ["exitRequiredFlags"] = StringArray(constraints.ExitRequiredFlags),
                ["gateFlag"] = constraints.GateFlag,
                ["victoryFlag"] = constraints.VictoryFlag,
                ["failureFlag"] = constraints.FailureFlag,
                ["exitOnlyAfterVictory"] = constraints.ExitOnlyAfterVictory,
            };
            encounters.Add(new JsonObject
            {
                ["name"] = def.Name,
                ["roomRoles"] = roles,
                ["constraints"] = constraintsObject,
            });
        }

        var extension = new JsonObject
        {
            ["schema"] = "bf-encounters/1",
            ["mode"] = "extension-point",
            ["baseRuntimeEnforced"] = false,
            ["nativeBossesWired"] = false,
            ["nativeGatesWired"] = false,
            ["nativeVictoryProgressionWired"] = false,
            ["encounters"] = encounters.DeepClone(),
        };
        context.AddPlanExtension("encounters", extension);
        context.AddGenerationExtension("encounters", extension.DeepClone());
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
    internal static void Register() => BiomeFeatures.Register(new EncounterFeature());
#pragma warning restore CA2255
}
