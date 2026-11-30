param([int]$ProcessId, [ValidateSet('phone','messages','send','disconnected','shell')][string]$Phase)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $ProcessId)
function Find-Element([string]$Name, [string]$WindowTitle) {
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        $windows = [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $condition)
        foreach ($window in $windows) {
            if ($WindowTitle -and $window.Current.Name -ne $WindowTitle) { continue }
            $match = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $Name)))
            if ($match) { return $match }
        }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Missing native control '$Name' in '$WindowTitle'"
}
function Invoke-Control([string]$Name, [string]$WindowTitle) {
    $element = Find-Element $Name $WindowTitle
    $pattern = $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
    $pattern.Invoke()
}
if ($Phase -eq 'phone') {
    Invoke-Control 'Contacts' 'Unity Phone'
    Invoke-Control 'Open' 'Unity Phone'
    $null = Find-Element 'Ada Example' 'Unity Phone'
    $null = Find-Element 'ada@example.invalid' 'Unity Phone'
    $null = Find-Element 'Edit on phone' 'Unity Phone'
    Invoke-Control 'Keypad' 'Unity Phone'
    $null = Find-Element 'Backspace' 'Unity Phone'
    Invoke-Control 'Settings' 'Unity Phone'
    $null = Find-Element 'Open settings on phone' 'Unity Phone'
}
if ($Phase -eq 'messages') {
    $null = Find-Element 'Hello from the fixture' 'Unity Messages'
    $null = Find-Element 'Delivered' 'Unity Messages'
    $null = Find-Element 'Send SMS' 'Unity Messages'
    $null = Find-Element 'Reload shared draft' 'Unity Messages'
}
if ($Phase -eq 'send') {
    $editor = Find-Element ('Text message ' + [char]0xB7 + ' SMS') 'Unity Messages'
    $value = $editor.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $value.SetValue('Fixture outbound')
    Invoke-Control 'Send SMS' 'Unity Messages'
    $null = Find-Element 'Could not finish' 'Unity Messages'
    if ($value.Current.Value -ne 'Fixture outbound') { throw 'Unconfirmed send lost the local text' }
    Invoke-Control 'Send SMS' 'Unity Messages'
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    while ($value.Current.Value -ne '' -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 100 }
    if ($value.Current.Value -ne '') { throw 'Confirmed retry did not reload the shared cleared draft' }
}
if ($Phase -eq 'disconnected') {
    $null = Find-Element 'Connect your phone' 'Unity Phone'
    $null = Find-Element 'Connect your phone' 'Unity Messages'
}
if ($Phase -eq 'shell') {
    $null = Find-Element 'Overview' 'Unity'
    $windows = [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $condition)
    foreach ($window in $windows) {
        if ($window.Current.Name -ne 'Unity') { continue }
        foreach ($title in @('Calls','Messages')) {
            $tab = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $title)))
            if ($tab) { throw "Legacy '$title' tab remains in Unity" }
        }
    }
}
Write-Output "PASS native $Phase UI automation"
