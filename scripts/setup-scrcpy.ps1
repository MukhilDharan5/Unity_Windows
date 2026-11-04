param([switch]$Offline)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$archive = Join-Path $projectRoot '.tools/downloads/scrcpy-win64-v5.0.1.zip'
$destination = Join-Path $projectRoot '.tools/scrcpy'
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $archive),$destination | Out-Null
if (-not (Test-Path -LiteralPath $archive)) {
    if ($Offline) { throw 'Pinned scrcpy archive is missing; run setup-scrcpy.ps1 online once.' }
    Invoke-WebRequest -Uri 'https://github.com/Genymobile/scrcpy/releases/download/v5.0.1/scrcpy-win64-v5.0.1.zip' -OutFile $archive
}
if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant() -ne 'b12a2c4ee8be317422451fc7dcf8ee20a71b5ea7ef9ad73ddd825a25316227a5') { throw 'scrcpy archive checksum mismatch' }
Expand-Archive -LiteralPath $archive -DestinationPath $destination -Force
$bundle = Join-Path $destination 'scrcpy-win64-v5.0.1'
if ((Get-FileHash -LiteralPath (Join-Path $bundle 'scrcpy-server') -Algorithm SHA256).Hash.ToLowerInvariant() -ne '764eb6f79811d5211fe9df341120882ba9994c7a61b897d7bf3fb662e53bc536') { throw 'scrcpy server checksum mismatch' }
Copy-Item -LiteralPath (Join-Path $projectRoot 'third-party/scrcpy/LICENSE') -Destination (Join-Path $bundle 'LICENSE') -Force
Write-Output "Verified upstream scrcpy 5.0.1 in $bundle"
