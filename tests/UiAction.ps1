param([int]$ProcessId,[string]$AutomationId,[ValidateSet('Visible','Hidden','Invoke','Text','Read')][string]$Action='Visible',[string]$Text='')
$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$deadline=[DateTime]::UtcNow.AddSeconds(12)
$lastError=''
$property=[Windows.Automation.AutomationElement]::AutomationIdProperty
$value=$AutomationId
if($AutomationId.StartsWith('name:')) {$property=[Windows.Automation.AutomationElement]::NameProperty;$value=$AutomationId.Substring(5)}
do {
    try {
        $windows=[Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children,[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty,$ProcessId))
        $match=$null
        foreach($window in $windows) {
            $candidate=$window.FindFirst([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.PropertyCondition]::new($property,$value))
            if($candidate -and $candidate.Current.IsOffscreen -and $Action -in @('Invoke','Text')) {
                $parent=[Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($candidate)
                while($parent) {
                    $pattern=$null
                    if($parent.TryGetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern,[ref]$pattern) -and $pattern.Current.VerticallyScrollable) {$pattern.SetScrollPercent(-1,$(if($pattern.Current.VerticalScrollPercent -ge 50){0}else{100}));break} # off screen above or below: try the top and the bottom in turn
                    $parent=[Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($parent)
                }
            }
            if($candidate -and -not $candidate.Current.IsOffscreen) { $match=$candidate;break }
        }
        if($Action -eq 'Hidden' -and -not $match) { "Hidden: $AutomationId";exit 0 }
        if($match) {
            if($Action -eq 'Visible') { "Visible: $AutomationId";exit 0 }
            if($Action -eq 'Read') { "Read: $AutomationId name=[$($match.Current.Name)] enabled=$($match.Current.IsEnabled) status=[$($match.Current.ItemStatus)]";exit 0 }
            if($Action -eq 'Invoke') { $invoke=$null; if($match.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern,[ref]$invoke)) {$invoke.Invoke()} else {$match.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()}; "Invoked: $AutomationId";exit 0 }
            if($Action -eq 'Text') {
                $match.SetFocus();$value=$null
                if($match.TryGetCurrentPattern([Windows.Automation.ValuePattern]::Pattern,[ref]$value)) { $value.SetValue($Text) }
                else { Add-Type -AssemblyName System.Windows.Forms; Start-Sleep -Milliseconds 200; [System.Windows.Forms.SendKeys]::SendWait($Text) } # rich text boxes: typed
                "Set text: $AutomationId";exit 0
            }
        }
    } catch { $lastError=$_.Exception.Message }
    Start-Sleep -Milliseconds 100
} while([DateTime]::UtcNow -lt $deadline)
throw "UI action failed: $Action $AutomationId. $lastError"
