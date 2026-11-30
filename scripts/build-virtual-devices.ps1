param([switch]$Force)

$root = Split-Path -Parent $PSScriptRoot
$dir = Join-Path $root 'native\virtual_devices'
$out = Join-Path $dir 'UnityVirtualDevices.dll'
if (-not $Force -and (Test-Path $out) -and ((Get-Item (Join-Path $dir 'UnityVirtualDevices.cpp')).LastWriteTimeUtc -le (Get-Item $out).LastWriteTimeUtc)) {
    Write-Host "UnityVirtualDevices.dll is up to date."
    return
}

$vcvars = @(
    'C:\BuildTools\VC\Auxiliary\Build\vcvars64.bat',
    'C:\Program Files\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat',
    'C:\Program Files\Microsoft Visual Studio\2022\Community\VC\Auxiliary\Build\vcvars64.bat'
) | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $vcvars) {
    Write-Warning "MSVC vcvars64.bat not found; skipping native virtual device COM filter build."
    return
}

Push-Location $dir
try {
    cmd /c "call `"$vcvars`" >nul 2>&1 && cl /nologo /LD /EHsc /O2 /std:c++20 /W4 UnityVirtualDevices.cpp UnityVirtualDevices.def /Fe:UnityVirtualDevices.dll ole32.lib oleaut32.lib strmiids.lib uuid.lib advapi32.lib"
    if ($LASTEXITCODE -ne 0) { throw "Failed to build UnityVirtualDevices.dll" }
}
finally {
    Pop-Location
}
