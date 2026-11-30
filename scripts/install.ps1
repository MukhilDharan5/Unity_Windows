param([switch]$Launch, [switch]$Native, [switch]$LegacyWinUI, [switch]$StartAtSignIn)
$ErrorActionPreference = 'Stop'
$productId = 'org.unityconnect.Windows'
$projectRoot = Split-Path -Parent $PSScriptRoot
$publishRoot = [IO.Path]::GetFullPath((Join-Path $projectRoot 'dist\UnityWpf'))
if ($LegacyWinUI) { $publishRoot = [IO.Path]::GetFullPath((Join-Path $projectRoot 'dist\Unity')) }
if ($Native) { $publishRoot = [IO.Path]::GetFullPath((Join-Path $projectRoot 'dist\UnityNative')) }
$installRoot = [IO.Path]::GetFullPath((Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Programs\UnityWindows'))
$markerPath = Join-Path $installRoot '.unity-install.json'
$registryPath = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\UnityWindows'
$shortcutName = 'Unity Phone Companion.lnk'
if ($Native -or -not $LegacyWinUI) { $shortcutName = 'Unity.lnk' }
$startMenuRoot = Join-Path ([Environment]::GetFolderPath('Programs')) 'Unity Phone Companion'
$desktopShortcut = Join-Path ([Environment]::GetFolderPath('Desktop')) $shortcutName

if ([Environment]::OSVersion.Version.Build -lt 19041) { throw 'Unity requires Windows 10 version 2004 (build 19041) or later.' }
$requiredFiles = @('Unity.exe','Unity.dll','UnityPhone.exe','UnityMessages.exe','coreclr.dll','hostfxr.dll')
if ($LegacyWinUI) { $requiredFiles += 'Unity.pri' }
if ($Native) { $requiredFiles = @('Unity.exe','UnityPhone.exe','UnityMessages.exe','Unity.NativeHost.exe','Unity.NativeHost.dll','Unity.Core.dll','Unity.Platform.dll','Unity.Bridge.exe','coreclr.dll','hostfxr.dll') }
foreach ($required in $requiredFiles) {
    if (-not (Test-Path -LiteralPath (Join-Path $publishRoot $required) -PathType Leaf)) {
        throw "Missing standalone build file: $required. Run scripts/build.ps1 -Publish -SelfContained first."
    }
}
if ($installRoot -like '*\Packages\sandbox.*') { throw 'Run installation from a normal Windows user session, outside the execution sandbox.' }
if (Test-Path -LiteralPath $installRoot) {
    if (-not (Test-Path -LiteralPath $markerPath)) { throw "An unmanaged folder already exists at $installRoot" }
    $existing = Get-Content -LiteralPath $markerPath -Raw | ConvertFrom-Json
    if ($existing.ProductId -ne $productId) { throw 'The install folder belongs to another application.' }
    if ((Get-Item -LiteralPath $installRoot).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'The install folder must not be a link.' }
}
if ($Native) {
    $manifest = Get-Content -LiteralPath (Join-Path $projectRoot 'native/Cargo.toml') -Raw
    $match = [regex]::Match($manifest, '(?m)^version\s*=\s*"([0-9]+\.[0-9]+\.[0-9]+)"')
    if (-not $match.Success) { throw 'The Rust application version is missing.' }
    $version = $match.Groups[1].Value
} else { $version = (Get-Item -LiteralPath (Join-Path $publishRoot 'Unity.exe')).VersionInfo.ProductVersion.Split('+')[0] }
$folderName = 'app-' + $version + '-' + [Guid]::NewGuid().ToString('N').Substring(0,8)
$applicationRoot = Join-Path $installRoot $folderName
New-Item -ItemType Directory -Path $applicationRoot -Force | Out-Null

$sourceFiles = @(Get-ChildItem -LiteralPath $publishRoot -Recurse -File)
foreach ($item in Get-ChildItem -LiteralPath $publishRoot -Force) {
    Copy-Item -LiteralPath $item.FullName -Destination $applicationRoot -Recurse -Force
}
$manifestFiles = @()
foreach ($file in $sourceFiles) {
    $relative = $file.FullName.Substring($publishRoot.Length).TrimStart('\')
    $installedFile = Join-Path $applicationRoot $relative
    $sourceHash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    if ((Get-FileHash -LiteralPath $installedFile -Algorithm SHA256).Hash -ne $sourceHash) { throw "Install verification failed: $relative" }
    $manifestFiles += [pscustomobject]@{ Path=$relative; Sha256=$sourceHash; Length=$file.Length }
}
$executable = Join-Path $applicationRoot 'Unity.exe'
$startupPath = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$startupCommand = (Get-ItemProperty -LiteralPath $startupPath -Name UnityWindows -ErrorAction SilentlyContinue).UnityWindows
$startupIsManaged = $startupCommand -is [string] -and $startupCommand.StartsWith('"' + $installRoot + '\', [StringComparison]::OrdinalIgnoreCase)
if ($StartAtSignIn -and $startupCommand -and -not $startupIsManaged) { throw 'An unrelated UnityWindows sign-in entry already exists.' }
& (Join-Path $PSScriptRoot 'register-firefox.ps1') -ApplicationDirectory $applicationRoot
$virtualDevicesDll = Join-Path $applicationRoot 'UnityVirtualDevices.dll'
if (Test-Path -LiteralPath $virtualDevicesDll -PathType Leaf) {
    $regsvr = Start-Process -FilePath (Join-Path $env:SystemRoot 'System32\regsvr32.exe') -ArgumentList @('/s', "`"$virtualDevicesDll`"") -Wait -PassThru -NoNewWindow
    if ($regsvr.ExitCode -ne 0) { Write-Warning "DirectShow virtual device registration exited with code $($regsvr.ExitCode)." }
}
$uninstaller = Join-Path $installRoot 'Uninstall.ps1'
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'uninstall.ps1') -Destination $uninstaller -Force

$shell = New-Object -ComObject WScript.Shell
New-Item -ItemType Directory -Path $startMenuRoot -Force | Out-Null
$startMenuShortcut = Join-Path $startMenuRoot $shortcutName
$companionShortcuts = @()
foreach ($app in @(@{Name='Unity Phone'; Exe='UnityPhone.exe'}, @{Name='Unity Messages'; Exe='UnityMessages.exe'})) {
    $companionExecutable = Join-Path $applicationRoot $app.Exe
    if (-not (Test-Path -LiteralPath $companionExecutable -PathType Leaf)) { throw "Missing companion launcher: $($app.Exe)" }
    $companionPath = Join-Path $startMenuRoot ($app.Name + '.lnk')
    $link = $shell.CreateShortcut($companionPath)
    if ((Test-Path -LiteralPath $companionPath) -and -not $link.TargetPath.StartsWith($installRoot + '\', [StringComparison]::OrdinalIgnoreCase)) { throw "An unrelated shortcut exists: $companionPath" }
    $link.TargetPath = $companionExecutable; $link.WorkingDirectory = $applicationRoot; $link.Description = $app.Name; $link.IconLocation = $companionExecutable + ',0'; $link.Save()
    $companionShortcuts += $companionPath
    if ($Native) {
        $companionDesktop = Join-Path ([Environment]::GetFolderPath('Desktop')) ($app.Name + '.lnk')
        $desktopLink = $shell.CreateShortcut($companionDesktop)
        if ((Test-Path -LiteralPath $companionDesktop) -and -not $desktopLink.TargetPath.StartsWith($installRoot + '\', [StringComparison]::OrdinalIgnoreCase)) { throw "An unrelated shortcut exists: $companionDesktop" }
        $desktopLink.TargetPath=$companionExecutable; $desktopLink.WorkingDirectory=$applicationRoot; $desktopLink.Description=$app.Name; $desktopLink.IconLocation=$companionExecutable+',0'; $desktopLink.Save()
        $companionShortcuts += $companionDesktop
    }
}
foreach ($shortcutPath in @($startMenuShortcut, $desktopShortcut)) {
    if (Test-Path -LiteralPath $shortcutPath) {
        $oldShortcut = $shell.CreateShortcut($shortcutPath)
        if (-not $oldShortcut.TargetPath.StartsWith($installRoot + '\', [StringComparison]::OrdinalIgnoreCase)) { throw "An unrelated shortcut exists: $shortcutPath" }
    }
    $shortcut = $shell.CreateShortcut($shortcutPath)
    $shortcut.TargetPath = $executable
    $shortcut.WorkingDirectory = $applicationRoot
    $shortcut.Description = 'Unity - local Android phone companion'
    $shortcut.IconLocation = $executable + ',0'
    $shortcut.Save()
}
if ($Native) {
    foreach ($legacyPath in @((Join-Path $startMenuRoot 'Unity Phone Companion.lnk'),(Join-Path ([Environment]::GetFolderPath('Desktop')) 'Unity Phone Companion.lnk'))) {
        if (Test-Path -LiteralPath $legacyPath) {
            $legacyLink=$shell.CreateShortcut($legacyPath)
            if ($legacyLink.TargetPath.StartsWith($installRoot+'\',[StringComparison]::OrdinalIgnoreCase)) {
                $legacyLink.TargetPath=$executable; $legacyLink.WorkingDirectory=$applicationRoot; $legacyLink.IconLocation=$executable+',0'; $legacyLink.Save()
                $companionShortcuts += $legacyPath
            }
        }
    }
}

$powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$uninstallCommand = '"' + $powershell + '" -NoProfile -ExecutionPolicy Bypass -File "' + $uninstaller + '"'
New-Item -Path $registryPath -Force | Out-Null
foreach ($entry in @{
    DisplayName=$(if ($LegacyWinUI -and -not $Native) {'Unity Phone Companion'} else {'Unity'}); DisplayVersion=$version; Publisher='Unity Connect';
    InstallLocation=$installRoot; DisplayIcon=($executable + ',0'); UninstallString=$uninstallCommand
}.GetEnumerator()) { New-ItemProperty -LiteralPath $registryPath -Name $entry.Key -Value $entry.Value -PropertyType String -Force | Out-Null }
foreach ($name in @('NoModify','NoRepair')) { New-ItemProperty -LiteralPath $registryPath -Name $name -Value 1 -PropertyType DWord -Force | Out-Null }
$estimatedSize = [int][Math]::Ceiling(($sourceFiles | Measure-Object -Property Length -Sum).Sum / 1KB)
New-ItemProperty -LiteralPath $registryPath -Name EstimatedSize -Value $estimatedSize -PropertyType DWord -Force | Out-Null

[pscustomobject]@{
    ProductId=$productId; Version=$version; InstalledAt=[DateTimeOffset]::Now.ToString('O');
    ApplicationFolder=$folderName; Executable=$executable; Files=$manifestFiles;
    Frontend=$(if ($Native) {'rust-win32'} elseif ($LegacyWinUI) {'winui'} else {'wpf'});
    Shortcuts=@($startMenuShortcut,$desktopShortcut) + $companionShortcuts
} | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $markerPath -Encoding UTF8

if ($StartAtSignIn -or $startupIsManaged) {
    Set-ItemProperty -LiteralPath $startupPath -Name UnityWindows -Value ('"' + $executable + '" --background')
}

Write-Output "Installed Unity $version to $applicationRoot"
Write-Output "Verified $($manifestFiles.Count) files with SHA-256."
Write-Output "Start menu: $startMenuShortcut"
Write-Output "Desktop: $desktopShortcut"
if ($Launch) { Start-Process -FilePath $executable -WorkingDirectory $applicationRoot -WindowStyle Normal }
