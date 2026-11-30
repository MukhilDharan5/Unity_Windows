param([string]$ApplicationDirectory = '', [switch]$Unregister)
$ErrorActionPreference = 'Stop'
$registry = 'HKCU:\Software\Mozilla\NativeMessagingHosts\org.unityconnect.firefox'
if ($Unregister) { if (Test-Path -LiteralPath $registry) { Remove-Item -LiteralPath $registry }; return }
if (-not $ApplicationDirectory) {
    $wpfDirectory = Join-Path (Split-Path -Parent $PSScriptRoot) 'dist/UnityWpf'
    $ApplicationDirectory = if (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'Unity.Bridge.exe')) { $PSScriptRoot }
        elseif (Test-Path -LiteralPath (Join-Path $wpfDirectory 'Unity.Bridge.exe')) { $wpfDirectory }
        else { Join-Path (Split-Path -Parent $PSScriptRoot) 'dist/Unity' }
}
$application = [IO.Path]::GetFullPath($ApplicationDirectory)
$hostExecutable = Join-Path $application 'Unity.Bridge.exe'
if (-not (Test-Path -LiteralPath $hostExecutable -PathType Leaf)) { throw 'Publish the Windows build before registering Firefox.' }
$manifest = Join-Path $application 'org.unityconnect.firefox.json'
$json = @{ name='org.unityconnect.firefox'; description='Unity Session Continuity'; path=$hostExecutable; type='stdio'; allowed_extensions=@('session-continuity@local.invalid') } | ConvertTo-Json
[IO.File]::WriteAllText($manifest, $json, [Text.UTF8Encoding]::new($false))
New-Item -Path $registry -Force | Out-Null
Set-Item -LiteralPath $registry -Value $manifest
Write-Output 'Registered Unity Firefox host for this Windows account. Enable both integration switches to share summaries.'
