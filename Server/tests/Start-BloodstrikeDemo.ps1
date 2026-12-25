param(
    [string]$Package = (Join-Path $env:LOCALAPPDATA 'CAReverse/BloodstrikeEngineering/20261216-34c730d7ad/Development'),
    [string]$Logs = (Join-Path $env:LOCALAPPDATA 'CAReverse/BloodstrikeEngineering/Runs'),
    [switch]$Record,
    [switch]$Workshop,
    [switch]$HighRefresh,
    [switch]$StageOnly
)
$ErrorActionPreference = 'Stop'
$approved = Join-Path $env:TEMP 'ca-fishnet-windows-baseline\Windows\BloodstrikeLocal.exe'
$bin = Split-Path $approved
$rules = @(Get-NetFirewallApplicationFilter -Program $approved | Get-NetFirewallRule |
    Where-Object { $_.Enabled -eq 'True' -and $_.Action -eq 'Allow' -and $_.Direction -eq 'Inbound' -and $_.Profile -match 'Domain|Any' } |
    Get-NetFirewallPortFilter | ForEach-Object Protocol)
if ('UDP' -notin $rules -or 'TCP' -notin $rules -or (Get-NetConnectionProfile).NetworkCategory -notcontains 'DomainAuthenticated') {
    throw 'Existing Domain firewall permission not confirmed. No game started.'
}
if (Get-Process BloodstrikeLocal -ErrorAction SilentlyContinue) { throw 'Close the existing Bloodstrike player before starting a new session.' }
if (!(Test-Path "$Package/BloodstrikeLocal.exe") -or !(Test-Path "$Package/BloodstrikeLocal_Data/Managed/Assembly-CSharp.dll")) {
    throw 'Missing development player.'
}
New-Item -Path $bin -ItemType Directory -Force | Out-Null
Copy-Item -Path "$Package/*" -Destination $bin -Recurse -Force
if ($StageOnly) { return $approved }
$run = Join-Path $Logs ('tour-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
New-Item -Path $run -ItemType Directory -Force | Out-Null
(Get-FileHash -LiteralPath "$bin/BloodstrikeLocal_Data/Managed/Assembly-CSharp.dll").Hash |
    Set-Content -LiteralPath "$run/player.sha256" -Encoding ascii
Write-Output "Session logs $run"
$threads = New-Object 'Collections.Generic.List[Diagnostics.Process]'
if ($Record) {
    if ($PSVersionTable.PSVersion.Major -lt 7) { throw 'Recording requires PowerShell 7' }
    if (-not ('BloodstrikeHiddenDesktop' -as [type])) { . "$PSScriptRoot/BloodstrikeHidden.ps1" }
    [BloodstrikeHiddenDesktop]::Open()
}
function Start-Participant($role, $flags) {
    $mode = if ($Workshop) { @('-fishWorkshop','-fishWeakSample','40','2','-fishSocketSimulation','-fishTraceShotTiming') } else { @('-fishDemo') }
    $params = @($mode) + @('-fishPort',"$port",'-logFile',"$run\$role.log",'-noaudio') + $flags
    if ($Record) {
        $info = [Diagnostics.ProcessStartInfo]::new($approved)
        $info.WorkingDirectory = $bin
        foreach ($item in $params) { [void]$info.ArgumentList.Add($item) }
        $child = [BloodstrikeHiddenDesktop]::Start($info)
    } else {
        $quoted = $params | ForEach-Object { '"' + $_ + '"' }
        if ($role -eq 'player') {
            $child = Start-Process -FilePath $approved -WorkingDirectory $bin -ArgumentList $quoted -PassThru
        } else {
            $child = Start-Process -FilePath $approved -WorkingDirectory $bin -ArgumentList $quoted -WindowStyle Hidden -PassThru
        }
    }
    $threads.Add($child)
    return $child
}
function Wait-Participant($child,$role,$message) {
    $deadline = [DateTime]::UtcNow.AddSeconds(130)
    $file = "$run\$role.log"
    while ([DateTime]::UtcNow -lt $deadline -and !$child.HasExited) {
        if ((Test-Path $file) -and (Select-String -Path $file -SimpleMatch $message -Quiet)) { return }
        Start-Sleep -Milliseconds 150
    }
    if ((Test-Path $file) -and (Select-String -Path $file -SimpleMatch $message -Quiet)) { return }
    throw "Missing $message in $file"
}
try {
    $udp = [Net.Sockets.UdpClient]::new([Net.IPEndPoint]::new([Net.IPAddress]::Loopback,0))
    try { $port = $udp.Client.LocalEndPoint.Port } finally { $udp.Dispose() }
    $head = @('-batchmode','-nographics')
    $hostProcess = Start-Participant server ($head + '-fishServer')
    Wait-Participant $hostProcess server 'server UDP ready'
    $flags = @('-fishClient','-force-d3d11','-screen-fullscreen','0','-screen-width','1280','-screen-height','720')
    if ($Record) { $flags += @('-fishRecord',"$run\frames") }
    if ($HighRefresh) { $flags += '-fishHighRefresh' }
    $player = Start-Participant player $flags
    Wait-Participant $player player 'local ready'
    $bot = Start-Participant bot ($head + '-fishClient')
    Wait-Participant $bot bot 'local ready'
    if ($Record) {
        Wait-Participant $player player 'tour complete'
        if (!$player.WaitForExit(12000) -or $player.ExitCode -ne 0) { throw "Tour failed. See $run/player.log" }
        if ($Workshop) {
            if (!(Test-Path "$run/frames/events.csv")) {throw 'Missing workshop trace.'}
            Move-Item -LiteralPath "$run/frames/events.csv" -Destination "$run/events.csv"
        }
        if (!(Test-Path "$run/frames/timing.txt") -or (Select-String -LiteralPath "$run/player.log" -Pattern '^\S*Exception:|^\[CA Capture\] FAILED' -Quiet)) {
            throw "Incomplete capture. See $run/player.log"
        }
    } else { $player.WaitForExit() }
} finally {
    foreach ($child in $threads) {
        if (!$child.HasExited) { $child.Kill(); [void]$child.WaitForExit(3000) }
    }
    if ($Record) { [BloodstrikeHiddenDesktop]::Close() }
}
