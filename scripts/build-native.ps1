param(
    [ValidateSet('Debug','Release')][string]$Configuration='Release',
    [switch]$Offline,
    [switch]$Publish,
    [switch]$SelfContained,
    [string]$RustBin,
    [string]$CargoHome
)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'environment.ps1')
$projectRoot=Split-Path -Parent $PSScriptRoot
$savedPath=$env:PATH
$savedCargo=$env:CARGO_HOME
try {
    if ($RustBin) { $env:PATH=$RustBin+';'+$env:PATH }
    elseif (-not (Get-Command cargo -ErrorAction SilentlyContinue)) {
        $adjacentTools=Join-Path $projectRoot '../Open_DAv2X/.tools/msys64/ucrt64/bin'
        if (Test-Path -LiteralPath (Join-Path $adjacentTools 'cargo.exe')) { $env:PATH=[IO.Path]::GetFullPath($adjacentTools)+';'+$env:PATH }
        else { throw 'Install Rust for Windows (MSVC + Windows SDK, or MSYS2 UCRT64), or pass -RustBin.' }
    }
    if ($CargoHome) { $env:CARGO_HOME=$CargoHome }
    $env:DOTNET_CLI_HOME=Join-Path $projectRoot '.tools/dotnet'
    $env:NUGET_PACKAGES=Join-Path $projectRoot '.tools/packages'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
    Push-Location $projectRoot
    try {
        $cargoArgs=@('build','--manifest-path','native/Cargo.toml','--locked')
        if ($Configuration -eq 'Release') { $cargoArgs+='--release' }
        if ($Offline) { $cargoArgs+='--offline' }
        & cargo @cargoArgs
        if ($LASTEXITCODE -ne 0) { throw 'Rust Win32 build failed' }
        $hostArgs=@('build','src/Unity.NativeHost/Unity.NativeHost.csproj','-c',$Configuration,'--nologo','-m:1','-p:NuGetAudit=false')
        if ($Offline) { $hostArgs+=@('--source',$env:NUGET_PACKAGES) }
        & dotnet @hostArgs
        if ($LASTEXITCODE -ne 0) { throw 'Native engine build failed' }
        if ($Publish) {
            $output=Join-Path $projectRoot 'dist/UnityNative'
            New-Item -ItemType Directory -Force -Path $output | Out-Null
            $publishArgs=@('publish','src/Unity.NativeHost/Unity.NativeHost.csproj','-c',$Configuration,'-o',$output,'--nologo','-m:1','--self-contained',([bool]$SelfContained).ToString().ToLowerInvariant(),'-p:NuGetAudit=false')
            if ($Offline) { $publishArgs+=@('--source',$env:NUGET_PACKAGES) }
            & dotnet @publishArgs
            if ($LASTEXITCODE -ne 0) { throw 'Native engine publish failed' }
            $profile=if ($Configuration -eq 'Release') { 'release' } else { 'debug' }
            Copy-Item -LiteralPath (Join-Path $projectRoot "native/target/$profile/Unity.exe") -Destination (Join-Path $output 'Unity.exe') -Force
            foreach ($companion in @('UnityPhone.exe','UnityMessages.exe')) {
                Copy-Item -LiteralPath (Join-Path $output 'Unity.exe') -Destination (Join-Path $output $companion) -Force
            }
            Copy-Item -LiteralPath LICENSE -Destination $output -Force
            Copy-Item -LiteralPath docs/native-win32.md -Destination (Join-Path $output 'README.md') -Force
            foreach ($preview in @('native-preview.png','native-preview-dark.png')) {
                Copy-Item -LiteralPath (Join-Path $projectRoot "docs/$preview") -Destination $output -Force
            }
            Copy-Item -LiteralPath docs/rust-companions.md -Destination $output -Force
            Copy-Item -LiteralPath docs/connection-stability.md -Destination $output -Force
            Copy-Item -LiteralPath docs/ui-refresh.md -Destination $output -Force
            foreach ($preview in @('rust-phone.png','rust-messages.png','rust-phone-dark.png','rust-messages-dark.png')) {
                Copy-Item -LiteralPath (Join-Path $projectRoot "docs/$preview") -Destination $output -Force
            }
            foreach ($preview in @('unity-compact.png','settings-general.png','phone-compact.png','messages-compact.png','phone-list-compact.png','messages-list-compact.png','phone-keypad-compact.png','phone-call-compact.png')) {
                Copy-Item -LiteralPath (Join-Path $projectRoot "docs/$preview") -Destination $output -Force
            }
            $scrcpy=Join-Path $projectRoot '.tools/scrcpy/scrcpy-win64-v5.0.1'
            if (Test-Path -LiteralPath $scrcpy) {
                New-Item -ItemType Directory -Force -Path (Join-Path $output 'scrcpy') | Out-Null
                Get-ChildItem -LiteralPath $scrcpy -File | Where-Object { $_.Name -eq 'scrcpy.exe' -or $_.Extension -eq '.dll' -or $_.Name -in @('scrcpy-server','LICENSE') } | Copy-Item -Destination (Join-Path $output 'scrcpy') -Force
            }
            foreach ($project in @('Unity.Bridge','Unity.Cli')) {
                $extraArgs=@('publish',"src/$project/$project.csproj",'-c',$Configuration,'-o',$output,'--nologo','-m:1','--self-contained',([bool]$SelfContained).ToString().ToLowerInvariant(),'-p:NuGetAudit=false')
                if ($Offline) { $extraArgs+=@('--source',$env:NUGET_PACKAGES) }
                & dotnet @extraArgs
                if ($LASTEXITCODE -ne 0) { throw "$project publish failed" }
            }
            Copy-Item -LiteralPath scripts/register-firefox.ps1 -Destination $output -Force
            if (Test-Path -LiteralPath third-party) { Copy-Item -LiteralPath third-party -Destination $output -Recurse -Force }
            Write-Host "Launch $output\Unity.exe; preview: Unity.exe --demo"
        }
    } finally { Pop-Location }
} finally { $env:PATH=$savedPath; $env:CARGO_HOME=$savedCargo }
