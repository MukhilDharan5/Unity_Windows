param([Parameter(Mandatory=$true)][string]$ApplicationDirectory)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$projectRoot = Split-Path -Parent $PSScriptRoot
$state = [IO.Path]::GetFullPath((Join-Path $projectRoot ('.tools/wpf-launchers-' + [Guid]::NewGuid().ToString('N'))))
$arguments = @('--demo','--offscreen','--state-dir',('"' + $state + '"'))
$hostProcess = $null
try {
    foreach ($launcher in @('UnityPhone.exe','UnityMessages.exe')) {
        $starter = Start-Process -FilePath (Join-Path $ApplicationDirectory $launcher) -ArgumentList $arguments -PassThru -WindowStyle Hidden
        if (-not $starter.WaitForExit(15000)) { throw "$launcher did not hand off to Unity" }
        $deadline = [DateTime]::UtcNow.AddSeconds(15)
        do {
            $hosts = @(Get-CimInstance Win32_Process -Filter "Name = 'Unity.exe'" | Where-Object { $_.CommandLine -and $_.CommandLine.Contains($state) })
            if ($hosts.Count -eq 1) {
                $hostProcess = Get-Process -Id $hosts[0].ProcessId
                $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $hostProcess.Id)
                $windows = [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $condition)
                $titles = @($windows | ForEach-Object { $_.Current.Name })
                $expected = if ($launcher -eq 'UnityPhone.exe') { 'Unity Phone' } else { 'Unity Messages' }
                if ($titles -contains $expected) { break }
            }
            Start-Sleep -Milliseconds 100
        } while ([DateTime]::UtcNow -lt $deadline)
        if ($hosts.Count -ne 1 -or $titles -notcontains $expected) { throw "$launcher did not open its window against one shared host" }
        Write-Output "PASS $launcher opens its dedicated window using the shared WPF host"
    }
    if ($titles -notcontains 'Unity Phone' -or $titles -notcontains 'Unity Messages') { throw 'Both companion windows must coexist' }
    Write-Output ('Shared host working set with both sample apps: ' + [Math]::Round($hostProcess.WorkingSet64 / 1MB,1) + ' MiB')
}
finally { if ($hostProcess -and -not $hostProcess.HasExited) { Stop-Process -Id $hostProcess.Id } }
