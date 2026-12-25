param(
    [Parameter(Mandatory)]
    [string]$Player,
    [string]$OutputDirectory = (Join-Path $env:TEMP 'CA-FishNet-Regression'),
    [switch]$Graphics,
    [switch]$HiddenDesktop,
    [switch]$CheckProtocol,
    [switch]$ConnectionOnly,
    [switch]$Combat,
    [switch]$Rewind,
    [switch]$Round,
    [switch]$FullRound,
    [switch]$Outage,
    [switch]$RoundTime,
    [switch]$Lifecycle,
    [switch]$Weak,
    [switch]$SampleWeak,
    [switch]$TraceShotTiming,
    [switch]$SocketSimulation,
    [ValidateSet('Tick','Variable')][string]$TrialTiming,
    [switch]$Visual,
    [switch]$CaptureUdp,
    [ValidateRange(0, 1000)][double]$DelayMs = 8,
    [ValidateRange(0, 1000)][double]$JitterMs = 4,
    [ValidateRange(0, 99)][double]$LossPercent = 2,
    [int]$RelaySeed = 43817
)

$ErrorActionPreference = 'Stop'
$executable = (Get-Item -LiteralPath $Player).FullName
$bin = Split-Path -Parent $executable
$runName = 'run-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff')
$logRoot = Join-Path ([IO.Path]::GetFullPath($OutputDirectory, (Get-Location).Path)) $runName
New-Item -Path $logRoot -ItemType Directory -Force | Out-Null
$useRelay = $Weak -or $CaptureUdp
if ($SampleWeak -and ($useRelay -or $Graphics -or $Visual -or $Lifecycle -or $Combat -or $Round -or $RoundTime -or $FullRound)) {
    throw '-SampleWeak runs the movement or rewind probe headlessly, using the in-process simulator.'
}
if ($TraceShotTiming -and !($SampleWeak -and $Rewind)) {
    throw '-TraceShotTiming requires -SampleWeak -Rewind.'
}
if (($SocketSimulation -or $TrialTiming) -and !$SampleWeak) {
    throw '-SocketSimulation and -TrialTiming require -SampleWeak.'
}
if ($Lifecycle -and ($useRelay -or $Round -or $FullRound -or $RoundTime -or $Combat -or $Rewind -or $Visual)) {
    throw '-Lifecycle tests two rounds on one direct UDP connection endpoint and runs separately from the other cases.'
}
if ($FullRound -and ($Round -or $RoundTime -or $Combat -or $Rewind -or $Visual)) {
    throw '-FullRound uses the standard round rules and runs separately from the other cases.'
}
if ($Outage -and (!$FullRound -or $useRelay)) {
    throw '-Outage requires a direct -FullRound run.'
}
function Get-EphemeralPorts($count) {
    $listeners = for ($i = 0; $i -lt $count; $i++) {
        [System.Net.Sockets.UdpClient]::new([System.Net.IPEndPoint]::new([System.Net.IPAddress]::Loopback,0))
    }
    try { foreach ($listener in $listeners) { $listener.Client.LocalEndPoint.Port } }
    finally { foreach ($listener in $listeners) { $listener.Dispose() } }
}
$ports = @(Get-EphemeralPorts 3)
$port = $ports[0]
$processes=[Collections.Generic.List[Diagnostics.Process]]::new()
$displayRole = if ($Combat -or $Rewind -or $Visual -or $Lifecycle) { 'actor' } else { 'observer' }
if ($Visual) { $Graphics = $true }
function Start-FishProcess($role,$argumentList) {
    $p=[Diagnostics.Process]::new()
    $p.StartInfo.FileName = $executable
    $p.StartInfo.WorkingDirectory=$bin
    $p.StartInfo.UseShellExecute=$false
    $p.StartInfo.CreateNoWindow=$true
    $display = if ($Graphics -and $role -eq $displayRole) {
        @('-force-d3d11', '-screen-fullscreen', '0', '-screen-width', '1280', '-screen-height', '720')
    }
    else {
        @('-batchmode', '-nographics')
    }
    $gamePort = if (!$useRelay -or $role -eq 'server') { $port } elseif ($role -eq 'actor') { $ports[1] } else { $ports[2] }
    foreach ($arg in ($display + @('-fishPort', "$gamePort", '-logFile', "$logRoot/$role.log", '-noaudio') + $argumentList)) {
        [void]$p.StartInfo.ArgumentList.Add($arg)
    }
    if ($HiddenDesktop) {
        $info = $p.StartInfo
        $p.Dispose()
        $p = [BloodstrikeHiddenDesktop]::Start($info)
    } else { [void]$p.Start() }
    $processes.Add($p)
    return $p
}
function Wait-FishLog($role,$pattern,$process,$timeoutSeconds=25,$count=1) {
    $until=[DateTime]::UtcNow.AddSeconds($timeoutSeconds)
    $file="$logRoot/$role.log"
    while([DateTime]::UtcNow -lt $until) {
        if((Test-Path -LiteralPath $file) -and @(Select-String -LiteralPath $file -Pattern $pattern).Count -ge $count){ return }
        if ($process.HasExited) { break }
        Start-Sleep -Milliseconds 125
    }
    throw "FishNet $role missed $pattern. See $file."
}
function Assert-FullRound {
    $serverLog = "$logRoot/server.log"
    $starts = @(Select-String -LiteralPath $serverLog -Pattern '^\[CA Round\] started kills=10 seconds=900 ')
    $spawns = @(Select-String -LiteralPath $serverLog -Pattern '^\[CA FishNet\] server spawn ')
    if ($starts.Count -ne 1 -or $spawns.Count -ne 2) {
        throw 'The full round must use the normal time limit with two connections in one continuous round.'
    }
    $deaths = @(Select-String -LiteralPath $serverLog -Pattern '^\[CA Round\] kill generation=(\d+) score=(\d+)-0 tick=(\d+)')
    $respawns = @(Select-String -LiteralPath $serverLog -Pattern '^\[CA Round\] respawn side=1 generation=(\d+) hp=100 .* ammo=30/60 tick=(\d+) protectedUntil=(\d+)')
    $protected = @(Select-String -LiteralPath $serverLog -Pattern '^\[CA Round\] spawn protection blocked hit generation=(\d+) hp=100 tick=(\d+) protectedUntil=(\d+)')
    $clientRespawns = @(Select-String -LiteralPath "$logRoot/observer.log" -Pattern '^\[CA Round\] client respawn generation=\d+ hp=100 ammo=30/60')
    if ($deaths.Count -ne 10 -or $respawns.Count -ne 9 -or $protected.Count -lt 9 -or $clientRespawns.Count -ne 9) {
        throw "Incomplete full round: deaths=$($deaths.Count) respawns=$($respawns.Count) protected=$($protected.Count) clientRespawns=$($clientRespawns.Count)."
    }
    for ($i=0; $i -lt 9; $i++) {
        $dead = $deaths[$i].Matches[0].Groups
        $respawn = $respawns[$i].Matches[0].Groups
        $life = $i + 2
        $respawnTick = [int]$respawn[2].Value
        $protectedUntil = [int]$respawn[3].Value
        $blocks = @($protected | Where-Object { [int]$_.Matches[0].Groups[1].Value -eq $life })
        if ([int]$dead[1].Value -ne ($life - 1) -or [int]$dead[2].Value -ne ($life - 1) -or
            [int]$respawn[1].Value -ne $life -or $respawnTick - [int]$dead[3].Value -ne 300 -or
            $protectedUntil - $respawnTick -ne 150 -or !$blocks.Count -or
            [int]$deaths[$i+1].Matches[0].Groups[3].Value -lt $protectedUntil) {
            throw "The death, respawn, protected shot or next kill had an incorrect server tick for life $life."
        }
        foreach ($hit in $blocks) {
            $block = $hit.Matches[0].Groups
            if ([int]$block[2].Value -lt $respawnTick -or [int]$block[2].Value -ge $protectedUntil -or
                [int]$block[3].Value -ne $protectedUntil) {
                throw "A blocked shot was recorded outside the protection window for life $life."
            }
        }
    }
    if ($Outage -and !(Select-String -LiteralPath "$logRoot/observer.log" -Pattern '^\[CA Outage\] PASS ' -Quiet)) {
        throw 'The target did not verify its position and combat state after packet flow resumed.'
    }
    "full round PASS kills=10 respawns=9 protectedLives=9 protectedShots=$($protected.Count) respawnTicks=300 protectionTicks=150"
}
if ($HiddenDesktop) {
    if ($useRelay) { throw 'Hidden runs use the in-process socket simulator and never launch a separate relay.' }
    $registered = [IO.Path]::GetFullPath((Join-Path $env:TEMP 'ca-fishnet-windows-baseline/Windows/BloodstrikeLocal.exe'))
    if ($executable -ne $registered) { throw 'Use Start-BloodstrikeDemo.ps1 -StageOnly before a hidden run.' }
    $allowed = @(Get-NetFirewallApplicationFilter -Program $registered | Get-NetFirewallRule |
        Where-Object { $_.Enabled -eq 'True' -and $_.Action -eq 'Allow' -and $_.Direction -eq 'Inbound' -and $_.Profile -match 'Domain|Any' } |
        Get-NetFirewallPortFilter | ForEach-Object Protocol)
    if ('UDP' -notin $allowed -or 'TCP' -notin $allowed -or (Get-NetConnectionProfile).NetworkCategory -notcontains 'DomainAuthenticated') {
        throw 'Existing Domain permissions not confirmed. No player launched.'
    }
    if (-not ('BloodstrikeHiddenDesktop' -as [type])) { . "$PSScriptRoot/BloodstrikeHidden.ps1" }
    [BloodstrikeHiddenDesktop]::Open()
}
try {
    $serverArguments = @('-fishServer')
    $actorArguments = @('-fishClient', '-fishProbe', 'actor')
    $observerArguments = @('-fishClient', '-fishProbe', 'observer')
    $actorPattern = 'owner correction PASS'
    $observerPattern = 'remote interpolation PASS'
    if ($Rewind) {
        $serverArguments += '-fishRewindVerify'
        $actorArguments = @('-fishClient', '-fishProbe', 'rewind-shooter')
        $observerArguments = @('-fishClient', '-fishProbe', 'rewind-target')
        $actorPattern = 'rewind shooter PASS'
        $observerPattern = 'rewind target PASS'
    }
    elseif ($Round -or $FullRound) {
        $roundFlag = if ($FullRound) { '-fishFullRoundVerify' } else { '-fishRoundVerify' }
        $serverArguments += $roundFlag
        $actorArguments = @('-fishClient', '-fishProbe', 'round-shooter')
        $observerArguments = @('-fishClient', '-fishProbe', 'round-target')
        if ($FullRound) {
            $actorArguments += $roundFlag
            $observerArguments += $roundFlag
        }
        if ($Outage) { $observerArguments += '-fishOutageVerify' }
        $actorPattern = 'round PASS role=round-shooter'
        $observerPattern = 'round PASS role=round-target'
    }
    elseif ($RoundTime) {
        $serverArguments += '-fishRoundTimeVerify'
        $actorArguments = @('-fishClient', '-fishProbe', 'round-time')
        $observerArguments = $actorArguments
        $actorPattern = $observerPattern = 'round PASS role=round-time'
    }
    elseif ($Visual) {
        $serverArguments += '-fishVisualVerify'
        $actorArguments = @('-fishClient', '-fishProbe', 'visual-observer', '-fishCaptureDir', $logRoot)
        $observerArguments = @('-fishClient', '-fishProbe', 'visual-actor')
        $actorPattern = 'remote visuals PASS'
        $observerPattern = 'remote driver PASS'
    }
    elseif ($Combat) {
        $serverArguments += '-fishCombatVerify'
        $actorArguments = @('-fishClient', '-fishProbe', 'shooter', '-fishCaptureDir', $logRoot)
        $observerArguments = @('-fishClient', '-fishProbe', 'target')
        $actorPattern = 'shooter combat PASS'
        $observerPattern = 'target damage PASS'
    }
    if ($SampleWeak) {
        $invariant = [Globalization.CultureInfo]::InvariantCulture
        $sampleArgs = @('-fishWeakSample', "$([int]$DelayMs)", $LossPercent.ToString($invariant))
        if ($TraceShotTiming) { $sampleArgs += '-fishTraceShotTiming' }
        if ($SocketSimulation) { $sampleArgs += '-fishSocketSimulation' }
        if ($TrialTiming) { $sampleArgs += '-fishTimingTrial' }
        if ($TrialTiming -eq 'Tick') { $sampleArgs += '-fishTrialFixedTiming' }
        $serverArguments += $sampleArgs
        $actorArguments += $sampleArgs
        $observerArguments += $sampleArgs
    }
    $server=Start-FishProcess 'server' $serverArguments
    Wait-FishLog 'server' 'server UDP ready' $server
    if ($ConnectionOnly) {
        if (!$HiddenDesktop -or !$Graphics -or $useRelay) {throw 'Connection check requires a hidden, direct graphics run.'}
        $actor=Start-FishProcess 'actor' @('-fishClient')
        Wait-FishLog 'actor' 'local ready' $actor
        $observer=Start-FishProcess 'observer' @('-fishClient')
        Wait-FishLog 'observer' 'local ready' $observer
        Wait-FishLog 'server' '\[CA Protocol\] accepted' $server 25 2
        Wait-FishLog 'server' '\[CA Round\] started kills=10 seconds=900' $server
        Wait-FishLog 'observer' '\[CA Remote\] model=' $observer
        Start-Sleep -Milliseconds 2200
        foreach ($participant in $processes) { if ($participant.HasExited) {throw 'Player stopped during the release check.'} }
        if (Select-String -Path "$logRoot/*.log" -Pattern '^[\w.]+Exception:|Serializer not found|^\[CA Protocol\] rejected' -Quiet) {
            throw 'Unexpected runtime failure during release check.'
        }
        "Release connection PASS compatible=2 inGame=True remoteModel=True"
        return
    }
    if ($CheckProtocol) {
        if ($useRelay -or $SampleWeak) {throw 'Protocol check requires a direct loopback server.'}
        $wrong=Start-FishProcess 'wrong-revision' @('-fishClient','-fishProtocolMismatch')
        Wait-FishLog 'server' '\[CA Protocol\] rejected .+revision=2 server=3' $server
        if (!$wrong.WaitForExit(10000) -or $wrong.ExitCode -ne 2) {throw 'Mismatched client did not report rejection.'}
        if ((Select-String -LiteralPath "$logRoot/server.log" -SimpleMatch 'server spawn client=' -Quiet) -or
            !(Select-String -LiteralPath "$logRoot/wrong-revision.log" -SimpleMatch 'incompatible session closed' -Quiet)) {
            throw 'Protocol rejection must happen before spawning.'
        }
        "Protocol rejection PASS before spawn, continuing with a compatible pair."
    }
    if ($Lifecycle) {
        $actor = Start-FishProcess 'actor' @('-fishClient', '-fishProbe', 'round-disconnect')
        Wait-FishLog 'actor' 'local ready' $actor
        $observer = Start-FishProcess 'observer' @('-fishClient')
        Wait-FishLog 'observer' 'local ready' $observer
        Wait-FishLog 'server' '\[CA Round\] started kills=10 seconds=900' $server
        $stoppedAt = [Diagnostics.Stopwatch]::StartNew()
        $observer.Kill()
        [void]$observer.WaitForExit(3000)
        Wait-FishLog 'server' 'ended reason=disconnect winner=0 score=0-0' $server 85
        "Disconnect detected after {0:N2} s" -f $stoppedAt.Elapsed.TotalSeconds |
            Tee-Object -FilePath "$logRoot/disconnect-time.txt"
        Wait-FishLog 'actor' 'client result role=round-disconnect team=0 winner=0 score=0-0' $actor
        Wait-FishLog 'server' 'lobby reset' $server
        Wait-FishLog 'actor' 'local ready' $actor 25 2
        $opponent = Start-FishProcess 'rejoined-opponent' @('-fishClient')
        Wait-FishLog 'server' '\[CA Round\] started kills=10 seconds=900' $server 25 2
        Wait-FishLog 'actor' 'round lifecycle PASS' $actor
        if (!$actor.WaitForExit(5000) -or $actor.ExitCode -ne 0) { throw 'Rejoining client did not finish successfully.' }
        return
    }
    if ($useRelay) {
        $numberFormat = [Globalization.CultureInfo]::InvariantCulture
        $delay, $jitter, $loss = if ($Weak) { $DelayMs, $JitterMs, ($LossPercent / 100) } else { 0.0, 0.0, 0.0 }
        $relayArgs = @(
            '-u', ('"{0}"' -f (Join-Path $PSScriptRoot 'fishnet_udp_conditions.py')), "$port", "$($ports[1])", "$($ports[2])"
            '--delay', $delay.ToString($numberFormat), '--jitter', $jitter.ToString($numberFormat),
            '--loss', $loss.ToString($numberFormat), '--seed', "$RelaySeed"
        )
        if ($CaptureUdp) { $relayArgs += @('--trace', ('"{0}"' -f "$logRoot/udp.csv")) }
        $relayOptions = @{
            FilePath = (Get-Command python3.13).Source
            ArgumentList = $relayArgs
            WindowStyle = 'Hidden'
            PassThru = $true
            RedirectStandardOutput = "$logRoot/relay.log"
            RedirectStandardError = "$logRoot/relay.err.log"
        }
        $relay = Start-Process @relayOptions
        $processes.Add($relay)
        Wait-FishLog 'relay' 'relay ready' $relay
    }
    $actor=Start-FishProcess 'actor' $actorArguments
    Wait-FishLog 'actor' 'local ready' $actor
    $observer=Start-FishProcess 'observer' $observerArguments
    $runtimeLimitMs = if ($FullRound) { 230000 } else { 40000 }
    if(!$actor.WaitForExit($runtimeLimitMs) -or !$observer.WaitForExit(11000)){ throw 'Windows FishNet probe timed out' }
    if($actor.ExitCode -ne 0 -or $observer.ExitCode -ne 0){ throw "FishNet exit actor=$($actor.ExitCode) observer=$($observer.ExitCode)" }
    if ($SocketSimulation) {
        foreach ($role in 'server','actor','observer') {
            if (!(Select-String -LiteralPath "$logRoot/$role.log" -SimpleMatch '[CA Weak] socket simulation active' -Quiet)) {
                throw "The socket simulator did not activate for $role."
            }
        }
    }
    if(!(Select-String -Path "$logRoot/server.log" -Pattern 'server spawn.*count=2' -Quiet) -or
       !(Select-String -Path "$logRoot/actor.log" -Pattern $actorPattern -Quiet) -or
       !(Select-String -Path "$logRoot/observer.log" -Pattern $observerPattern -Quiet)) { throw 'Expected evidence was absent' }
    if ($CaptureUdp) {
        $trace = Import-Csv -LiteralPath "$logRoot/udp.csv" | Where-Object decision -eq 'forward'
        foreach ($link in '1','2') {
            foreach ($direction in 'client_to_server','server_to_client') {
                $path = @($trace | Where-Object { $_.link -eq $link -and $_.direction -eq $direction })
                if (!($path.delivery -match 'reliable_ordered:') -or !($path.delivery -match '(^|\|)unreliable($|\|)')) {
                    throw "Missing reliable or unreliable UDP datagrams for link $link ($direction)."
                }
            }
        }
    }
    if ($Rewind) {
        foreach ($model in 'CH_M002','CH_M003') {
            if (!(Select-String -LiteralPath "$logRoot/server.log" -Pattern "Anatomy.+PASS model=$model.+capsules=9 boxes=2 poses=3 rays=198" -Quiet)) {
                throw "Missing native collider comparison for $model"
            }
        }
        $patterns = @('shot=1 rewound=(True|False) result=Wall .*targetHp=100')
        if ($SampleWeak) { $patterns += 'shot=2 rewound=(True|False) result=', 'shot=3 rewound=False result=' }
        else { $patterns += 'Regions.+part=2 base=26 multiplier=1.10 damage=28 hp=72 rewind=True', 'shot=2 rewound=True result=Hit liveWouldHit=False .*targetHp=72',
                           'shot=3 rewound=False result=(Wall|Miss) .*targetHp=72' }
        foreach ($pattern in $patterns) {
            if (!(Select-String -LiteralPath "$logRoot/server.log" -Pattern $pattern -Quiet)) {
                throw "Missing historical hit or cover evidence: $pattern"
            }
        }
    }
    elseif ($SampleWeak -and !(Select-String -LiteralPath "$logRoot/actor.log" -Pattern '^\[CA Weak\] reconcile delta=' -Quiet)) {
        throw 'Missing movement reconciliation samples.'
    }
    elseif ($Round -or $FullRound) {
        Wait-FishLog 'server' 'lobby reset' $server
        $killTarget = if ($FullRound) { 10 } else { 2 }
        foreach ($pattern in 'respawn side=1 generation=2 hp=100', "ended reason=score winner=0 score=$killTarget-0") {
            if (!(Select-String -LiteralPath "$logRoot/server.log" -Pattern $pattern -Quiet)) {
                throw "Missing round evidence: $pattern"
            }
        }
        if ($FullRound) { Assert-FullRound }
    }
    elseif ($RoundTime) {
        Wait-FishLog 'server' 'ended reason=time winner=-1 score=0-0' $server
        Wait-FishLog 'server' 'lobby reset' $server
    }
    elseif ($Visual) {
        if (!(Test-Path -LiteralPath "$logRoot/remote-character.png" -PathType Leaf)) {
            throw 'Missing remote character screenshot.'
        }
    }
    elseif ($Combat) {
        if (!(Select-String -Path "$logRoot/server.log" -Pattern 'result=Wall ammo=29/60 targetHp=100' -Quiet)) {
            throw 'The server did not record a shot blocked by world geometry.'
        }
        if ($Graphics) {
            foreach ($capture in 'ak47-reload.png','g17-fire.png') {
                if (!(Test-Path -LiteralPath "$logRoot/$capture" -PathType Leaf)) { throw "Missing screenshot $capture" }
            }
        }
    }
} finally {
    foreach($p in $processes){ if(!$p.HasExited){$p.Kill();[void]$p.WaitForExit(3000)} }
    if ($HiddenDesktop) { [BloodstrikeHiddenDesktop]::Close() }
    "Logs: $logRoot"
    foreach($role in 'server','actor','observer','rejoined-opponent') {
        $file="$logRoot/$role.log"
        if(Test-Path -LiteralPath $file){
            "$role"
            Select-String -LiteralPath $file -Pattern '\[CA (FishNet|Combat|Rewind|Round|Remote|Outage|Anatomy|Regions)\]|Exception:|fishnet.*error|Server.*failed|Client.*failed' |
                Select-Object -Last 18 | ForEach-Object { $_.Line }
        }
    }
}
