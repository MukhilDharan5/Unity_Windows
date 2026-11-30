param([switch]$Offline, [switch]$CommunicationsUi)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'environment.ps1')
$projectRoot = Split-Path -Parent $PSScriptRoot
$env:DOTNET_CLI_HOME = Join-Path $projectRoot '.tools/dotnet'
$env:NUGET_PACKAGES = Join-Path $projectRoot '.tools/packages'
Push-Location $projectRoot
try {
    & (Join-Path $PSScriptRoot 'build-wpf.ps1') -Offline:$Offline -Publish -SelfContained
    $state = Join-Path $projectRoot ('.tools/wpf-ui-' + [Guid]::NewGuid().ToString('N'))
    $output = Join-Path $projectRoot '.tools/wpf-validation/previews'
    $application = Join-Path $projectRoot 'dist/UnityWpf/Unity.exe'
    $arguments = @('--demo','--ui-check','--state-dir',('"' + $state + '"'),'--output',('"' + $output + '"'))
    $process = Start-Process -FilePath $application -ArgumentList $arguments -PassThru -WindowStyle Hidden
    if (-not $process.WaitForExit(60000)) { $process.Kill(); throw 'WPF UI validation timed out' }
    if ($process.ExitCode -ne 0) { throw "WPF UI checks failed. Read $output/validation.json" }
    $result = Get-Content -LiteralPath (Join-Path $output 'validation.json') -Raw | ConvertFrom-Json
    if (-not $result.passed) { throw $result.error }
    Write-Output ("PASS " + $result.checks.Count + " WPF layout and state checks")
    & (Join-Path $projectRoot 'tests/wpf-launchers.ps1') -ApplicationDirectory (Split-Path -Parent $application)
    & (Join-Path $PSScriptRoot 'test.ps1') -Offline:$Offline
    if ($CommunicationsUi) {
        & dotnet tests/Unity.Tests/bin/Debug/net10.0-windows10.0.26100.0/Unity.Tests.dll --wpf-communications-ui $application
        if ($LASTEXITCODE -ne 0) { throw 'WPF communications checks failed' }
    }
}
finally { Pop-Location }
