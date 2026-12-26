@echo off
dotnet run --project "%~dp0src\BiomeFramework.Cli\BiomeFramework.Cli.csproj" -c Release --no-launch-profile -- %*
exit /b %ERRORLEVEL%
