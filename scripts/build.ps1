param(
    [ValidateSet('Debug','Release')][string]$Configuration = 'Release',
    [switch]$Offline,
    [switch]$Publish,
    [switch]$SelfContained,
    [switch]$LegacyWinUI
)
$ErrorActionPreference = 'Stop'
if (-not $LegacyWinUI) {
    & (Join-Path $PSScriptRoot 'build-wpf.ps1') -Configuration $Configuration -Offline:$Offline -Publish:$Publish -SelfContained:$SelfContained
    return
}
. (Join-Path $PSScriptRoot 'environment.ps1')
$projectRoot = Split-Path -Parent $PSScriptRoot
$env:DOTNET_CLI_HOME = Join-Path $projectRoot '.tools/dotnet'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:NUGET_PACKAGES = Join-Path $projectRoot '.tools/packages'
Push-Location $projectRoot
try {
    $restoreArgs = @('restore', 'Unity.slnx', '-m:1', '--nologo')
    if ($Offline) { $restoreArgs += @('--source', (Join-Path $env:USERPROFILE '.nuget/packages'), '-p:NuGetAudit=false') }
    & dotnet @restoreArgs
    if ($LASTEXITCODE -ne 0) { throw 'Dependency restore failed' }
    & dotnet build Unity.slnx -c $Configuration --no-restore -m:1 --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    if ($Publish) {
        & (Join-Path $PSScriptRoot 'setup-scrcpy.ps1') -Offline:$Offline
        $publishArgs = @('publish', 'src/Unity.Windows/Unity.Windows.csproj', '-c', $Configuration, '--no-restore', '-m:1', '-o', 'dist/Unity', '--nologo')
        if ($SelfContained) {
            $publishArgs = $publishArgs | Where-Object { $_ -ne '--no-restore' }
            $publishArgs += @('--self-contained', 'true')
            if ($Offline) { $publishArgs += @('--source', (Join-Path $env:USERPROFILE '.nuget/packages'), '-p:NuGetAudit=false') }
        }
        & dotnet @publishArgs
        if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }
        $bridgeArgs = @('publish', 'src/Unity.Bridge/Unity.Bridge.csproj', '-c', $Configuration, '-m:1', '-o', 'dist/Unity', '--nologo')
        if ($SelfContained) { $bridgeArgs += @('--self-contained', 'true') }
        if ($Offline) { $bridgeArgs += @('--source', (Join-Path $env:USERPROFILE '.nuget/packages'), '-p:NuGetAudit=false') }
        & dotnet @bridgeArgs
        if ($LASTEXITCODE -ne 0) { throw 'Bridge publish failed' }
        $cliArgs = @('publish', 'src/Unity.Cli/Unity.Cli.csproj', '-c', $Configuration, '-m:1', '-o', 'dist/Unity', '--nologo')
        if ($SelfContained) { $cliArgs += @('--self-contained', 'true') }
        if ($Offline) { $cliArgs += @('--source', (Join-Path $env:USERPROFILE '.nuget/packages'), '-p:NuGetAudit=false') }
        & dotnet @cliArgs
        if ($LASTEXITCODE -ne 0) { throw 'CLI publish failed' }
        foreach ($launcher in @(@{Name='UnityPhone'; Project='src/Unity.Launcher/Unity.Launcher.csproj'}, @{Name='UnityMessages'; Project='src/Unity.MessagesLauncher/Unity.MessagesLauncher.csproj'})) {
            $applicationName = $launcher.Name
            $launcherArgs = @('publish', $launcher.Project, '-c', $Configuration, '-m:1', '-o', 'dist/Unity', '--nologo')
            if ($SelfContained) { $launcherArgs += @('--self-contained', 'true') }
            if ($Offline) { $launcherArgs += @('--source', (Join-Path $env:USERPROFILE '.nuget/packages'), '-p:NuGetAudit=false') }
            & dotnet @launcherArgs
            if ($LASTEXITCODE -ne 0) { throw "$applicationName launcher publish failed" }
        }
        New-Item -ItemType Directory -Force -Path dist/Unity/scrcpy | Out-Null
        Get-ChildItem -LiteralPath .tools/scrcpy/scrcpy-win64-v5.0.1 -File | Where-Object { $_.Name -eq 'scrcpy.exe' -or $_.Extension -eq '.dll' -or $_.Name -in @('scrcpy-server','LICENSE') } | Copy-Item -Destination dist/Unity/scrcpy -Force
        if (-not (Test-Path -LiteralPath dist/Unity/Unity.pri)) { throw 'Published WinUI resource index is missing' }
        Copy-Item -LiteralPath README.md -Destination dist/Unity/README.md -Force
        Copy-Item -LiteralPath docs -Destination dist/Unity -Recurse -Force
        Copy-Item -LiteralPath third-party -Destination dist/Unity -Recurse -Force
        Copy-Item -LiteralPath scripts/register-firefox.ps1 -Destination dist/Unity/register-firefox.ps1 -Force
        Copy-Item -LiteralPath LICENSE -Destination dist/Unity/LICENSE -Force
        Write-Host "Launch $(Join-Path $projectRoot 'dist/Unity/Unity.exe')"
    }
}
finally { Pop-Location }
