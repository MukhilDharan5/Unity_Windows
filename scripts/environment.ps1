# Prefer the project-local SDK without changing the user's PATH or machine settings.
$localSdk = Join-Path (Split-Path -Parent $PSScriptRoot) '.tools/sdk'
if (Test-Path -LiteralPath (Join-Path $localSdk 'dotnet.exe')) { $env:PATH = $localSdk + ';' + $env:PATH }
