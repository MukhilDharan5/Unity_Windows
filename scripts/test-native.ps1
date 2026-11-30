param([switch]$Offline, [string]$RustBin, [string]$CargoHome)
$ErrorActionPreference='Stop'
$projectRoot=Split-Path -Parent $PSScriptRoot
$savedPath=$env:PATH
$savedCargo=$env:CARGO_HOME
try {
    if ($RustBin) { $env:PATH=$RustBin+';'+$env:PATH }
    elseif (-not (Get-Command cargo -ErrorAction SilentlyContinue)) {
        $adjacent=Join-Path $projectRoot '../Open_DAv2X/.tools/msys64/ucrt64/bin'
        if (Test-Path -LiteralPath (Join-Path $adjacent 'cargo.exe')) { $env:PATH=[IO.Path]::GetFullPath($adjacent)+';'+$env:PATH }
        else { throw 'Rust is required; pass -RustBin.' }
    }
    if ($CargoHome) { $env:CARGO_HOME=$CargoHome }
    Push-Location $projectRoot
    try {
        $cargoArgs=@('test','--manifest-path','native/Cargo.toml','--locked')
        if ($Offline) { $cargoArgs+='--offline' }
        & cargo @cargoArgs
        if ($LASTEXITCODE -ne 0) { throw 'Rust tests failed' }
        $buildArgs=@('build','--manifest-path','native/Cargo.toml','--locked')
        if ($Offline) { $buildArgs+='--offline' }
        & cargo @buildArgs
        if ($LASTEXITCODE -ne 0) { throw 'Rust build failed' }
        $output=Join-Path $projectRoot ('.tools/native-tests/'+[Guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Force -Path $output | Out-Null
        $report=Join-Path $output 'smoke.json'
        $process=Start-Process -FilePath native/target/debug/Unity.exe -ArgumentList @('--smoke-test',('"'+$report+'"')) -PassThru -WindowStyle Hidden
        if (-not $process.WaitForExit(45000)) { Stop-Process -Id $process.Id; throw 'Native UI smoke test timed out' }
        if ($process.ExitCode -ne 0) { throw "Native UI exited with $($process.ExitCode)" }
        $result=Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
        if (-not $result.ok -or -not $result.companions.ok -or -not $result.responsive -or -not $result.settings_preserved -or $result.backend_started -or $result.pages.Count -ne 11) { throw 'Native UI smoke assertions failed' }
        Add-Type -AssemblyName System.Drawing
        $bitmap=[Drawing.Image]::FromFile((Join-Path $output 'smoke.bmp'))
        try { $bitmap.Save((Join-Path $output 'smoke.png'),[Drawing.Imaging.ImageFormat]::Png) } finally { $bitmap.Dispose() }
        foreach ($name in @('dark','phone-companion','messages-companion','phone-companion-dark','messages-companion-dark','unity-compact','settings-general','phone-compact','messages-compact','phone-list-compact','messages-list-compact','phone-keypad-compact','phone-call-compact')) {
            $preview=[Drawing.Image]::FromFile((Join-Path $output ($name+'.bmp')))
            try { $preview.Save((Join-Path $output ($name+'.png')),[Drawing.Imaging.ImageFormat]::Png) } finally { $preview.Dispose() }
        }
        Write-Output 'Dedicated Phone/Messages: shared queue, keypad, uncertain SMS preservation, and delayed draft checks passed.'
        Write-Output 'Adaptive layout: 33 Unity and 64 companion windows, 100-200% DPI, dual SIM, settings coverage, and preserved drafts passed.'
        Write-Output "Native UI: all 11 pages, filtering, themes, preview isolation passed at $($result.dpi) DPI."
        Write-Output "Report and screenshot: $output"
    } finally { Pop-Location }
} finally { $env:PATH=$savedPath; $env:CARGO_HOME=$savedCargo }
