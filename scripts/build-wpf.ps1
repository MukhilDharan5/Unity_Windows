param(
    [ValidateSet('Debug','Release')][string]$Configuration = 'Release',
    [switch]$Offline,
    [switch]$Publish,
    [switch]$SelfContained
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'environment.ps1')
$projectRoot = Split-Path -Parent $PSScriptRoot
$env:DOTNET_CLI_HOME = Join-Path $projectRoot '.tools/dotnet'
$env:NUGET_PACKAGES = Join-Path $projectRoot '.tools/packages'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
Push-Location $projectRoot
try {
    & (Join-Path $PSScriptRoot 'build-virtual-devices.ps1')
    $common = @('-c', $Configuration, '-m:1', '--nologo', '-p:NuGetAudit=false')
    if ($Offline) { $common += @('--source', $env:NUGET_PACKAGES) }
    & dotnet build src/Unity.Desktop/Unity.Desktop.csproj @common
    if ($LASTEXITCODE -ne 0) { throw 'WPF build failed' }
    if ($Publish) {
        $output = Join-Path $projectRoot 'dist/UnityWpf'
        & dotnet publish src/Unity.Desktop/Unity.Desktop.csproj @common -o $output --self-contained ([bool]$SelfContained).ToString().ToLowerInvariant()
        if ($LASTEXITCODE -ne 0) { throw 'WPF publish failed' }
        $version = (Get-Item -LiteralPath (Join-Path $output 'Unity.exe')).VersionInfo.ProductVersion.Split('+')[0]
        foreach ($project in @('Unity.Launcher','Unity.MessagesLauncher','Unity.Bridge','Unity.Cli')) {
            $projectArgs = $common
            if ($project -in @('Unity.Launcher','Unity.MessagesLauncher')) { $projectArgs += "-p:Version=$version" }
            & dotnet publish "src/$project/$project.csproj" @projectArgs -o $output --self-contained ([bool]$SelfContained).ToString().ToLowerInvariant()
            if ($LASTEXITCODE -ne 0) { throw "$project publish failed" }
        }
        $scrcpy = Join-Path $projectRoot '.tools/scrcpy/scrcpy-win64-v5.0.1'
        if (-not (Test-Path -LiteralPath $scrcpy)) { & (Join-Path $PSScriptRoot 'setup-scrcpy.ps1') -Offline:$Offline }
        New-Item -ItemType Directory -Force -Path (Join-Path $output 'scrcpy') | Out-Null
        Get-ChildItem -LiteralPath $scrcpy -File | Where-Object { $_.Name -eq 'scrcpy.exe' -or $_.Extension -eq '.dll' -or $_.Name -in @('scrcpy-server','LICENSE') } | Copy-Item -Destination (Join-Path $output 'scrcpy') -Force
        Copy-Item -LiteralPath docs/wpf-desktop.md -Destination (Join-Path $output 'README.md') -Force
        if (Test-Path -LiteralPath docs/wpf-previews) { Copy-Item -LiteralPath docs/wpf-previews -Destination $output -Recurse -Force }
        Copy-Item -LiteralPath docs/wpf-validation.md -Destination $output -Force
        Copy-Item -LiteralPath LICENSE -Destination $output -Force
        Copy-Item -LiteralPath third-party -Destination $output -Recurse -Force
        Copy-Item -LiteralPath scripts/register-firefox.ps1 -Destination $output -Force
        if (Get-ChildItem -LiteralPath $output -File | Where-Object { $_.Name -match 'WebView|Microsoft.UI.Xaml|WindowsAppSDK' }) { throw 'Unexpected browser or WinUI runtime in WPF package' }
        Write-Output "Launch $output\Unity.exe. Disconnected preview: Unity.exe --demo"
    }
}
finally { Pop-Location }
