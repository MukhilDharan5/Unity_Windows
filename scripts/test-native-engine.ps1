param([string]$ApplicationDirectory)
$ErrorActionPreference='Stop'
$projectRoot=Split-Path -Parent $PSScriptRoot
if (-not $ApplicationDirectory) { $ApplicationDirectory=Join-Path $projectRoot 'dist/UnityNative' }
$ApplicationDirectory=[IO.Path]::GetFullPath($ApplicationDirectory)
$hostExe=Join-Path $ApplicationDirectory 'Unity.NativeHost.exe'
if (-not (Test-Path -LiteralPath $hostExe)) { throw 'Publish the native build first.' }
$testRoot=Join-Path $projectRoot ('.tools/native-engine-tests/'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $testRoot | Out-Null
$start=New-Object Diagnostics.ProcessStartInfo
$start.FileName=$hostExe
$start.Arguments='"'+$testRoot+'" --no-listen'
$start.UseShellExecute=$false
$start.CreateNoWindow=$true
$start.RedirectStandardInput=$true
$start.RedirectStandardOutput=$true
$start.RedirectStandardError=$true
$process=New-Object Diagnostics.Process
$process.StartInfo=$start
[void]$process.Start()
$script:nativeChecks=0
function Assert-Native([bool]$Condition,[string]$Label) {
    if (-not $Condition) { throw "FAIL $Label" }
    $script:nativeChecks++
    Write-Output "PASS $Label"
}
function Read-Exact([IO.Stream]$Stream,[int]$Count) {
    $bytes=New-Object byte[] $Count
    $offset=0
    while ($offset -lt $Count) {
        $read=$Stream.ReadAsync($bytes,$offset,$Count-$offset)
        if (-not $read.Wait(15000)) { throw 'Native host response timed out' }
        if ($read.Result -eq 0) { throw 'Native host closed stdout unexpectedly' }
        $offset+=$read.Result
    }
    return ,$bytes
}
function Invoke-Native($Request) {
    $bytes=[Text.Encoding]::UTF8.GetBytes(($Request | ConvertTo-Json -Compress -Depth 20))
    $length=$bytes.Length
    [byte[]]$header=@((($length -shr 24)-band 255),(($length -shr 16)-band 255),(($length -shr 8)-band 255),($length-band 255))
    $stream=$process.StandardInput.BaseStream
    $stream.Write($header,0,4); $stream.Write($bytes,0,$bytes.Length); $stream.Flush()
    $replyHeader=Read-Exact $process.StandardOutput.BaseStream 4
    $size=([int]$replyHeader[0]*16777216)+([int]$replyHeader[1]*65536)+([int]$replyHeader[2]*256)+[int]$replyHeader[3]
    if ($size -lt 1 -or $size -gt 524288) { throw 'Invalid native host frame length' }
    $body=Read-Exact $process.StandardOutput.BaseStream $size
    return ([Text.Encoding]::UTF8.GetString($body) | ConvertFrom-Json)
}
try {
    $snapshot=Invoke-Native @{method='snapshot'}
    Assert-Native $snapshot.ok 'private framed snapshot round trip'
    Assert-Native ($snapshot.data.fingerprint -match '^[a-f0-9]{64}$') 'isolated DPAPI identity has SHA-256 fingerprint'
    Assert-Native ($snapshot.data.port -eq 0) 'test mode opens no network listener'
    Assert-Native (-not $snapshot.data.automation -and -not $snapshot.data.automation_control) 'automation starts without access or control grants'
    Assert-Native (-not $snapshot.data.collection) 'collection remains off'
    Assert-Native ($snapshot.data.devices.Count -eq 0) 'isolated state has no real paired devices'
    $unknown=Invoke-Native @{method='unknown'}
    Assert-Native (-not $unknown.ok) 'unknown request rejected without terminating host'
    $command=Invoke-Native @{method='run';device='00000000000000000000000000000000';feature='find';action='ring'}
    Assert-Native (-not $command.ok) 'stale or disconnected action rejected before dispatch'
    $pair=Invoke-Native @{method='pair'}
    $opened=Invoke-Native @{method='snapshot'}
    Assert-Native ($pair.ok -and $opened.data.pairing) 'local pairing action opens explicit pairing window'
    $setting=Invoke-Native @{method='setting';feature='automation';data=@{enabled=$true;control=$false}}
    $allowed=Invoke-Native @{method='snapshot'}
    Assert-Native ($setting.ok -and $allowed.data.automation -and -not $allowed.data.automation_control) 'read grant does not imply control grant'
    $revoke=Invoke-Native @{method='setting';feature='automation';data=@{enabled=$false;control=$false}}
    $revoked=Invoke-Native @{method='snapshot'}
    Assert-Native ($revoke.ok -and -not $revoked.data.automation) 'revocation is reflected by private UI bridge'
    $snapshotJson=$snapshot | ConvertTo-Json -Depth 30 -Compress
    Assert-Native ($snapshotJson -notmatch '"(secret|private_key|credential)"\s*:') 'snapshots expose no pairing or unlock secrets'
    $process.StandardInput.Close()
    Assert-Native ($process.WaitForExit(10000) -and $process.ExitCode -eq 0) 'stdin EOF shuts down host and services cleanly'
} finally {
    if (-not $process.HasExited) { $process.Kill(); $process.WaitForExit() }
    $process.Dispose()
}
$integrationReport=Join-Path $testRoot 'frontend-integration.json'
$uiState=Join-Path $testRoot 'frontend-state'
$ui=Start-Process -FilePath (Join-Path $ApplicationDirectory 'Unity.exe') -ArgumentList @('--integration-test',('"'+$integrationReport+'"'),'--state-dir',('"'+$uiState+'"')) -PassThru -WindowStyle Hidden
try {
    if (-not $ui.WaitForExit(20000)) { throw 'Packaged Rust/engine integration test timed out' }
    $report=Get-Content -LiteralPath $integrationReport -Raw | ConvertFrom-Json
    Assert-Native ($report.ok -and $report.engine_started -and $report.port -eq 0 -and -not $report.automation) 'packaged Rust frontend owns and reads the real headless host'
    Assert-Native ($report.companions_shared) 'dedicated Phone and Messages windows both read the shared packaged backend'
    Start-Sleep -Milliseconds 1500
    $orphan=Get-CimInstance Win32_Process -Filter "Name='Unity.NativeHost.exe'" | Where-Object { $_.CommandLine -like ('*'+$uiState+'*') }
    Assert-Native ($null -eq $orphan) 'frontend exit leaves no orphan headless host'
} finally {
    if (-not $ui.HasExited) { Stop-Process -Id $ui.Id }
    $ui.Dispose()
}
foreach ($launcher in @(@{Exe='UnityPhone.exe';Page=8},@{Exe='UnityMessages.exe';Page=9})) {
    $aliasReport=Join-Path $testRoot ($launcher.Exe+'.json')
    $aliasState=Join-Path $testRoot ($launcher.Exe+'-state')
    $aliasProcess=Start-Process -FilePath (Join-Path $ApplicationDirectory $launcher.Exe) -ArgumentList @('--integration-test',('"'+$aliasReport+'"'),'--state-dir',('"'+$aliasState+'"')) -PassThru -WindowStyle Hidden
    try {
        if (-not $aliasProcess.WaitForExit(20000)) { throw "$($launcher.Exe) integration test timed out" }
        $aliasResult=Get-Content -LiteralPath $aliasReport -Raw | ConvertFrom-Json
        Assert-Native ($aliasResult.ok -and $aliasResult.companions_shared -and $aliasResult.initial_page -eq $launcher.Page) "$($launcher.Exe) selects its dedicated frontend and shares the existing backend"
    } finally {
        if (-not $aliasProcess.HasExited) { Stop-Process -Id $aliasProcess.Id }
        $aliasProcess.Dispose()
    }
}
Write-Output "$script:nativeChecks native engine checks passed. Isolated data: $testRoot"
