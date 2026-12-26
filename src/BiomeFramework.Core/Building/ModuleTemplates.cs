using System.Text.Json;

namespace BiomeFramework.Building;

internal static class ModuleTemplates
{
    public static string ModInfo(string name, string version, string dccmVersion, string assembly, string main, string[] dependencies)
    {
        var lines = new List<string>
        {
            "{",
            $"  \"name\": \"{name}\",",
            $"  \"version\": \"{version}\",",
            "  \"type\": \"mod\",",
            $"  \"dccmversion\": \"{dccmVersion}\",",
            $"  \"assemblies\": [\"{assembly}\"],",
            $"  \"main\": \"{main}\",",
            dependencies.Length == 0
                ? "  \"dependencies\": []"
                : $"  \"dependencies\": [{string.Join(", ", dependencies.Select(d => "\"" + d + "\""))}]",
            "}",
            "",
        };
        return string.Join("\n", lines);
    }

    /// <summary>
    /// Content-only DCCM side-resource descriptor. `paks` is resolved verbatim by
    /// SideResModLoader (sys.io.File.read), so the installed pak path must be absolute.
    /// </summary>
    public static string ContentModInfo(string name, string version, string dccmVersion, string pakPath)
    {
        static string Q(string value) => JsonSerializer.Serialize(value);
        var lines = new List<string>
        {
            "{",
            $"  \"name\": {Q(name)},",
            $"  \"version\": {Q(version)},",
            "  \"type\": \"res\",",
            $"  \"dccmversion\": {Q(dccmVersion)},",
            "  \"dependencies\": [],",
            $"  \"paks\": [{Q(pakPath)}]",
            "}",
            "",
        };
        return string.Join("\n", lines);
    }

    public static string EnvironmentProject(string modName)
    {
        return $"""
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <AssemblyName>{modName}</AssemblyName>
    <ModName>{modName}</ModName>
    <ModType>mod</ModType>
    <ModMain>BiomeFramework.Environment.EnvironmentMod</ModMain>
    <GameVersion>35</GameVersion>
    <AutoInstallMod>false</AutoInstallMod>
    <GenerateSinglePakFile>false</GenerateSinglePakFile>
    <GenerateDiffCDB>false</GenerateDiffCDB>
    <GenerateModInfo>false</GenerateModInfo>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <Deterministic>true</Deterministic>
    <IncludeSourceRevisionInInformationalVersion>false</IncludeSourceRevisionInInformationalVersion>
    <EnableSourceLink>false</EnableSourceLink>
    <EnableSourceControlManagerQueries>false</EnableSourceControlManagerQueries>
    <PathMap>$(MSBuildProjectDirectory)=/_/mod</PathMap>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="DeadCellsCoreModding.MDK" Version="1.0.1" />
    <EmbeddedResource Include="biome.json" LogicalName="biome.json" />
    <EmbeddedResource Include="biome-plan.json" LogicalName="biome-plan.json" />
    <EmbeddedResource Include="texts.json" LogicalName="texts.json" />
  </ItemGroup>
</Project>
""";
    }

    public static string PlayableProject(string modName, bool hasRoomVariants = false,
        bool hasEnemySpawns = false, bool hasRewardSpawns = false)
    {
        string project = $"""
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <AssemblyName>{modName}</AssemblyName>
    <ModName>{modName}</ModName>
    <ModType>mod</ModType>
    <ModMain>BiomeFramework.Playable.PlayableMod</ModMain>
    <GameVersion>35</GameVersion>
    <AutoInstallMod>false</AutoInstallMod>
    <GenerateSinglePakFile>false</GenerateSinglePakFile>
    <GenerateDiffCDB>false</GenerateDiffCDB>
    <GenerateModInfo>false</GenerateModInfo>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <Deterministic>true</Deterministic>
    <IncludeSourceRevisionInInformationalVersion>false</IncludeSourceRevisionInInformationalVersion>
    <EnableSourceLink>false</EnableSourceLink>
    <EnableSourceControlManagerQueries>false</EnableSourceControlManagerQueries>
    <PathMap>$(MSBuildProjectDirectory)=/_/mod</PathMap>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="DeadCellsCoreModding.MDK" Version="1.0.1" />
    <EmbeddedResource Include="biome.json" LogicalName="biome.json" />
    <EmbeddedResource Include="rooms/*.json" LogicalName="room-%(Filename).json" />
    <EmbeddedResource Include="way.json" LogicalName="way.json" />
    <EmbeddedResource Include="level.json" LogicalName="level.json" />
  </ItemGroup>
</Project>
""";
        var optional = new List<string>();
        if (hasRoomVariants) optional.Add("    <EmbeddedResource Include=\"room-variants.json\" LogicalName=\"room-variants.json\" />");
        if (hasEnemySpawns) optional.Add("    <EmbeddedResource Include=\"enemy-spawns.json\" LogicalName=\"enemy-spawns.json\" />");
        if (hasRewardSpawns) optional.Add("    <EmbeddedResource Include=\"reward-spawns.json\" LogicalName=\"reward-spawns.json\" />");
        if (optional.Count == 0) return project;
        return project.Replace(
            "    <EmbeddedResource Include=\"level.json\" LogicalName=\"level.json\" />",
            "    <EmbeddedResource Include=\"level.json\" LogicalName=\"level.json\" />\n" + string.Join("\n", optional));
    }
}
