param([Parameter(Mandatory)][string]$AppDirectory)
$ErrorActionPreference = 'Stop'
Add-Type -Path (Join-Path $PSScriptRoot 'WindowProbe.cs')
$appExe = Join-Path (Resolve-Path -LiteralPath $AppDirectory).Path 'DBoard.exe'
$baseline = @(Get-Process DBoard -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Id)
$started = [Collections.Generic.List[int]]::new()
$english = Get-Content -LiteralPath (Join-Path $AppDirectory 'Languages/en-US.json') -Raw | ConvertFrom-Json
$korean = Get-Content -LiteralPath (Join-Path $AppDirectory 'Languages/ko-KR.json') -Raw | ConvertFrom-Json
$names = @{1=@($english.Keyboard,$korean.Keyboard); 2=@($english.Touch,$korean.Touch); 3=@($english.Camera,$korean.Camera); 4=@($english.Lesson,$korean.Lesson); 5=@($english.Classroom,$korean.Classroom)}
# The crash watchdog (DBoard.exe --watchdog) is a DBoard process too; mode counts leave it out.
function Get-WatchdogIds {
    @(Get-CimInstance Win32_Process -Filter "Name='DBoard.exe'" | Where-Object { $_.CommandLine -like '*--watchdog*' } | ForEach-Object { [int]$_.ProcessId })
}
function Get-AppProcesses {
    $watchdogs = Get-WatchdogIds
    @(Get-Process DBoard -ErrorAction SilentlyContinue | Where-Object { $_.Id -notin $baseline -and $_.Id -notin $watchdogs })
}
function Wait-For([scriptblock]$Condition, [string]$Message) {
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        if (& $Condition) { return }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    Get-Process DBoard -ErrorAction SilentlyContinue | Select-Object Id,MainWindowTitle,Responding | Format-Table | Out-Host
    Get-Process DBoard -ErrorAction SilentlyContinue | ForEach-Object { [DBoardWindowProbe]::Describe($_.Id) | Out-Host }
    throw $Message
}
function Send-Mode([byte]$Mode) {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try { $sid = $identity.User.Value } finally { $identity.Dispose() }
    $session = (Get-Process -Id $PID).SessionId
    $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', "DBoard.$session.$sid", [IO.Pipes.PipeDirection]::InOut, [IO.Pipes.PipeOptions]::Asynchronous)
    try {
        $pipe.Connect(15000)
        $pipe.WriteByte($Mode)
        $timeout = [Threading.CancellationTokenSource]::new(15000)
        try {
            $ack = [byte[]]::new(1)
            $read = $pipe.ReadAsync($ack,0,1,$timeout.Token).GetAwaiter().GetResult()
            if ($read -ne 1 -or $ack[0] -ne 1) { throw 'Tray did not acknowledge the mode request.' }
        } finally { $timeout.Dispose() }
    } finally { $pipe.Dispose() }
}
function Read-Board([string]$Path) {
    $zip = [IO.Compression.ZipFile]::OpenRead($Path)
    try {
        $reader = [IO.StreamReader]::new($zip.GetEntry('board.json').Open())
        try { return $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
    } finally { $zip.Dispose() }
}
function New-TestPdf([string]$Path) {
    # Two letter-size pages: a green box on page 1, a blue box on page 2.
    $streams = @('0 0.6 0 rg 72 600 300 100 re f','0 0 0.8 rg 72 400 300 100 re f')
    $objects = @('<< /Type /Catalog /Pages 2 0 R >>','<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>',
        '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 5 0 R >>','<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 6 0 R >>')
    foreach ($content in $streams) { $objects += "<< /Length $($content.Length) >>`nstream`n$content`nendstream" }
    $pdf = [Text.StringBuilder]::new("%PDF-1.4`n")
    $offsets = @()
    for ($i = 0; $i -lt $objects.Count; $i++) { $offsets += $pdf.Length; [void]$pdf.Append("$($i+1) 0 obj`n$($objects[$i])`nendobj`n") }
    $xref = $pdf.Length
    [void]$pdf.Append("xref`n0 $($objects.Count+1)`n0000000000 65535 f `n")
    foreach ($offset in $offsets) { [void]$pdf.Append(('{0:D10} 00000 n ' -f $offset) + "`n") }
    [void]$pdf.Append("trailer`n<< /Size $($objects.Count+1) /Root 1 0 R >>`nstartxref`n$xref`n%%EOF`n")
    [IO.File]::WriteAllText($Path, $pdf.ToString(), [Text.Encoding]::ASCII)
}
function Invoke-AppUi([int]$ProcessId,[string]$Id,[string]$Action='Visible',[string]$Text='') {
    & "$env:WINDIR/System32/WindowsPowerShell/v1.0/powershell.exe" -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'UiAction.ps1') -ProcessId $ProcessId -AutomationId $Id -Action $Action -Text $Text
    if ($LASTEXITCODE -ne 0) { throw "UI action failed: $Action $Id" }
}
function Read-ZipText([string]$Path,[string]$Entry) {
    $zip = [IO.Compression.ZipFile]::OpenRead($Path)
    try {
        $item = $zip.GetEntry($Entry)
        if (-not $item) { return $null }
        $reader = [IO.StreamReader]::new($item.Open())
        try { return $reader.ReadToEnd() } finally { $reader.Dispose() }
    } finally { $zip.Dispose() }
}
# Saves a picture of a window for people to look at (uploaded as the "screens" CI artifact).
function Save-WindowPicture([IntPtr]$Window,[string]$Name) {
    Add-Type -AssemblyName System.Drawing
    $r = [DBoardWindowProbe]::WindowRect($Window)
    if ($r.Count -ne 4) { return }
    $folder = Join-Path $env:RUNNER_TEMP 'screens'
    New-Item -ItemType Directory -Force $folder | Out-Null
    $bitmap = [Drawing.Bitmap]::new($r[2],$r[3])
    try {
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        try { $graphics.CopyFromScreen($r[0],$r[1],0,0,$bitmap.Size) } finally { $graphics.Dispose() }
        $bitmap.Save((Join-Path $folder "$Name.png"),[Drawing.Imaging.ImageFormat]::Png)
    } finally { $bitmap.Dispose() }
}
function Invoke-BoardUi([string]$Id,[string]$Action='Visible',[string]$Text='') {
    & "$env:WINDIR/System32/WindowsPowerShell/v1.0/powershell.exe" -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'UiAction.ps1') -ProcessId $touch.Id -AutomationId $Id -Action $Action -Text $Text
    if ($LASTEXITCODE -ne 0) { throw "Board UI action failed: $Action $Id" }
}
try {
    $tray = Start-Process -FilePath $appExe -PassThru -WindowStyle Hidden
    $started.Add($tray.Id)
    $launcherNames = [string[]]@($english.LauncherTitle,$korean.LauncherTitle)
    Wait-For { (Get-WatchdogIds).Count -eq 1 } 'The crash watchdog did not start with the tray.'
    $watchdogId = (Get-WatchdogIds)[0]
    if ($watchdogId -notin $baseline) { $started.Add($watchdogId) }
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$launcherNames) -ne [IntPtr]::Zero } 'Launcher did not appear.'
    $null = [DBoardWindowProbe]::Close([DBoardWindowProbe]::Find($tray.Id,$launcherNames))
    Wait-For {
        (Get-Process -Id $tray.Id -ErrorAction SilentlyContinue) -and [DBoardWindowProbe]::Find($tray.Id,$launcherNames) -eq [IntPtr]::Zero
    } 'Closing the launcher terminated the tray or failed to hide it.'
    Send-Mode 0
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$launcherNames) -ne [IntPtr]::Zero } 'Hidden launcher did not reopen.'
    Start-Sleep -Milliseconds 800
    Save-WindowPicture ([DBoardWindowProbe]::Find($tray.Id,$launcherNames)) 'launcher'
    Wait-For { [DBoardWindowProbe]::FindClass($tray.Id,'DBoardPen') -ne [IntPtr]::Zero } 'The floating pen button did not appear.'
    $modePids = @{}
    foreach ($mode in 1,2,3) {
        Send-Mode $mode
        if ($mode -eq 3) {
            # No USB camera on the CI machine: the tray asks first. "No" opens nothing, "Yes" opens the camera anyway.
            Wait-For { [DBoardWindowProbe]::FindClass($tray.Id,'#32770') -ne [IntPtr]::Zero } 'The no-camera message box did not appear.'
            $null = [DBoardWindowProbe]::Answer([DBoardWindowProbe]::FindClass($tray.Id,'#32770'),7)
            Wait-For { [DBoardWindowProbe]::FindClass($tray.Id,'#32770') -eq [IntPtr]::Zero } 'The no-camera message box did not close.'
            Start-Sleep -Milliseconds 1000
            if (@(Get-AppProcesses | Where-Object { $_.Id -ne $tray.Id }).Count -ne 2) { throw 'Answering No still opened the camera.' }
            Send-Mode 3
            Wait-For { [DBoardWindowProbe]::FindClass($tray.Id,'#32770') -ne [IntPtr]::Zero } 'The no-camera message box did not appear again.'
            $null = [DBoardWindowProbe]::Answer([DBoardWindowProbe]::FindClass($tray.Id,'#32770'),6)
            'No-camera message box: No opened nothing, Yes opened the camera.'
        }
        Wait-For {
            $children = @(Get-AppProcesses | Where-Object { $_.Id -ne $tray.Id })
            $children.Count -eq $mode
        } "Mode $mode did not create its worker."
        $new = Get-AppProcesses | Where-Object { $_.Id -notin $started }
        $started.Add($new.Id)
        $modePids[$mode] = $new.Id
        Wait-For {
            $p = Get-Process -Id $modePids[$mode] -ErrorAction SilentlyContinue
            $p -and [DBoardWindowProbe]::Find($p.Id,[string[]]$names[$mode]) -ne [IntPtr]::Zero
        } "Mode $mode did not reveal a native window."
        $p = Get-Process -Id $modePids[$mode]
        "Mode $mode opened: PID $($p.Id), working set $([math]::Round($p.WorkingSet64/1MB,1)) MB"
        # The pen button hides while the digital board is shown and comes back when another mode is.
        if ($mode -eq 2) { Wait-For { [DBoardWindowProbe]::FindClass($tray.Id,'DBoardPen') -eq [IntPtr]::Zero } 'The pen button stayed over the digital board.' }
        if ($mode -eq 3) {
            # Drawing on the document camera: the pen bar opens, a pen and erase-all work, and it puts away.
            Invoke-AppUi $p.Id 'CameraDraw' 'Invoke'
            Invoke-AppUi $p.Id 'CameraPen1' 'Invoke'
            Invoke-AppUi $p.Id 'CameraInkClear' 'Invoke'
            Invoke-AppUi $p.Id 'CameraDraw' 'Invoke'
            Invoke-AppUi $p.Id 'CameraPen1' 'Hidden'
            'Camera drawing: pen bar shown, pen chosen, erased, put away.'
        }
        if ($mode -eq 3) { Wait-For { [DBoardWindowProbe]::FindClass($tray.Id,'DBoardPen') -ne [IntPtr]::Zero } 'The pen button did not come back after the board.'; 'Floating pen button: shown, hidden over the board, shown again.' }
    }
    # Reopen existing modes: no duplicate workers, and the tray remains alive.
    foreach ($mode in 1,2,3,1) {
        Send-Mode $mode
        Wait-For {
            $p = Get-Process -Id $modePids[$mode] -ErrorAction SilentlyContinue
            $p -and [DBoardWindowProbe]::Find($p.Id,[string[]]$names[$mode]) -ne [IntPtr]::Zero
        } "Mode $mode did not reopen."
        if ((Get-AppProcesses).Count -ne 4) {
            throw 'Switching mode created a duplicate process or a worker exited unexpectedly.'
        }
    }
    # A normal window close must end only that worker.
    $keyboard = Get-Process -Id $modePids[1]
    $keyboardHandle = $keyboard.Handle
    if (-not [DBoardWindowProbe]::Close([DBoardWindowProbe]::Find($keyboard.Id,[string[]]$names[1]))) { throw 'Could not close keyboard worker.' }
    if (-not $keyboard.WaitForExit(10000)) { throw 'Keyboard worker did not exit within 10 seconds.' }
    $exitCode = [DBoardWindowProbe]::ExitCode($keyboardHandle)
    'Keyboard exit code: 0x{0:X8}' -f $exitCode
    if ($exitCode -ne 0) { throw 'Keyboard worker did not close cleanly.' }
    if (-not (Get-Process -Id $tray.Id -ErrorAction SilentlyContinue)) { throw 'Tray exited with its child.' }
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$launcherNames) -ne [IntPtr]::Zero } 'The start window did not come back after the keyboard board closed.'
    Send-Mode 2
    $touch = Get-Process -Id $modePids[2]
    $touchHandle = $touch.Handle
    $boardWindow = [DBoardWindowProbe]::Find($touch.Id,[string[]]$names[2])
    Wait-For { [DBoardWindowProbe]::IsFullScreen($boardWindow) } 'Digital board did not start in full screen.'
    Invoke-BoardUi 'InsertPictureTool'
    Invoke-BoardUi 'InsertTextTool'
    # On the 1024 px CI screen the erase-all button leaves room for four direct shapes (the note is in the shape menu).
    Invoke-BoardUi 'DirectShapeLine'
    Invoke-BoardUi 'ClearBoardTool'
    [DBoardWindowProbe]::Key($boardWindow,0x1b)
    Wait-For { -not [DBoardWindowProbe]::IsFullScreen($boardWindow) } 'Escape did not leave full screen.'
    [DBoardWindowProbe]::ResizeBoard($boardWindow,660,620)
    Start-Sleep -Milliseconds 200
    Invoke-BoardUi 'DirectShapeRectangle' 'Hidden'
    Invoke-BoardUi 'InsertPictureTool'
    Invoke-BoardUi 'InsertTextTool'
    Invoke-BoardUi 'ClearBoardTool' 'Hidden'
    if (-not [DBoardWindowProbe]::MoveAndResizeBoard($boardWindow)) { throw 'Windowed board did not resize or move by dragging its title bar.' }
    Send-Mode 3
    Send-Mode 2
    Wait-For { [DBoardWindowProbe]::Find($touch.Id,[string[]]$names[2]) -ne [IntPtr]::Zero } 'Windowed board did not reopen.'
    if ([DBoardWindowProbe]::IsFullScreen($boardWindow)) { throw 'Switching modes discarded the windowed board preference.' }
    [DBoardWindowProbe]::Key($boardWindow,0x7a)
    Wait-For { [DBoardWindowProbe]::IsFullScreen($boardWindow) } 'F11 did not restore full screen.'
    Invoke-BoardUi 'DirectShapeLine'
    Invoke-BoardUi 'InsertTextTool' 'Invoke'
    Invoke-BoardUi 'BoardTextEditor' 'Text' 'Board note'
    Invoke-BoardUi 'FinishObjectEdit' 'Invoke'
    Invoke-BoardUi 'ShapeMenuTool' 'Invoke'
    Invoke-BoardUi 'GuideMenuRuler' 'Invoke'
    Invoke-BoardUi 'PenTool0' 'Invoke'
    [DBoardWindowProbe]::DrawAlongRuler($boardWindow)
    Invoke-BoardUi 'ShapeMenuTool' 'Invoke'
    Invoke-BoardUi 'GuideMenuProtractor' 'Invoke'
    Invoke-BoardUi 'ShapeMenuTool' 'Invoke'
    Invoke-BoardUi 'GuideSettingsMenu' 'Invoke'
    Invoke-BoardUi 'HideGuideButton' 'Invoke'
    # The compass: its settings give the radius in centimetres.
    Invoke-BoardUi 'ShapeMenuTool' 'Invoke'
    Invoke-BoardUi 'GuideMenuCompass' 'Invoke'
    Invoke-BoardUi 'ShapeMenuTool' 'Invoke'
    Invoke-BoardUi 'GuideSettingsMenu' 'Invoke'
    Invoke-BoardUi 'CompassRadius'
    Invoke-BoardUi 'HideGuideButton' 'Invoke'
    Invoke-BoardUi 'PenTool0' 'Invoke'
    Invoke-BoardUi 'name:#FF4169E1' 'Invoke'
    Invoke-BoardUi ('name:'+$english.CustomColor) 'Invoke'
    Invoke-BoardUi ('name:'+$english.AddToPalette) 'Invoke'
    $inkPreferences=Get-ItemProperty 'HKCU:/Software/DBoard/Ink'
    if($inkPreferences.PenColor0 -ne 'FF4169E1' -or @($inkPreferences.Palette) -notcontains 'FF4169E1') {throw 'Selected pen color or custom palette was not persisted.'}
    for($i=0;$i -lt 4 -and [DBoardWindowProbe]::HasPopup($touch.Id);$i++) {[DBoardWindowProbe]::Key($boardWindow,0x1b)}
    Start-Sleep -Milliseconds 300
    if(-not [DBoardWindowProbe]::IsFullScreen($boardWindow)) {[DBoardWindowProbe]::Key($boardWindow,0x7a)}
    Wait-For { [DBoardWindowProbe]::IsFullScreen($boardWindow) } 'Full screen did not resume after dismissing color flyouts.'
    'Responsive picture/text/shape tools, text editing, ruler/protractor and custom palette UI passed.'
    # Import through the real Windows picker and verify the resulting PNG pixels.
    Add-Type -AssemblyName System.Drawing
    $pictureFile = Join-Path $env:RUNNER_TEMP 'dboard-import.png'
    $exportFile = Join-Path $env:RUNNER_TEMP 'dboard-export.png'
    $picture = [Drawing.Bitmap]::new(200,120)
    $drawing = [Drawing.Graphics]::FromImage($picture)
    try { $drawing.Clear([Drawing.Color]::Red); $picture.Save($pictureFile,[Drawing.Imaging.ImageFormat]::Png) }
    finally { $drawing.Dispose(); $picture.Dispose() }
    [DBoardWindowProbe]::Key($boardWindow,0x49,$true)
    Wait-For { [DBoardWindowProbe]::EnterFile($touch.Id,$pictureFile) } 'Picture open picker could not be filled.'
    Wait-For { [DBoardWindowProbe]::FindClass($touch.Id,'#32770') -eq [IntPtr]::Zero } 'Picture picker did not close.'
    Wait-For { [DBoardWindowProbe]::HasRedPicture($boardWindow) } 'Imported picture did not appear on the board.'
    [DBoardWindowProbe]::Key($boardWindow,0x45,$true)
    Wait-For { [DBoardWindowProbe]::EnterFile($touch.Id,$exportFile) } 'PNG save picker could not be filled.'
    # The file appears before the board has finished writing it: wait until it opens as a picture.
    Wait-For { try { ([Drawing.Bitmap]::FromFile($exportFile)).Dispose(); $true } catch { $false } } 'Imported picture was not exported.'
    $export = [Drawing.Bitmap]::FromFile($exportFile)
    try {
        $color = $export.GetPixel([int]($export.Width/2),[int]($export.Height/2))
        if ($color.R -lt 250 -or $color.G -gt 5 -or $color.B -gt 5) { throw 'Export did not contain the inserted red picture.' }
        $background = $export.GetPixel(10,10)
        if ($background.R -ne 0 -or $background.G -ne 0 -or $background.B -ne 0) { throw 'Blackboard export background is not black.' }
    } finally { $export.Dispose() }
    'Full screen, Escape/F11, native picture import and PNG composition passed.'
    $projectFile = Join-Path $env:RUNNER_TEMP 'dboard-project.dboard'
    $roundtripFile = Join-Path $env:RUNNER_TEMP 'dboard-roundtrip.dboard'
    [DBoardWindowProbe]::Key($boardWindow,0x53,$true)
    Wait-For { [DBoardWindowProbe]::EnterFile($touch.Id,$projectFile) } 'Editable board save picker could not be filled.'
    Wait-For { Test-Path -LiteralPath $projectFile } 'Editable board was not saved.'
    $document = Read-Board $projectFile
    if ($document.Pictures.Count -ne 1) { throw 'Project did not embed the inserted picture.' }
    if ($document.Shapes[0].Text -ne 'Board note') { throw 'Text editor changes were not saved.' }
    if ($document.Strokes.Count -lt 1 -or @($document.Strokes[0].Points.Y | Select-Object -Unique).Count -ne 1 -or $document.Strokes[0].Points.Count -lt 5) { $document.Strokes | ConvertTo-Json -Depth 8 | Out-Host;throw 'Ruler did not constrain the drawn stroke to a straight line.' }
    # Undo removes the last change (the inserted picture) and redo brings it back.
    foreach ($step in @(@{Key=0x5a;Pictures=0;Name='Undo'},@{Key=0x59;Pictures=1;Name='Redo'})) {
        [DBoardWindowProbe]::Key($boardWindow,$step.Key,$true)
        Start-Sleep -Milliseconds 200
        [DBoardWindowProbe]::Key($boardWindow,0x53,$true)
        Wait-For { try { (Read-Board $projectFile).Pictures.Count -eq $step.Pictures } catch { $false } } "$($step.Name) did not change the inserted picture."
    }
    'Undo and redo of the inserted picture passed.'
    # A picture sent by the document camera (written to the inbox) lands on the open board.
    $inbox = Join-Path $env:LOCALAPPDATA 'DBoard/inbox'
    New-Item -ItemType Directory -Force $inbox | Out-Null
    $sent = [Drawing.Bitmap]::new(160,90)
    try { $sent.Save((Join-Path $inbox 'smoke.tmp'),[Drawing.Imaging.ImageFormat]::Png) } finally { $sent.Dispose() }
    Move-Item -LiteralPath (Join-Path $inbox 'smoke.tmp') -Destination (Join-Path $inbox 'smoke.png')
    Wait-For { -not (Test-Path -LiteralPath (Join-Path $inbox 'smoke.png')) } 'The board did not take the picture from its inbox.'
    [DBoardWindowProbe]::Key($boardWindow,0x53,$true)
    Wait-For { try { (Read-Board $projectFile).Pictures.Count -eq 2 } catch { $false } } 'The picture from the inbox was not placed on the board.'
    'Picture sent to the board through the inbox passed.'
    # The class timer floats over the board: a preset, start, pause, close.
    Invoke-BoardUi 'BoardOptionsMenu' 'Invoke'
    Invoke-BoardUi 'BoardTimerMenu' 'Invoke'
    Invoke-BoardUi 'BoardTimer'
    Invoke-BoardUi 'TimerPreset1' 'Invoke'
    Invoke-BoardUi 'name:01:00'
    Invoke-BoardUi 'TimerSecondUp' 'Invoke'
    Invoke-BoardUi 'name:01:01'
    Invoke-BoardUi 'TimerMinuteDown' 'Invoke'
    Invoke-BoardUi 'name:00:01'
    Invoke-BoardUi 'TimerPreset1' 'Invoke'
    Invoke-BoardUi 'TimerStart' 'Invoke'
    Start-Sleep -Milliseconds 2500
    Invoke-BoardUi 'TimerStart' 'Invoke'
    Invoke-BoardUi 'name:01:00' 'Hidden'
    Invoke-BoardUi 'TimerClose' 'Invoke'
    Invoke-BoardUi 'BoardTimer' 'Hidden'
    'Board timer: preset, minute/second arrows, countdown, pause and close passed.'
    # The board's camera button shows the camera process as a small always-on-top window; the board stays open.
    $cameraId = $modePids[3]
    Invoke-BoardUi 'BoardOptionsMenu' 'Invoke'
    Invoke-BoardUi 'BoardCameraMenu' 'Invoke'
    Wait-For { [DBoardWindowProbe]::Find($cameraId,[string[]]$names[3]) -ne [IntPtr]::Zero } 'The camera did not open beside the board.'
    $cameraWindow = [DBoardWindowProbe]::Find($cameraId,[string[]]$names[3])
    Wait-For { [DBoardWindowProbe]::IsTopMost($cameraWindow) } 'The camera beside the board is not always on top.'
    if ([DBoardWindowProbe]::Find($touch.Id,[string[]]$names[2]) -eq [IntPtr]::Zero) { throw 'Opening the camera beside the board hid the board.' }
    # The small camera has the camera controls too: switch camera, zoom, picture adjustments, drawing.
    foreach ($cameraControl in 'CameraCompactSwitch','CameraCompactZoomIn','CameraCompactAdjust','CameraCompactDraw') {
        & "$env:WINDIR/System32/WindowsPowerShell/v1.0/powershell.exe" -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'UiAction.ps1') -ProcessId $cameraId -AutomationId $cameraControl -Action Visible
        if ($LASTEXITCODE -ne 0) { throw "The small camera has no $cameraControl button." }
    }
    Save-WindowPicture $cameraWindow 'camera-beside'
    & "$env:WINDIR/System32/WindowsPowerShell/v1.0/powershell.exe" -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'UiAction.ps1') -ProcessId $cameraId -AutomationId 'CameraCompactClose' -Action Invoke
    if ($LASTEXITCODE -ne 0) { throw 'Could not close the camera beside the board.' }
    Wait-For { [DBoardWindowProbe]::Find($cameraId,[string[]]$names[3]) -eq [IntPtr]::Zero } 'The small camera window did not close.'
    if (-not (Get-Process -Id $cameraId -ErrorAction SilentlyContinue)) { throw 'Closing the small camera window ended the camera process.' }
    if ([DBoardWindowProbe]::Find($touch.Id,[string[]]$names[2]) -eq [IntPtr]::Zero) { throw 'Closing the small camera hid the board.' }
    'Camera beside the board: opened on top without hiding the board, and closed.'
    $document.Strokes = @(0..2 | ForEach-Object { @{ Points=@(@{X=30;Y=(130+15*$_)},@{X=200;Y=(130+15*$_)});Color=4278255360;Width=7;Style=0;Marker=$false;PenKind=$_ } })
    $document.Strokes[0].Style=1
    $document.Shapes = @(0..5 | ForEach-Object {
        $shape = @{ Kind=$_; Bounds=@{X=$(if($_ -lt 4){30+200*$_}else{30+200*($_-4)});Y=$(if($_ -lt 4){180}else{350});Width=180;Height=90};FillEnabled=$true;FillGradient=$true;FillStart=4294901760;FillEnd=4278190335;
           StrokeGradient=$true;StrokeStart=4294967295;StrokeEnd=4294956800;StrokeWidth=6;GradientVertical=$false }
        if ($_ -ge 4) { $shape.Text='Lesson note';$shape.FontSize=28;$shape.TextColor=4278190080 }
        $shape
    })
    $archive = [IO.Compression.ZipFile]::Open($projectFile,[IO.Compression.ZipArchiveMode]::Update)
    try {
        $archive.GetEntry('board.json').Delete()
        $writer = [IO.StreamWriter]::new($archive.CreateEntry('board.json').Open())
        try { $writer.Write(($document | ConvertTo-Json -Depth 20)) } finally { $writer.Dispose() }
    } finally { $archive.Dispose() }
    Remove-Item -LiteralPath $pictureFile
    [DBoardWindowProbe]::Key($boardWindow,0x4f,$true)
    Wait-For { [DBoardWindowProbe]::EnterFile($touch.Id,$projectFile) } 'Editable board open picker could not be filled.'
    Wait-For { [DBoardWindowProbe]::HasGradientShape($boardWindow) } 'Loaded gradient shapes were not rendered.'
    Wait-For { [DBoardWindowProbe]::FindClass($touch.Id,'#32770') -eq [IntPtr]::Zero } 'Editable board picker did not close.'
    [DBoardWindowProbe]::Key($boardWindow,0x53,$true,$true)
    Wait-For { [DBoardWindowProbe]::EnterFile($touch.Id,$roundtripFile) } 'Save-as picker could not be filled.'
    Wait-For { Test-Path -LiteralPath $roundtripFile } 'Edited board did not round-trip.'
    $roundtrip = Read-Board $roundtripFile
    if ($roundtrip.Strokes.Count -ne 3 -or $roundtrip.Strokes[0].Width -ne 7 -or $roundtrip.Strokes[0].Style -ne 1 -or $roundtrip.Strokes[0].Color -ne 4278255360 -or $roundtrip.Strokes[0].Points[1].X -ne 200 -or $roundtrip.Strokes[2].PenKind -ne 2) { throw 'Stroke coordinates, width, color or pen style changed on reopen.' }
    if ($roundtrip.Shapes.Count -ne 6 -or $roundtrip.Shapes[0].Bounds.Width -ne 180 -or $roundtrip.Shapes[0].FillStart -ne 4294901760 -or -not $roundtrip.Shapes[0].FillGradient -or -not $roundtrip.Shapes[0].StrokeGradient -or $roundtrip.Shapes[4].Text -ne 'Lesson note') { throw 'Shape geometry, note text or gradient settings changed on reopen.' }
    if ($roundtrip.Pictures.Count -ne 1) { throw 'Embedded picture did not survive loading without the original file.' }
    'Editable project, embedded picture, six shapes/text objects, three pen kinds, gradients and stroke data round-trip passed.'
    foreach ($backgroundIndex in 0,1,2,-1) {
        $closeOverlay = $backgroundIndex -eq -1
        $boardWindow = [DBoardWindowProbe]::Find($touch.Id,[string[]]$names[2])
        [DBoardWindowProbe]::ToggleTransparent($boardWindow)
        Wait-For { [DBoardWindowProbe]::Find($touch.Id,[string[]]@('DBoard overlay')) -ne [IntPtr]::Zero } 'Transparent overlay did not open.'
        Wait-For { [DBoardWindowProbe]::ToolbarReceivesInput($boardWindow) } 'Ink overlay blocked the toolbar.'
        if ($backgroundIndex -eq 0) {
            # The transparent board's toolbar floats: no 40 px title bar above the tools (it was 150 px tall with one).
            $barHeight = [DBoardWindowProbe]::WindowHeight($boardWindow)
            if ($barHeight -le 0 -or $barHeight -gt 120) { throw "The transparent board's toolbar is $barHeight px tall: the title bar is still there." }
            $moved = [DBoardWindowProbe]::DragByGrip($boardWindow,120,60)
            if ($moved -lt 100) { throw "Dragging the floating toolbar by its grip moved it only $moved px ($([DBoardWindowProbe]::LastDrag))." }
            "Floating transparent-board toolbar passed ($barHeight px tall, dragged $moved px)."
        }
        if ($closeOverlay) {
            [DBoardWindowProbe]::Key($boardWindow,0x53,$true)
            Wait-For { try { (Read-Board $roundtripFile).Background -eq 2 } catch { $false } } 'Transparent board did not save before closing.'
            'Opening menu by actual mouse hold-and-release.'
            [DBoardWindowProbe]::HoldOnOverlay([DBoardWindowProbe]::Find($touch.Id,[string[]]@('DBoard overlay')),$boardWindow)
        } else {
            [DBoardWindowProbe]::ContextMenu([DBoardWindowProbe]::Find($touch.Id,[string[]]@('DBoard overlay')))
        }
        if ($closeOverlay) {
            Wait-For { [DBoardWindowProbe]::FindPalettePopup($touch.Id) -ne [IntPtr]::Zero } 'Icon drawing palette did not open on hold.'
            [DBoardWindowProbe]::ClosePalette($touch.Id)
        } else {
            Wait-For { [DBoardWindowProbe]::FindClass($touch.Id,'#32768') -ne [IntPtr]::Zero } 'Transparent board context menu did not open.'
            [DBoardWindowProbe]::SelectMenuItem($touch.Id,$backgroundIndex)
        }
        Wait-For { [DBoardWindowProbe]::Find($touch.Id,[string[]]@('DBoard overlay')) -eq [IntPtr]::Zero } 'Overlay menu did not return to blackboard or close.'
        if (-not $closeOverlay) {
            Wait-For { [DBoardWindowProbe]::IsFullScreen($boardWindow) } 'Returning from transparent board lost full screen.'
            $themeExport = Join-Path $env:RUNNER_TEMP "dboard-theme-$backgroundIndex.png"
            [DBoardWindowProbe]::Key($boardWindow,0x45,$true)
            Wait-For { [DBoardWindowProbe]::EnterFile($touch.Id,$themeExport) } 'Theme PNG picker could not be filled.'
            Wait-For { Test-Path -LiteralPath $themeExport } 'Board theme export did not finish.'
            $bitmap = [Drawing.Bitmap]::FromFile($themeExport)
            try {
                $color = $bitmap.GetPixel(10,10)
                $expected = @('0,0,0','255,255,255','18,51,50')[$backgroundIndex]
                if ("$($color.R),$($color.G),$($color.B)" -ne $expected) { throw "Incorrect board background: $color, expected $expected" }
                $center = $bitmap.GetPixel([int]($bitmap.Width/2),[int]($bitmap.Height/2))
                if ($center.R -lt 250 -or $center.G -gt 5 -or $center.B -gt 5) { throw 'Switching board themes lost the inserted picture.' }
            } finally { $bitmap.Dispose() }
        }
        "Overlay menu selection passed (close=$closeOverlay)."
    }
    if (-not $touch.WaitForExit(10000) -or [DBoardWindowProbe]::ExitCode($touchHandle) -ne 0) { throw 'Overlay close did not exit cleanly.' }
    'Transparent overlay, toolbar input exclusion, right-click/long-press menus, blackboard return and menu close passed.'
    # Lesson viewer: a two-page PDF, a text box on page 1 only, saved together with the PDF.
    $pdfFile = Join-Path $env:RUNNER_TEMP 'dboard-lesson.pdf'
    $lessonFile = Join-Path $env:RUNNER_TEMP 'dboard-lesson.dlesson'
    New-TestPdf $pdfFile
    $known = @($started)
    Send-Mode 4
    Wait-For { @(Get-AppProcesses | Where-Object { $_.Id -notin $known }).Count -eq 1 } 'The lesson viewer did not start.'
    $lesson = @(Get-AppProcesses | Where-Object { $_.Id -notin $known })[0]
    $started.Add($lesson.Id)
    Wait-For { [DBoardWindowProbe]::Find($lesson.Id,[string[]]$names[4]) -ne [IntPtr]::Zero } 'The lesson viewer window did not appear.'
    $lessonWindow = [DBoardWindowProbe]::Find($lesson.Id,[string[]]$names[4])
    [DBoardWindowProbe]::Key($lessonWindow,0x4F,$true)
    Wait-For { [DBoardWindowProbe]::EnterFile($lesson.Id,$pdfFile) } 'Lesson open picker could not be filled.'
    Invoke-AppUi $lesson.Id 'name:1 / 2'
    Invoke-AppUi $lesson.Id 'PenTool0'
    Invoke-AppUi $lesson.Id 'InsertTextTool' 'Invoke'
    Invoke-AppUi $lesson.Id 'FinishObjectEdit' 'Invoke'
    Invoke-AppUi $lesson.Id 'LessonNext' 'Invoke'
    Invoke-AppUi $lesson.Id 'name:2 / 2'
    Invoke-AppUi $lesson.Id 'LessonPrevious' 'Invoke'
    Invoke-AppUi $lesson.Id 'name:1 / 2'
    [DBoardWindowProbe]::Key($lessonWindow,0x53,$true)
    Wait-For { [DBoardWindowProbe]::EnterFile($lesson.Id,$lessonFile) } 'Lesson save picker could not be filled.'
    Wait-For { try { $null -ne (Read-ZipText $lessonFile 'lesson.json') } catch { $false } } 'The lesson was not saved.'
    $saved = Read-ZipText $lessonFile 'lesson.json' | ConvertFrom-Json
    if ($saved.Pages.Count -ne 2 -or -not $saved.Pages[0].Ink -or $saved.Pages[1].Ink) { $saved | ConvertTo-Json -Depth 5 | Out-Host; throw 'The lesson did not keep ink per page.' }
    if (-not (Read-ZipText $lessonFile $saved.Sources[0].Entry)) { throw 'The lesson file does not contain the PDF.' }
    if (((Read-ZipText $lessonFile ($saved.Pages[0].Ink + 'board.json')) | ConvertFrom-Json).Shapes.Count -ne 1) { throw 'The text on page 1 was not saved.' }
    $null = [DBoardWindowProbe]::Close($lessonWindow)
    if (-not $lesson.WaitForExit(10000)) { throw 'The saved lesson viewer did not close.' }
    'Lesson viewer: PDF pages, page buttons, ink kept per page and saved with the PDF.'
    # Classroom screens: lesson dashboard (steps, group scores) and the waiting screen, remembered in classroom.json.
    $classroomFile = Join-Path $env:LOCALAPPDATA 'DBoard/classroom.json'
    Remove-Item $classroomFile -ErrorAction SilentlyContinue
    $known = @($started)
    Send-Mode 5
    Wait-For { @(Get-AppProcesses | Where-Object { $_.Id -notin $known }).Count -eq 1 } 'The classroom screens did not start.'
    $classroomApp = @(Get-AppProcesses | Where-Object { $_.Id -notin $known })[0]
    $started.Add($classroomApp.Id)
    Wait-For { [DBoardWindowProbe]::Find($classroomApp.Id,[string[]]$names[5]) -ne [IntPtr]::Zero } 'The classroom window did not appear.'
    Invoke-AppUi $classroomApp.Id 'DashboardTime'
    Invoke-AppUi $classroomApp.Id 'DashboardNextStep' 'Invoke'
    Invoke-AppUi $classroomApp.Id 'GroupAdd1' 'Invoke'
    Invoke-AppUi $classroomApp.Id 'GroupAdd1' 'Invoke'
    foreach ($n in 1..8) { Invoke-AppUi $classroomApp.Id 'GroupMore' 'Invoke' }
    Invoke-AppUi $classroomApp.Id 'GroupAdd12'
    Wait-For {
        try { $c = Get-Content $classroomFile -Raw | ConvertFrom-Json; $c.Current -eq 1 -and $c.Scores[0] -eq 2 -and $c.Scores.Count -eq 12 } catch { $false }
    } 'The dashboard did not keep the lesson step and group score.'
    $classroomWindow = [DBoardWindowProbe]::Find($classroomApp.Id,[string[]]$names[5])
    Start-Sleep -Milliseconds 500
    Save-WindowPicture $classroomWindow 'classroom-dashboard'
    # Grouping: a class list, random groups, and the scoreboard showing them.
    Invoke-AppUi $classroomApp.Id 'ClassroomGrouping' 'Invoke'
    Invoke-AppUi $classroomApp.Id 'GroupingEditNames' 'Invoke'
    & "$env:WINDIR/System32/WindowsPowerShell/v1.0/powershell.exe" -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'UiAction.ps1') -ProcessId $classroomApp.Id -AutomationId 'GroupingNames' -Action Text -Text "Ann`nBen`nCho`nDan`nEve"
    if ($LASTEXITCODE -ne 0) { throw 'Could not type the class list.' }
    [DBoardWindowProbe]::Key($classroomWindow,0x1b)
    Invoke-AppUi $classroomApp.Id 'GroupingFewer' 'Invoke'
    Invoke-AppUi $classroomApp.Id 'GroupingShuffle' 'Invoke'
    Wait-For {
        try { $c = Get-Content $classroomFile -Raw | ConvertFrom-Json; $c.Students.Count -eq 5 -and $c.Groups.Count -eq 11 -and $c.Scores.Count -eq 11 -and (@($c.Groups | ForEach-Object { $_ }) | Measure-Object).Count -eq 5 } catch { $false }
    } 'Random grouping did not put the 5 students into the 11 groups.'
    Save-WindowPicture $classroomWindow 'classroom-grouping'
    Invoke-AppUi $classroomApp.Id 'ClassroomScoreboard' 'Invoke'
    Invoke-AppUi $classroomApp.Id 'ScoreboardAdd11'
    Save-WindowPicture $classroomWindow 'classroom-scoreboard'
    # The same points as magnets on each group's card.
    Invoke-AppUi $classroomApp.Id 'ScoreboardAdd11' 'Invoke'
    Invoke-AppUi $classroomApp.Id 'ScoreboardLookMagnets' 'Invoke'
    Wait-For { try { (Get-Content $classroomFile -Raw | ConvertFrom-Json).ScoreMagnets } catch { $false } } 'The scoreboard magnet view was not remembered.'
    Invoke-AppUi $classroomApp.Id 'ScoreboardAdd11' 'Invoke'
    # Each point is a magnet with its own spot on the card (two numbers per magnet).
    Wait-For { try { $c = Get-Content $classroomFile -Raw | ConvertFrom-Json; @($c.MagnetSpots[10]).Count -eq 2 * $c.Scores[10] -and $c.Scores[10] -ge 2 } catch { $false } } 'The magnets did not get their spots on the card.'
    Save-WindowPicture $classroomWindow 'classroom-scoreboard-magnets'
    Invoke-AppUi $classroomApp.Id 'ScoreboardMagnetsTidy' 'Invoke'
    Save-WindowPicture $classroomWindow 'classroom-scoreboard-magnets-tidy'
    Invoke-AppUi $classroomApp.Id 'ScoreboardLookNumbers' 'Invoke'
    Wait-For { try { -not (Get-Content $classroomFile -Raw | ConvertFrom-Json).ScoreMagnets } catch { $false } } 'Back to numbers was not remembered.'
    Invoke-AppUi $classroomApp.Id 'ScoreboardSubtract11' 'Invoke'
    'Grouping: class list, random groups of the same number as the scoreboard, scoreboard shown.'
    Invoke-AppUi $classroomApp.Id 'ClassroomWaiting' 'Invoke'
    Invoke-AppUi $classroomApp.Id 'WaitingClock'
    Start-Sleep -Milliseconds 500
    Save-WindowPicture $classroomWindow 'classroom-waiting'
    Wait-For { try { (Get-Content $classroomFile -Raw | ConvertFrom-Json).Waiting } catch { $false } } 'The waiting screen choice was not remembered.'
    $null = [DBoardWindowProbe]::Close([DBoardWindowProbe]::Find($classroomApp.Id,[string[]]$names[5]))
    if (-not $classroomApp.WaitForExit(10000)) { throw 'The classroom window did not close.' }
    'Classroom screens: dashboard step and group score saved, waiting screen shown.'
    # The timer also opens in its own window from the start window.
    Send-Mode 0
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$launcherNames) -ne [IntPtr]::Zero } 'Launcher did not reopen for the timer.'
    Invoke-AppUi $tray.Id 'LauncherTimer' 'Invoke'
    $timerNames = [string[]]@("DBoard · $($english.Timer)","DBoard · $($korean.Timer)")
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$timerNames) -ne [IntPtr]::Zero } 'The timer window did not open.'
    # One timer with several looks; big digital numbers first.
    Invoke-AppUi $tray.Id 'DialTimerStyle4' 'Invoke'
    Invoke-AppUi $tray.Id 'DialTimerPreset1' 'Invoke'
    $timerTime = Invoke-AppUi $tray.Id 'DialTimerTime' 'Read'
    if (-not ($timerTime -match 'name=\[01:00\]')) { throw "The timer preset did not set 1 minute: $timerTime" }
    Save-WindowPicture ([DBoardWindowProbe]::Find($tray.Id,$timerNames)) 'timer-digital'
    $null = [DBoardWindowProbe]::Close([DBoardWindowProbe]::Find($tray.Id,$timerNames))
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$timerNames) -eq [IntPtr]::Zero } 'The timer window did not close.'
    if (-not (Get-Process -Id $tray.Id -ErrorAction SilentlyContinue)) { throw 'Closing the timer window ended the tray.' }
    'Timer window: opened from the start window, preset, closed.'
    # Theme, monitor and the pen button live in a settings window opened from the start window.
    $settingsNames = [string[]]@("DBoard · $($english.AppSettings)","DBoard · $($korean.AppSettings)")
    Send-Mode 0
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$launcherNames) -ne [IntPtr]::Zero } 'Launcher did not reopen for the settings.'
    Invoke-AppUi $tray.Id 'LauncherMonitor' 'Hidden'
    Invoke-AppUi $tray.Id 'LauncherSettings' 'Invoke'
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$settingsNames) -ne [IntPtr]::Zero } 'The settings window did not open.'
    Invoke-AppUi $tray.Id 'LauncherMonitor'
    Invoke-AppUi $tray.Id 'SettingsTheme'
    Invoke-AppUi $tray.Id 'LauncherPenButton'
    Invoke-AppUi $tray.Id 'SettingsPenOnTop'
    Invoke-AppUi $tray.Id 'SettingsCameraSendOpensBoard'
    # Start with Windows: a Run entry for this user, taken away again when unchecked.
    $runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    Invoke-AppUi $tray.Id 'SettingsAutoStart' 'Invoke'
    Wait-For { (Get-ItemProperty -Path $runKey -Name DBoard -ErrorAction SilentlyContinue).DBoard -match '--startup' } 'Start with Windows did not add the Run entry.'
    Invoke-AppUi $tray.Id 'SettingsStartHidden'
    Invoke-AppUi $tray.Id 'SettingsStartDDays'
    Invoke-AppUi $tray.Id 'SettingsAutoStart' 'Invoke'
    Wait-For { $null -eq (Get-ItemProperty -Path $runKey -Name DBoard -ErrorAction SilentlyContinue) } 'Turning off start with Windows did not remove the Run entry.'
    Save-WindowPicture ([DBoardWindowProbe]::Find($tray.Id,$settingsNames)) 'settings'
    $null = [DBoardWindowProbe]::Close([DBoardWindowProbe]::Find($tray.Id,$settingsNames))
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$settingsNames) -eq [IntPtr]::Zero } 'The settings window did not close.'
    if (-not (Get-Process -Id $tray.Id -ErrorAction SilentlyContinue)) { throw 'Closing the settings window ended the tray.' }
    'Settings window: opened from the start window, closed.'
    $qrNames = [string[]]@("DBoard · $($english.QrCode)","DBoard · $($korean.QrCode)")
    Send-Mode 0
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$launcherNames) -ne [IntPtr]::Zero } 'Launcher did not reopen for the QR code.'
    Invoke-AppUi $tray.Id 'LauncherQr' 'Invoke'
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$qrNames) -ne [IntPtr]::Zero } 'The QR code window did not open.'
    Invoke-AppUi $tray.Id 'QrWindowText' 'Text' 'https://example.com/class'
    Invoke-AppUi $tray.Id 'QrWindowNote' 'Read'
    Invoke-AppUi $tray.Id 'QrWindowCopy' 'Read'
    Invoke-AppUi $tray.Id 'QrWindowCopy' 'Invoke'
    Invoke-AppUi $tray.Id 'QrWindowNote' 'Read'
    $null = [DBoardWindowProbe]::Close([DBoardWindowProbe]::Find($tray.Id,$qrNames))
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$qrNames) -eq [IntPtr]::Zero } 'The QR code window did not close.'
    'QR code window: opened from the start window, made and copied a code, closed.'
    # The number magnet board: touch numbers on, take all off and undo, boys and girls apart; remembered after closing.
    $numberNames = [string[]]@("DBoard · $($english.NumberBoard)","DBoard · $($korean.NumberBoard)")
    $numberFile = Join-Path $env:LOCALAPPDATA 'DBoard/numberboard.json'
    Send-Mode 0
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$launcherNames) -ne [IntPtr]::Zero } 'Launcher did not reopen for the number board.'
    Invoke-AppUi $tray.Id 'LauncherNumberBoard' 'Invoke'
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$numberNames) -ne [IntPtr]::Zero } 'The number board window did not open.'
    Invoke-AppUi $tray.Id 'NumberBoard3' 'Invoke'
    Invoke-AppUi $tray.Id 'NumberBoard5' 'Invoke'
    Wait-For { try { $n = (Get-Content $numberFile -Raw | ConvertFrom-Json).Boards[0]; @($n.On).Count -eq 2 -and 3 -in $n.On -and 5 -in $n.On } catch { $false } } 'Touching numbers 3 and 5 did not put their magnets on.'
    Invoke-AppUi $tray.Id 'NumberBoardCount' 'Read'
    Save-WindowPicture ([DBoardWindowProbe]::Find($tray.Id,$numberNames)) 'number-board'
    Invoke-AppUi $tray.Id 'NumberBoardClear' 'Invoke'
    Wait-For { try { @((Get-Content $numberFile -Raw | ConvertFrom-Json).Boards[0].On).Count -eq 0 } catch { $false } } 'Take all off did not clear the board.'
    Invoke-AppUi $tray.Id 'NumberBoardClear' 'Invoke'
    Wait-For { try { @((Get-Content $numberFile -Raw | ConvertFrom-Json).Boards[0].On).Count -eq 2 } catch { $false } } 'Undo did not put the magnets back.'
    # A second board (tab) has its own magnets; the first keeps its two.
    Invoke-AppUi $tray.Id 'NumberBoardAddTab' 'Invoke'
    Invoke-AppUi $tray.Id 'NumberBoard7' 'Invoke'
    Wait-For { try { $b = (Get-Content $numberFile -Raw | ConvertFrom-Json).Boards; $b.Count -eq 2 -and @($b[1].On).Count -eq 1 -and 7 -in $b[1].On -and @($b[0].On).Count -eq 2 } catch { $false } } 'A second board did not keep its own magnets.'
    Invoke-AppUi $tray.Id 'NumberBoardTab0' 'Invoke'
    Invoke-AppUi $tray.Id 'NumberBoardSettings' 'Invoke'
    Invoke-AppUi $tray.Id 'NumberBoardSplit' 'Invoke'
    Wait-For { try { (Get-Content $numberFile -Raw | ConvertFrom-Json).SplitGender } catch { $false } } 'Boys and girls apart was not remembered.'
    Invoke-AppUi $tray.Id 'NumberBoard51' 'Visible'
    $numberWindow = [DBoardWindowProbe]::Find($tray.Id,$numberNames)
    $null = [DBoardWindowProbe]::Close($numberWindow)
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$numberNames) -eq [IntPtr]::Zero } 'The number board window did not close.'
    # Pictures chosen in the settings (copied into the DBoard folder) show on the magnets and behind the board.
    $pictureBytes = [Convert]::FromBase64String('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==')
    [IO.File]::WriteAllBytes((Join-Path $env:LOCALAPPDATA 'DBoard/numberboard-magnet-test.png'), $pictureBytes)
    [IO.File]::WriteAllBytes((Join-Path $env:LOCALAPPDATA 'DBoard/numberboard-board-test.png'), $pictureBytes)
    $numberData = Get-Content $numberFile -Raw | ConvertFrom-Json
    $numberData.MagnetPicture = 'numberboard-magnet-test.png'
    $numberData.BoardPicture = 'numberboard-board-test.png'
    [IO.File]::WriteAllText($numberFile, ($numberData | ConvertTo-Json -Depth 8))
    # Opened again the way the classroom screens and the board ask for it (the tray's "number board" command).
    Send-Mode 252
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$numberNames) -ne [IntPtr]::Zero } 'The number board window did not open again from the board command.'
    Wait-For { "$(Invoke-AppUi $tray.Id 'NumberBoardCount' 'Read')" -like '*status=`[magnet=1 board=1`]*' } 'The chosen pictures did not show on the number board.'
    Invoke-AppUi $tray.Id 'NumberBoard3' 'Read'
    Invoke-AppUi $tray.Id 'NumberBoard51' 'Visible'
    Save-WindowPicture ([DBoardWindowProbe]::Find($tray.Id,$numberNames)) 'number-board-split'
    $null = [DBoardWindowProbe]::Close([DBoardWindowProbe]::Find($tray.Id,$numberNames))
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$numberNames) -eq [IntPtr]::Zero } 'The number board window did not close again.'
    'Number board: magnets on, all off and undo, boys and girls apart, remembered after closing, opened by the board command.'
    # Class tools in their own card windows: roulette (opened the way the board asks), lots, dice, clock, magnifier.
    function Close-Tool([string[]]$Names) {
        $null = [DBoardWindowProbe]::Close([DBoardWindowProbe]::Find($tray.Id,$Names))
        Wait-For { [DBoardWindowProbe]::Find($tray.Id,$Names) -eq [IntPtr]::Zero } "The tool window $($Names[0]) did not close."
    }
    function Tool-Names([string]$Key) { [string[]]@("DBoard · $($english.$Key)","DBoard · $($korean.$Key)") }
    $rouletteNames = Tool-Names 'Roulette'
    Send-Mode 227 # 0xE0 + 3: the roulette, the fourth class tool
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$rouletteNames) -ne [IntPtr]::Zero } 'The roulette did not open from the board command.'
    Invoke-AppUi $tray.Id 'RouletteSpin' 'Invoke'
    Start-Sleep -Seconds 5
    $spun = Invoke-AppUi $tray.Id 'RouletteResult' 'Read'
    $spun
    if (-not ($spun -match 'name=\[[1-6]\]')) { throw "The roulette did not stop on an item: $spun" }
    # Items typed with commas on one line become the wheel's items.
    Invoke-AppUi $tray.Id 'RouletteEdit' 'Invoke'
    Invoke-AppUi $tray.Id 'RouletteItems' 'Text' 'pizza, ramen, burger'
    Invoke-AppUi $tray.Id 'RouletteApply' 'Invoke'
    Invoke-AppUi $tray.Id 'RouletteSpin' 'Invoke'
    Start-Sleep -Seconds 5
    $spun = Invoke-AppUi $tray.Id 'RouletteResult' 'Read'
    $spun
    if (-not ($spun -match 'name=\[(pizza|ramen|burger)\]')) { throw "The roulette did not use the typed items: $spun" }
    Save-WindowPicture ([DBoardWindowProbe]::Find($tray.Id,$rouletteNames)) 'tool-roulette'
    Close-Tool $rouletteNames
    Send-Mode 0
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$launcherNames) -ne [IntPtr]::Zero } 'Launcher did not reopen for the class tools.'
    $lotteryNames = Tool-Names 'Lottery'
    Invoke-AppUi $tray.Id 'LauncherLottery' 'Invoke'
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$lotteryNames) -ne [IntPtr]::Zero } 'Draw lots did not open.'
    Invoke-AppUi $tray.Id 'LotteryDraw' 'Invoke'
    Start-Sleep -Seconds 2
    $lot = Invoke-AppUi $tray.Id 'LotteryCard' 'Read'
    $lot
    if (-not ($lot -match 'name=\[\d+\]')) { throw "Draw lots did not show a number: $lot" }
    Invoke-AppUi $tray.Id 'LotteryLeft' 'Read'
    # Boys and girls apart: draw only from the girls (51 to 62 by default).
    Invoke-AppUi $tray.Id 'LotterySettings' 'Invoke'
    Invoke-AppUi $tray.Id 'LotterySplit' 'Invoke'
    Invoke-AppUi $tray.Id 'LotteryApply' 'Invoke'
    Invoke-AppUi $tray.Id 'LotteryPool2' 'Invoke'
    Invoke-AppUi $tray.Id 'LotteryDraw' 'Invoke'
    Start-Sleep -Seconds 2
    $girl = Invoke-AppUi $tray.Id 'LotteryCard' 'Read'
    $girl
    if (-not ($girl -match 'name=\[(5[1-9]|6[0-2])\]')) { throw "Draw lots did not draw a girl's number: $girl" }
    Save-WindowPicture ([DBoardWindowProbe]::Find($tray.Id,$lotteryNames)) 'tool-lottery'
    Close-Tool $lotteryNames
    $diceNames = Tool-Names 'Dice'
    Invoke-AppUi $tray.Id 'LauncherDice' 'Invoke'
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$diceNames) -ne [IntPtr]::Zero } 'The dice did not open.'
    Invoke-AppUi $tray.Id 'DiceRoll' 'Invoke'
    Start-Sleep -Seconds 2
    $rolled = Invoke-AppUi $tray.Id 'DiceTotal' 'Read'
    $rolled
    if (-not ($rolled -match '\d')) { throw "The dice did not show a total: $rolled" }
    Save-WindowPicture ([DBoardWindowProbe]::Find($tray.Id,$diceNames)) 'tool-dice'
    Close-Tool $diceNames
    # One clock window with tabs: digital, analog, world time.
    $clockNames = Tool-Names 'Clock'
    Invoke-AppUi $tray.Id 'LauncherClock' 'Invoke'
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$clockNames) -ne [IntPtr]::Zero } 'The clock did not open.'
    Invoke-AppUi $tray.Id 'ClockTab0' 'Invoke'
    $clock = Invoke-AppUi $tray.Id 'ClockTime' 'Read'
    $clock
    if (-not ($clock -match '\d:\d\d')) { throw "The clock did not show the time: $clock" }
    Save-WindowPicture ([DBoardWindowProbe]::Find($tray.Id,$clockNames)) 'tool-clock'
    # The other looks: LED segments and flip cards still read out the time.
    foreach ($clockLook in 0,2,1) {
        Invoke-AppUi $tray.Id "ClockLook$clockLook" 'Invoke'
        Start-Sleep -Milliseconds 600
        $clock = Invoke-AppUi $tray.Id 'ClockTime' 'Read'
        if (-not ($clock -match '\d:\d\d')) { throw "The clock look $clockLook did not show the time: $clock" }
        Save-WindowPicture ([DBoardWindowProbe]::Find($tray.Id,$clockNames)) "tool-clock-look$clockLook"
    }
    Close-Tool $clockNames
    # The group scoreboard as a card window: the start window's button and the board's class tools open it.
    $scoreNames = Tool-Names 'GroupScoreboard'
    $scoreFile = Join-Path $env:LOCALAPPDATA 'DBoard/classroom.json'
    Send-Mode 0
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$launcherNames) -ne [IntPtr]::Zero } 'Launcher did not reopen for the scoreboard.'
    Invoke-AppUi $tray.Id 'LauncherScoreboard' 'Invoke'
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$scoreNames) -ne [IntPtr]::Zero } 'The scoreboard card window did not open.'
    $before = (Get-Content $scoreFile -Raw | ConvertFrom-Json).Scores[0]
    Invoke-AppUi $tray.Id 'ToolScoreAdd1' 'Invoke'
    Wait-For { try { (Get-Content $scoreFile -Raw | ConvertFrom-Json).Scores[0] -eq $before + 1 } catch { $false } } 'The scoreboard card did not add a point.'
    Invoke-AppUi $tray.Id 'ToolScoreMagnets' 'Invoke'
    Wait-For { try { (Get-Content $scoreFile -Raw | ConvertFrom-Json).ScoreMagnets } catch { $false } } 'The scoreboard card did not switch to magnets.'
    Save-WindowPicture ([DBoardWindowProbe]::Find($tray.Id,$scoreNames)) 'tool-scoreboard'
    Invoke-AppUi $tray.Id 'ToolScoreSubtract1' 'Invoke'
    Invoke-AppUi $tray.Id 'ToolScoreNumbers' 'Invoke'
    Close-Tool $scoreNames
    # D-days as widgets of their own, like sticky notes: a new one asks for its name and date, then counts.
    $ddayNames = Tool-Names 'DDay'
    $ddayFile = Join-Path $env:LOCALAPPDATA 'DBoard/ddays.json'
    Invoke-AppUi $tray.Id 'LauncherDDay' 'Invoke'
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$ddayNames) -ne [IntPtr]::Zero } 'The D-day widget did not open.'
    Invoke-AppUi $tray.Id 'DDayName' 'Text' 'Field trip'
    Invoke-AppUi $tray.Id 'DDaySave' 'Invoke'
    $dday = Invoke-AppUi $tray.Id 'DDayCount' 'Read'
    if (-not ($dday -match 'name=\[D-7\]')) { throw "The D-day did not count 7 days: $dday" }
    Wait-For { try { (Get-Content $ddayFile -Raw) -match 'Field trip' } catch { $false } } 'The D-day was not kept.'
    Invoke-AppUi $tray.Id 'DDayPin' 'Invoke'
    Wait-For { try { (Get-Content $ddayFile -Raw | ConvertFrom-Json)[0].OnTop } catch { $false } } 'The D-day pin was not kept.'
    Save-WindowPicture ([DBoardWindowProbe]::Find($tray.Id,$ddayNames)) 'tool-dday'
    Invoke-AppUi $tray.Id 'DDayClose' 'Invoke'
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$ddayNames) -eq [IntPtr]::Zero } 'The D-day widget did not close.'
    Wait-For { try { -not ((Get-Content $ddayFile -Raw | ConvertFrom-Json)[0].Open) } catch { $false } } 'The closed D-day was not remembered as closed.'
    Send-Mode 0
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$launcherNames) -ne [IntPtr]::Zero } 'Launcher did not reopen after the D-day.'
    # The calendar widget on the desktop: an event typed with its time lands on the chosen day and is kept.
    $calendarNames = Tool-Names 'Calendar'
    $calendarFile = Join-Path $env:LOCALAPPDATA 'DBoard/calendar.json'
    Invoke-AppUi $tray.Id 'LauncherCalendar' 'Invoke'
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$calendarNames) -ne [IntPtr]::Zero } 'The calendar widget did not open.'
    Invoke-AppUi $tray.Id 'CalendarEntryText' 'Text' '9:00 Parent meeting'
    Invoke-AppUi $tray.Id 'CalendarEntryAdd' 'Invoke'
    $event = Invoke-AppUi $tray.Id 'CalendarEvent0' 'Read'
    if (-not ($event -match 'name=\[Parent meeting\]')) { throw "The calendar did not show the new event: $event" }
    Wait-For { try { $entry = (Get-Content $calendarFile -Raw | ConvertFrom-Json).Entries[0]; $entry.Time -eq '09:00' -and $entry.Date -eq (Get-Date -Format 'yyyy-MM-dd') } catch { $false } } 'The calendar event was not kept with its time and day.'
    Invoke-AppUi $tray.Id 'CalendarNext' 'Invoke'
    Invoke-AppUi $tray.Id 'CalendarToday' 'Invoke'
    Save-WindowPicture ([DBoardWindowProbe]::Find($tray.Id,$calendarNames)) 'tool-calendar'
    Invoke-AppUi $tray.Id 'CalendarDelete0' 'Invoke'
    Wait-For { try { @((Get-Content $calendarFile -Raw | ConvertFrom-Json).Entries).Count -eq 0 } catch { $false } } 'The calendar event was not deleted.'
    Invoke-AppUi $tray.Id 'CalendarClose' 'Invoke'
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$calendarNames) -eq [IntPtr]::Zero } 'The calendar widget did not close.'
    Wait-For { try { -not (Get-Content $calendarFile -Raw | ConvertFrom-Json).Open } catch { $false } } 'The closed calendar was not remembered as closed.'
    $noteNames = Tool-Names 'StickyNotes'
    $notesFile = Join-Path $env:LOCALAPPDATA 'DBoard/notes.json'
    Invoke-AppUi $tray.Id 'LauncherStickyNotes' 'Invoke'
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$noteNames) -ne [IntPtr]::Zero } 'The sticky note did not open.'
    Invoke-AppUi $tray.Id 'StickyNoteText' 'Text' 'Bring crayons'
    Wait-For { try { (Get-Content $notesFile -Raw) -match 'Bring crayons' } catch { $false } } 'The sticky note did not keep its text.'
    # Formatting like Windows Sticky Notes, and the list of every note.
    Invoke-AppUi $tray.Id 'StickyNoteBold' 'Invoke'
    Invoke-AppUi $tray.Id 'StickyNoteBullets'
    Invoke-AppUi $tray.Id 'StickyNoteAlign' 'Invoke'
    Invoke-AppUi $tray.Id 'StickyNoteAlignRight' 'Invoke'
    $align = Invoke-AppUi $tray.Id 'StickyNoteAlign' 'Read'
    if (-not ($align -match 'status=\[StickyNoteAlignRight\]')) { throw "The note's line was not aligned right: $align" }
    # The list of every note: a window of its own, with a search box.
    $noteListNames = Tool-Names 'NoteList'
    Invoke-AppUi $tray.Id 'StickyNoteList' 'Invoke'
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$noteListNames) -ne [IntPtr]::Zero } 'The list of notes did not open.'
    Invoke-AppUi $tray.Id 'StickyNoteSearch' 'Text' 'crayons'
    Start-Sleep -Milliseconds 600
    $found = Invoke-AppUi $tray.Id 'StickyNoteListItem0' 'Read'
    $found
    if (-not ($found -match 'Bring crayons')) { throw "The note search did not find the note: $found" }
    Save-WindowPicture ([DBoardWindowProbe]::Find($tray.Id,$noteListNames)) 'tool-sticky-note-list'
    Invoke-AppUi $tray.Id 'StickyNoteListClose' 'Invoke'
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$noteListNames) -eq [IntPtr]::Zero } 'The list of notes did not close.'
    Save-WindowPicture ([DBoardWindowProbe]::Find($tray.Id,$noteNames)) 'tool-sticky-note'
    Invoke-AppUi $tray.Id 'StickyNoteClose' 'Invoke'
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$noteNames) -eq [IntPtr]::Zero } 'The sticky note did not close.'
    Wait-For { try { -not ((Get-Content $notesFile -Raw | ConvertFrom-Json)[0].Open) } catch { $false } } 'The closed sticky note was not remembered as closed.'
    Send-Mode 0
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$launcherNames) -ne [IntPtr]::Zero } 'Launcher did not reopen after the sticky note.'
    # The clock's other tabs: a wall clock with hands, and the world's time in a few cities.
    Invoke-AppUi $tray.Id 'LauncherClock' 'Invoke'
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$clockNames) -ne [IntPtr]::Zero } 'The clock did not open again.'
    Invoke-AppUi $tray.Id 'ClockTab1' 'Invoke'
    $tab = Invoke-AppUi $tray.Id 'ClockTab1' 'Read'
    if (-not ($tab -match 'status=\[selected\]')) { throw "The analog tab was not chosen: $tab" }
    $analog = Invoke-AppUi $tray.Id 'AnalogClockDate' 'Read'
    $analog
    # The card's "large" button fills the screen, and goes back.
    $clockWindow = [DBoardWindowProbe]::Find($tray.Id,$clockNames)
    $smallHeight = [DBoardWindowProbe]::WindowHeight($clockWindow)
    Invoke-AppUi $tray.Id 'ClockExpand' 'Invoke'
    Wait-For { [DBoardWindowProbe]::WindowHeight($clockWindow) -gt $smallHeight + 50 } 'The large button did not make the clock larger.'
    Save-WindowPicture $clockWindow 'tool-analog-clock'
    Invoke-AppUi $tray.Id 'ClockExpand' 'Invoke'
    Wait-For { [Math]::Abs([DBoardWindowProbe]::WindowHeight($clockWindow) - $smallHeight) -lt 4 } 'The clock did not go back to its size.'
    Invoke-AppUi $tray.Id 'ClockTab2' 'Invoke'
    $world = Invoke-AppUi $tray.Id 'WorldClockTime0' 'Read'
    if (-not ($world -match '\d:\d\d|\d\d:\d\d')) { throw "The world clock did not show a time: $world" }
    Save-WindowPicture ([DBoardWindowProbe]::Find($tray.Id,$clockNames)) 'tool-world-clock'
    Close-Tool $clockNames
    # Clock practice, a tool of its own: the hands stand still and turn by taps (or a drag), the time read out below.
    $practiceNames = Tool-Names 'ClockLearn'
    Invoke-AppUi $tray.Id 'LauncherClockLearn' 'Invoke'
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$practiceNames) -ne [IntPtr]::Zero } 'Clock practice did not open.'
    Invoke-AppUi $tray.Id 'AnalogClockNow' 'Invoke'
    $before = Invoke-AppUi $tray.Id 'AnalogClockDate' 'Read'
    Invoke-AppUi $tray.Id 'AnalogClockForward' 'Invoke'
    Invoke-AppUi $tray.Id 'AnalogClockHourForward' 'Invoke'
    $after = Invoke-AppUi $tray.Id 'AnalogClockDate' 'Read'
    $after
    if (-not ($after -match 'status=\[[^\]]*\d') -or "$after" -eq "$before") { throw "Clock practice did not turn the hands: $before / $after" }
    Save-WindowPicture ([DBoardWindowProbe]::Find($tray.Id,$practiceNames)) 'tool-analog-practice'
    Close-Tool $practiceNames
    # The noise meter: with no microphone a message says so and the meter stays closed; with one it listens.
    $noiseNames = Tool-Names 'NoiseMeter'
    Invoke-AppUi $tray.Id 'LauncherNoiseMeter' 'Invoke'
    Wait-For { [DBoardWindowProbe]::FindClass($tray.Id,'#32770') -ne [IntPtr]::Zero -or [DBoardWindowProbe]::Find($tray.Id,$noiseNames) -ne [IntPtr]::Zero } 'The noise meter neither opened nor said there is no microphone.'
    if ([DBoardWindowProbe]::Find($tray.Id,$noiseNames) -ne [IntPtr]::Zero) {
        Start-Sleep -Seconds 1
        Invoke-AppUi $tray.Id 'NoiseMeterStatus' 'Read'
        Save-WindowPicture ([DBoardWindowProbe]::Find($tray.Id,$noiseNames)) 'tool-noise-meter'
        Close-Tool $noiseNames
        'Noise meter: a microphone was found and the meter opened.'
    } else {
        $null = [DBoardWindowProbe]::Answer([DBoardWindowProbe]::FindClass($tray.Id,'#32770'),2) # an OK-only box's button has id 2
        Wait-For { [DBoardWindowProbe]::FindClass($tray.Id,'#32770') -eq [IntPtr]::Zero } 'The no-microphone message did not close.'
        if ([DBoardWindowProbe]::Find($tray.Id,$noiseNames) -ne [IntPtr]::Zero) { throw 'The noise meter opened without a microphone.' }
        'Noise meter: no microphone, a message instead of the meter.'
    }
    # The wireless microphone: like the noise meter, a message when there is no microphone; with one, the window.
    $micNames = Tool-Names 'WirelessMic'
    Invoke-AppUi $tray.Id 'LauncherWirelessMic' 'Invoke'
    Wait-For { [DBoardWindowProbe]::FindClass($tray.Id,'#32770') -ne [IntPtr]::Zero -or [DBoardWindowProbe]::Find($tray.Id,$micNames) -ne [IntPtr]::Zero } 'The wireless microphone neither opened nor said there is no microphone.'
    if ([DBoardWindowProbe]::Find($tray.Id,$micNames) -ne [IntPtr]::Zero) {
        Invoke-AppUi $tray.Id 'WirelessMicToggle' 'Read'
        Save-WindowPicture ([DBoardWindowProbe]::Find($tray.Id,$micNames)) 'tool-wireless-mic'
        Close-Tool $micNames
    } else {
        $null = [DBoardWindowProbe]::Answer([DBoardWindowProbe]::FindClass($tray.Id,'#32770'),2)
        Wait-For { [DBoardWindowProbe]::FindClass($tray.Id,'#32770') -eq [IntPtr]::Zero } 'The wireless microphone message did not close.'
        'Wireless microphone: no microphone, a message instead.'
    }
    # Seats and groups from the class list (numbers when there are no names), kept apart where asked.
    $seatsNames = Tool-Names 'Seats'
    $classroomFile = Join-Path $env:LOCALAPPDATA 'DBoard/classroom.json'
    $classroomBefore = if (Test-Path $classroomFile) { Get-Content $classroomFile -Raw } else { $null }
    Invoke-AppUi $tray.Id 'LauncherSeats' 'Invoke'
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$seatsNames) -ne [IntPtr]::Zero } 'The seats tool did not open.'
    Invoke-AppUi $tray.Id 'SeatsModeSeats' 'Invoke'
    $seat = Invoke-AppUi $tray.Id 'Seat0' 'Read'
    if (-not ($seat -match 'name=\[.+\]')) { throw "The seating chart showed no seat: $seat" }
    Invoke-AppUi $tray.Id 'SeatsShuffle' 'Invoke'
    Start-Sleep -Seconds 2
    Save-WindowPicture ([DBoardWindowProbe]::Find($tray.Id,$seatsNames)) 'tool-seats'
    Invoke-AppUi $tray.Id 'SeatsModeGroups' 'Invoke'
    Invoke-AppUi $tray.Id 'SeatsShuffle' 'Invoke'
    Start-Sleep -Seconds 2
    $group = Invoke-AppUi $tray.Id 'SeatsGroup0' 'Read'
    $group
    if (-not ($group -match 'status=\[[^\]]+\]')) { throw "The first group has no one in it: $group" }
    Invoke-AppUi $tray.Id 'SeatsToScoreboard' 'Invoke'
    Wait-For { try { (Get-Content $classroomFile -Raw | ConvertFrom-Json).Groups.Count -ge 2 } catch { $false } } 'The groups did not go to the scoreboard.'
    Save-WindowPicture ([DBoardWindowProbe]::Find($tray.Id,$seatsNames)) 'tool-groups'
    Invoke-AppUi $tray.Id 'SeatsModeSeats' 'Invoke'
    Close-Tool $seatsNames
    if ($null -ne $classroomBefore) { Set-Content -Path $classroomFile -Value $classroomBefore -NoNewline } else { Remove-Item $classroomFile -ErrorAction SilentlyContinue }
    # The pointer highlight follows the mouse in a click-through window, and goes away when turned off.
    $pointerNames = Tool-Names 'PointerHighlight'
    Invoke-AppUi $tray.Id 'LauncherPointerHighlight' 'Invoke'
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$pointerNames) -ne [IntPtr]::Zero } 'The pointer highlight tool did not open.'
    Invoke-AppUi $tray.Id 'PointerShape0' 'Invoke'
    Invoke-AppUi $tray.Id 'PointerHighlightToggle' 'Invoke'
    Wait-For { [DBoardWindowProbe]::FindClass($tray.Id,'DBoardPointer') -ne [IntPtr]::Zero } 'The pointer highlight did not appear.'
    Invoke-AppUi $tray.Id 'PointerColor3' 'Invoke'
    Invoke-AppUi $tray.Id 'PointerShape2' 'Invoke'
    Start-Sleep -Milliseconds 300
    if ([DBoardWindowProbe]::FindClass($tray.Id,'DBoardPointer') -eq [IntPtr]::Zero) { throw 'The spotlight did not appear.' }
    Invoke-AppUi $tray.Id 'PointerShape0' 'Invoke'
    $pointerState = Invoke-AppUi $tray.Id 'PointerHighlightToggle' 'Read'
    if (-not ($pointerState -match 'status=\[on\]')) { throw "The pointer highlight is not shown as on: $pointerState" }
    Invoke-AppUi $tray.Id 'PointerHighlightToggle' 'Invoke'
    Wait-For { [DBoardWindowProbe]::FindClass($tray.Id,'DBoardPointer') -eq [IntPtr]::Zero } 'The pointer highlight did not go away.'
    Close-Tool $pointerNames
    # Quick vote and O/X quiz: taps count, the result can be hidden, reset starts again.
    $voteNames = Tool-Names 'Vote'
    Invoke-AppUi $tray.Id 'LauncherVote' 'Invoke'
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$voteNames) -ne [IntPtr]::Zero } 'The vote tool did not open.'
    Invoke-AppUi $tray.Id 'VoteModeOx' 'Invoke'
    Invoke-AppUi $tray.Id 'VoteOption0' 'Invoke'
    Invoke-AppUi $tray.Id 'VoteOption0' 'Invoke'
    Invoke-AppUi $tray.Id 'VoteOption1' 'Invoke'
    $vote = Invoke-AppUi $tray.Id 'VoteCount0' 'Read'
    if (-not ($vote -match 'status=\[2\]')) { throw "The vote did not count two O votes: $vote" }
    Save-WindowPicture ([DBoardWindowProbe]::Find($tray.Id,$voteNames)) 'tool-vote'
    Invoke-AppUi $tray.Id 'VoteModeChoices' 'Invoke'
    Invoke-AppUi $tray.Id 'VoteOption3' 'Visible'
    Invoke-AppUi $tray.Id 'VoteModeOx' 'Invoke'
    Close-Tool $voteNames
    # The activity sign shows the chosen sign big.
    $signNames = Tool-Names 'Sign'
    Invoke-AppUi $tray.Id 'LauncherSign' 'Invoke'
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$signNames) -ne [IntPtr]::Zero } 'The activity sign did not open.'
    Invoke-AppUi $tray.Id 'Sign2' 'Invoke'
    $sign = Invoke-AppUi $tray.Id 'SignText' 'Read'
    if (-not ($sign -match [regex]::Escape($english.SignGroups) -or $sign -match [regex]::Escape($korean.SignGroups))) { throw "The sign did not change: $sign" }
    Save-WindowPicture ([DBoardWindowProbe]::Find($tray.Id,$signNames)) 'tool-sign'
    Close-Tool $signNames
    # Math tools: base-ten blocks count, the fraction circle and bars shade, the number line hops.
    $mathNames = Tool-Names 'MathTools'
    Invoke-AppUi $tray.Id 'LauncherMathTools' 'Invoke'
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$mathNames) -ne [IntPtr]::Zero } 'The math tools did not open.'
    Invoke-AppUi $tray.Id 'MathTab3' 'Invoke'
    Invoke-AppUi $tray.Id 'MathHundredsMore' 'Invoke'
    $blocks = Invoke-AppUi $tray.Id 'MathBlocksStatus' 'Read'
    if (-not ($blocks -match 'name=\[123\]')) { throw "The base-ten blocks did not count 123: $blocks" }
    Save-WindowPicture ([DBoardWindowProbe]::Find($tray.Id,$mathNames)) 'tool-math-blocks'
    Invoke-AppUi $tray.Id 'MathTab2' 'Invoke'
    Invoke-AppUi $tray.Id 'MathCircleMore' 'Invoke'
    $circle = Invoke-AppUi $tray.Id 'MathCircleStatus' 'Read'
    if (-not ($circle -match 'name=\[0/5\]')) { throw "The fraction circle did not have five parts: $circle" }
    Invoke-AppUi $tray.Id 'MathTab1' 'Invoke'
    Invoke-AppUi $tray.Id 'MathBar8' 'Invoke'
    Invoke-AppUi $tray.Id 'MathBarValue4' 'Read'
    Save-WindowPicture ([DBoardWindowProbe]::Find($tray.Id,$mathNames)) 'tool-math-bars'
    Invoke-AppUi $tray.Id 'MathTab0' 'Invoke'
    Invoke-AppUi $tray.Id 'MathLineStatus' 'Read'
    Close-Tool $mathNames
    # The shade covers the screen and opens a step at a time.
    $shadeNames = Tool-Names 'Shade'
    Invoke-AppUi $tray.Id 'LauncherShade' 'Invoke'
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$shadeNames) -ne [IntPtr]::Zero } 'The screen shade did not open.'
    $shadeWindow = [DBoardWindowProbe]::Find($tray.Id,$shadeNames)
    $coverHeight = [DBoardWindowProbe]::WindowHeight($shadeWindow)
    Invoke-AppUi $tray.Id 'ShadeStep' 'Invoke'
    Wait-For { [DBoardWindowProbe]::WindowHeight($shadeWindow) -lt $coverHeight - 20 } 'The shade did not open a step.'
    Save-WindowPicture $shadeWindow 'tool-shade'
    Invoke-AppUi $tray.Id 'ShadeClose' 'Invoke'
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$shadeNames) -eq [IntPtr]::Zero } 'The screen shade did not close.'
    # Eyes on me: the whole screen, closed by its button.
    $attentionNames = Tool-Names 'Attention'
    Send-Mode 0
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$launcherNames) -ne [IntPtr]::Zero } 'Launcher did not reopen for the attention screen.'
    Invoke-AppUi $tray.Id 'LauncherAttention' 'Invoke'
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$attentionNames) -ne [IntPtr]::Zero } 'The attention screen did not open.'
    Invoke-AppUi $tray.Id 'AttentionMessage' 'Read'
    Save-WindowPicture ([DBoardWindowProbe]::Find($tray.Id,$attentionNames)) 'tool-attention'
    Invoke-AppUi $tray.Id 'AttentionClose' 'Invoke'
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$attentionNames) -eq [IntPtr]::Zero } 'The attention screen did not close.'
    Send-Mode 0
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$launcherNames) -ne [IntPtr]::Zero } 'Launcher did not reopen after the attention screen.'
    $dialNames = Tool-Names 'Timer'
    Invoke-AppUi $tray.Id 'LauncherTimer' 'Invoke'
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$dialNames) -ne [IntPtr]::Zero } 'The dial timer did not open.'
    Invoke-AppUi $tray.Id 'DialTimerPomodoro' 'Invoke'
    Invoke-AppUi $tray.Id 'DialTimerScale5' 'Invoke'
    Invoke-AppUi $tray.Id 'DialTimerScale120' 'Invoke'
    Invoke-AppUi $tray.Id 'DialTimerScale60' 'Invoke'
    Invoke-AppUi $tray.Id 'DialTimerPreset3' 'Invoke'
    $dialTime = Invoke-AppUi $tray.Id 'DialTimerTime' 'Read'
    $dialTime
    if (-not ($dialTime -match 'name=\[03:00\]')) { throw "The dial timer preset did not set 3 minutes: $dialTime" }
    Invoke-AppUi $tray.Id 'DialTimerStart' 'Invoke'
    Start-Sleep -Seconds 2
    $dialTime = Invoke-AppUi $tray.Id 'DialTimerTime' 'Read'
    $dialTime
    if (-not ($dialTime -match 'name=\[02:5\d\]')) { throw "The dial timer did not count down: $dialTime" }
    Save-WindowPicture ([DBoardWindowProbe]::Find($tray.Id,$dialNames)) 'tool-dial-timer'
    Invoke-AppUi $tray.Id 'DialTimerStyle5' 'Invoke'
    Start-Sleep -Milliseconds 500
    Save-WindowPicture ([DBoardWindowProbe]::Find($tray.Id,$dialNames)) 'tool-timer-led'
    Invoke-AppUi $tray.Id 'DialTimerStyle3' 'Invoke'
    Start-Sleep -Milliseconds 500
    Save-WindowPicture ([DBoardWindowProbe]::Find($tray.Id,$dialNames)) 'tool-hourglass'
    Close-Tool $dialNames
    $magnifierNames = Tool-Names 'Magnifier'
    Invoke-AppUi $tray.Id 'LauncherMagnifier' 'Invoke'
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$magnifierNames) -ne [IntPtr]::Zero } 'The magnifier did not open.'
    Invoke-AppUi $tray.Id 'MagnifierZoom3' 'Invoke'
    Invoke-AppUi $tray.Id 'MagnifierHold' 'Invoke'
    Start-Sleep -Seconds 1
    Save-WindowPicture ([DBoardWindowProbe]::Find($tray.Id,$magnifierNames)) 'tool-magnifier'
    Close-Tool $magnifierNames
    if (-not (Get-Process -Id $tray.Id -ErrorAction SilentlyContinue)) { throw 'Closing the class tools ended the tray.' }
    'Class tools: roulette from the board command, lots, dice, clock and magnifier from the start window.'
    # A tray that dies without a clean exit (here: killed) must be reported by the watchdog's Windows error window.
    $crashNames = [string[]]@($english.CrashCaption,$korean.CrashCaption)
    Stop-Process -Id $tray.Id -Force
    Wait-For { [DBoardWindowProbe]::Find($watchdogId,$crashNames) -ne [IntPtr]::Zero } 'The watchdog did not report the killed tray.'
    $null = [DBoardWindowProbe]::Close([DBoardWindowProbe]::Find($watchdogId,$crashNames))
    Wait-For { -not (Get-Process -Id $watchdogId -ErrorAction SilentlyContinue) } 'The watchdog did not exit after its error window closed.'
    $logs = Join-Path $env:LOCALAPPDATA 'DBoard/Logs'
    if (-not (Get-ChildItem -LiteralPath $logs -File | Select-String -SimpleMatch $english.ExitKilled, $korean.ExitKilled -Quiet)) { throw 'The watchdog did not write the crash to the log.' }
    'Crash watchdog: killed tray reported with the Windows error window and logged.'
    # "DBoard.exe --quit" (used by the installer) closes a running tray cleanly, and the watchdog leaves soon after,
    # so the updater and the installer are not held up.
    $tray = Start-Process -FilePath $appExe -PassThru -WindowStyle Hidden
    $started.Add($tray.Id)
    Wait-For { (Get-WatchdogIds).Count -eq 1 } 'The crash watchdog did not start with the restarted tray.'
    $watchdogId = (Get-WatchdogIds)[0]
    $started.Add($watchdogId)
    Wait-For { [DBoardWindowProbe]::Find($tray.Id,$launcherNames) -ne [IntPtr]::Zero } 'Launcher did not appear after restart.'
    $quit = Start-Process -FilePath $appExe -ArgumentList '--quit' -PassThru -WindowStyle Hidden
    $started.Add($quit.Id)
    if (-not $quit.WaitForExit(15000)) { throw 'DBoard --quit did not finish.' }
    if (-not $tray.WaitForExit(15000)) { throw 'DBoard --quit did not close the tray.' }
    Wait-For { -not (Get-Process -Id $watchdogId -ErrorAction SilentlyContinue) } 'The watchdog stayed after a clean exit.'
    if ([DBoardWindowProbe]::Find($watchdogId,$crashNames) -ne [IntPtr]::Zero) { throw 'A clean --quit was reported as a crash.' }
    'Quit command: tray closed cleanly and the watchdog left without an error window.'
    'Native AOT startup, all mode windows, mode reuse and clean worker shutdown passed.'
} finally {
    if ($touch -and -not $touch.HasExited) {
        $area = [DBoardWindowProbe]::PaletteBounds($touch.Id)
        if ($area) {
            $snapshot = [Drawing.Bitmap]::new($area[2],$area[3])
            $capture = [Drawing.Graphics]::FromImage($snapshot)
            $bytes = [IO.MemoryStream]::new()
            try {
                $capture.CopyFromScreen($area[0],$area[1],0,0,$snapshot.Size)
                $snapshot.Save($bytes,[Drawing.Imaging.ImageFormat]::Png)
                'PALETTE_SNAPSHOT '+[Convert]::ToBase64String($bytes.ToArray())
            } finally { $bytes.Dispose();$capture.Dispose();$snapshot.Dispose() }
        }
    }
    Get-ChildItem -LiteralPath $env:RUNNER_TEMP -Filter 'dboard*' -File | Select-Object Name,Length | Format-Table | Out-Host
    # Only stop processes started by this smoke test; no user sessions or other installations.
    foreach ($processId in $started) {
        Stop-Process -Id $processId -Force -ErrorAction SilentlyContinue
    }
    $logs = Join-Path $env:LOCALAPPDATA 'DBoard/Logs'
    if (Test-Path -LiteralPath $logs) {
        Get-ChildItem -LiteralPath $logs -File | ForEach-Object { Get-Content -LiteralPath $_.FullName }
    }
}
