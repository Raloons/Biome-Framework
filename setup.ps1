$env:BIOME_FRAMEWORK_ROOT = $frameworkRoot
Set-Location -LiteralPath $frameworkRoot
Invoke-Biome -CommandPath $frameworkCommand -CommandArguments @('new', $ProjectName, '--output', $outputRoot)

$projectCommand = Join-Path $projectPath 'biome.cmd'
if (-not (Test-Path -LiteralPath $projectCommand -PathType Leaf)) {
    throw "Project command not found at $projectCommand. Check the generated project."
}
Set-Location -LiteralPath $projectPath
Invoke-Biome -CommandPath $projectCommand -CommandArguments @('validate')
Invoke-Biome -CommandPath $projectCommand -CommandArguments @('preview', '--seed', "$Seed")
Invoke-Biome -CommandPath $projectCommand -CommandArguments @('test')

if ($Mode -eq 'Offline') {
    Invoke-Biome -CommandPath $projectCommand -CommandArguments @('build', '--no-tools')
    Write-Host 'Offline build complete. The ZIP is not an installable mod.' -ForegroundColor Green
} else {
    Invoke-Biome -CommandPath $projectCommand -CommandArguments @('package', '--compile', '--require-tools')
    if ($Mode -eq 'Install') {
        Write-Host ''
        Write-Host "Staging destination: $modsRoot" -ForegroundColor Yellow
        Write-Host 'Staging overwrites matching mod files. Use a disposable test installation and backed-up saves.' -ForegroundColor Yellow
        $confirm = (Read-Host 'Type STAGE to confirm installation').Trim()
        if ($confirm -ceq 'STAGE') {
            Invoke-Biome -CommandPath $projectCommand -CommandArguments @('stage', '--mods-root', $modsRoot)
            Write-Host 'Mod staged successfully.' -ForegroundColor Green
        } else {
            Write-Host 'Staging skipped. Your compiled package is still in dist/.' -ForegroundColor Yellow
        }
    }
    $env:BIOME_FRAMEWORK_ENABLE = '1'
    Write-Host 'BIOME_FRAMEWORK_ENABLE=1 is set for this PowerShell session.'
    Write-Host 'The game process must inherit this environment variable. Setup does not launch Dead Cells.'
}

$previewPath = Join-Path $projectPath 'preview/index.html'
Write-Host ''
Write-Host 'Setup complete!' -ForegroundColor Green
Write-Host "Project: $projectPath"
Write-Host "Preview: $previewPath"
Write-Host "Output:  $(Join-Path $projectPath 'dist')"
Write-Host 'Edit BiomeDefinition.cs and rooms/ to customize your biome.'
Write-Host 'Run .\biome.cmd validate and rebuild after making changes.'

if (-not $SkipPreviewOpen -and (Test-Path -LiteralPath $previewPath -PathType Leaf)) {
    try {
        Start-Process -FilePath $previewPath -ErrorAction Stop
    } catch {
        Write-Warning 'Could not open the preview automatically. Open preview/index.html manually.'
    }
}
