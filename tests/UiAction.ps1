param([int]$ProcessId,[string]$AutomationId,[ValidateSet('Visible','Hidden','Invoke','Text')][string]$Action='Visible',[string]$Text='')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$deadline=[DateTime]::UtcNow.AddSeconds(12)
$lastError=''
do {
    try {
        $windows=[Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children,[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty,$ProcessId))
        $match=$null
        foreach($window in $windows) {
            $candidate=$window.FindFirst([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,$AutomationId))
            if($candidate -and -not $candidate.Current.IsOffscreen) { $match=$candidate;break }
        }
        if($Action -eq 'Hidden' -and -not $match) { "Hidden: $AutomationId";exit 0 }
        if($match) {
            if($Action -eq 'Visible') { "Visible: $AutomationId";exit 0 }
            if($Action -eq 'Invoke') { $match.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke(); "Invoked: $AutomationId";exit 0 }
            if($Action -eq 'Text') { $match.SetFocus();$match.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($Text); "Set text: $AutomationId";exit 0 }
        }
    } catch { $lastError=$_.Exception.Message }
    Start-Sleep -Milliseconds 100
} while([DateTime]::UtcNow -lt $deadline)
throw "UI action failed: $Action $AutomationId. $lastError"
