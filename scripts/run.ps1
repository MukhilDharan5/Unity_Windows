param([switch]$Demo, [switch]$Native, [switch]$LegacyWinUI)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$executable = Join-Path $projectRoot 'dist/UnityWpf/Unity.exe'
if ($LegacyWinUI) { $executable = Join-Path $projectRoot 'dist/Unity/Unity.exe' }
if ($Native) { $executable = Join-Path $projectRoot 'dist/UnityNative/Unity.exe' }
if (-not (Test-Path -LiteralPath $executable)) {
    $builder = if ($Native) { 'build-native.ps1' } else { 'build.ps1' }
    if ($LegacyWinUI) { & (Join-Path $PSScriptRoot $builder) -Publish -LegacyWinUI }
    else { & (Join-Path $PSScriptRoot $builder) -Publish -SelfContained }
}
$appArguments = @()
if ($Demo) { $appArguments += '--demo' }
if ($appArguments.Count) { Start-Process -FilePath $executable -ArgumentList $appArguments -WindowStyle Normal }
else { Start-Process -FilePath $executable -WindowStyle Normal }
