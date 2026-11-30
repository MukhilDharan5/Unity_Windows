param([int]$ProcessId, [ValidateSet('phone','messages','send','disconnected','shell','lifecycle')][string]$Phase)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $ProcessId)
function Find-Element([string]$Name, [string]$WindowTitle, [string]$Type = '') {
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        $windows = [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $condition)
        foreach ($window in $windows) {
            if ($WindowTitle -and $window.Current.Name -ne $WindowTitle) { continue }
            $nameCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $Name)
            $matchCondition = $nameCondition
            if ($Type) {
                $controlType=[System.Windows.Automation.ControlType]::$Type
                $typeCondition=New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty,$controlType)
                $matchCondition=New-Object System.Windows.Automation.AndCondition($nameCondition,$typeCondition)
            }
            $match = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $matchCondition)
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
    foreach ($name in @('Minimize','Maximize','Close')) { $null = Find-Element $name 'Unity Phone' }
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
    foreach ($name in @('Minimize','Maximize','Close')) { $null = Find-Element $name 'Unity Messages' }
    $null = Find-Element 'Hello from the fixture' 'Unity Messages'
    $null = Find-Element 'Delivered' 'Unity Messages'
    $null = Find-Element 'Send SMS' 'Unity Messages'
    Invoke-Control 'Conversation options' 'Unity Messages'
    Invoke-Control 'Reload shared draft' 'Unity Messages'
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
    foreach ($name in @('Minimize','Maximize','Close')) { $null = Find-Element $name 'Unity' }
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
if ($Phase -eq 'lifecycle') {
    $element=Find-Element 'Settings' 'Unity'
    while ($element) {
        [object]$selection=$null
        if ($element.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern,[ref]$selection)) { $selection.Select(); break }
        $element=[System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($element)
    }
    if (-not $element) { throw 'Settings navigation is unavailable' }
    foreach ($name in @('Dark','Light')) {
        $appearance=Find-Element 'Appearance' 'Unity' 'ComboBox'
        $expand=$appearance.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
        $expand.Expand()
        # Fluent also exposes popup presentation peers without SelectionItem.
        # Select the ComboBox's logical item peer, which owns the selection.
        $selected=$false
        $deadline=[DateTime]::UtcNow.AddSeconds(4)
        do {
            $items=$appearance.FindAll([System.Windows.Automation.TreeScope]::Descendants,(New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty,$name)))
            foreach ($option in $items) {
                [object]$itemSelection=$null
                if ($option.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern,[ref]$itemSelection)) { $itemSelection.Select(); $selected=$true; break }
            }
            if (-not $selected) { Start-Sleep -Milliseconds 50 }
        } while (-not $selected -and [DateTime]::UtcNow -lt $deadline)
        if (-not $selected) { throw "The $name theme option cannot be selected" }
        $expand.Collapse()
    }
    $minimize=Find-Element 'Minimize' 'Unity'
    $minimize.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    $window=[System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children,$condition) | Where-Object { $_.Current.Name -eq 'Unity' } | Select-Object -First 1
    if ($window) { $window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).SetWindowVisualState([System.Windows.Automation.WindowVisualState]::Normal) }
    Invoke-Control 'Close' 'Unity'
}
Write-Output "PASS WPF $Phase UI automation"

