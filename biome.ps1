$ErrorActionPreference = 'Stop'
$cli = Join-Path $PSScriptRoot 'src/BiomeFramework.Cli/BiomeFramework.Cli.csproj'
& dotnet run --project $cli -c Release --no-launch-profile -- @args
exit $LASTEXITCODE
