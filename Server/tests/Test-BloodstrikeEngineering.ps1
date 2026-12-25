#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Package,
    [string]$OutputDirectory = (Join-Path $env:TEMP ('Bloodstrike-Engineering-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))),
    [ValidateSet('All','Network','Stress','Smoke','Bench','Round','Core')][string[]]$Suite = @('All'),
    [ValidateRange(1,30)][int]$Samples = 3,
    [ValidateRange(1,30)][int]$BenchRuns = 5,
    [int[]]$OneWay = @(0,15,40,75),
    [int[]]$Loss = @(0,1,2,3)
)
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath($OutputDirectory,(Get-Location).Path)
$Package=(Resolve-Path -LiteralPath $Package).Path
if ($OneWay.Length -ne $Loss.Length -or !$OneWay.Length) {throw 'Pair each delay with a loss percentage.'}
foreach ($v in $OneWay) { if ($v -lt 0 -or $v -gt 250) {throw "Invalid latency $v"} }
foreach ($v in $Loss) { if ($v -lt 0 -or $v -gt 20) {throw "Invalid loss $v"} }
if (Test-Path -LiteralPath $root) {throw "Choose a fresh evidence directory. Already exists at $root"}
[void][IO.Directory]::CreateDirectory($root)
$dll = "$Package/BloodstrikeLocal_Data/Managed/Assembly-CSharp.dll"
$binaryHash=(Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash
$binaryHash|Set-Content "$root/player.sha256" -Encoding ascii
function Test-RequestedGroup([string]$Name) { return $Suite -contains 'All' -or $Suite -contains $Name }
function Invoke-Evidence([string]$Name,[scriptblock]$Case) {
    $casePath=Join-Path $root $Name
    [void][IO.Directory]::CreateDirectory($casePath)
    $file=Join-Path $casePath 'result.txt'
    $timer=[Diagnostics.Stopwatch]::StartNew()
    try {
        & $Case *> $file
        $raw = Get-ChildItem -LiteralPath $casePath -Directory -Filter '*-*' | Select-Object -First 1
        if ($Name -ne 'bench' -and $raw -and (Test-Path "$($raw.FullName)/server.log")) {
            $journal = @(Select-String -LiteralPath "$($raw.FullName)/server.log" -SimpleMatch '[CA Rules/1]' | ForEach-Object Line)
            if ($journal.Count -gt 0) {
                $journal | Set-Content "$casePath/rules.txt" -Encoding utf8
                $dll = Join-Path $env:TEMP 'CA-Bloodstrike-CoreTests/bin/BloodstrikeRules/release/BloodstrikeRules.dll'
                if (!$script:replayBuilt) {
                    & "$PSScriptRoot/Test-BloodstrikeCore.ps1" -Replay "$casePath/rules.txt" *> "$casePath/replay.txt"
                    $script:replayBuilt=$true
                } else {
                    & dotnet $dll --replay "$casePath/rules.txt" *> "$casePath/replay.txt"
                    if ($LASTEXITCODE) {throw "Rule replay diverged at $casePath"}
                }
                if (!(Select-String -LiteralPath "$casePath/replay.txt" -SimpleMatch 'Replay PASS' -Quiet)) {throw 'No replay result'}
                if ($Name -like 'stress-*' -and !(Select-String -LiteralPath "$casePath/replay.txt" -SimpleMatch 'accepted=33 ' -Quiet)) {
                    throw "Stress replay did not commit 33 actions."
                }
            } elseif ($Name -match '^(history-|stress-|ten-kill-outage|combat$|short-match|rewind$)') {
                throw "Missing rule events in $casePath"
            }
        }
        $verdict='PASS'
    }
    catch {
        $verdict='FAIL'
        "$($_.Exception.Message) $($_.ScriptStackTrace)"|Add-Content -LiteralPath $file -Encoding utf8
        throw
    }
    finally {
        $timer.Stop()
        $row=[PSCustomObject]@{test=$Name;status=$verdict;ms=$timer.ElapsedMilliseconds}
        $row|Export-Csv -LiteralPath "$root/checks.csv" -Append
        "$Name $verdict ($([Math]::Round($timer.Elapsed.TotalSeconds,1)) s)"
    }
}
function Invoke-RoomCheck([string]$Name,[hashtable]$Flags) {
    Invoke-Evidence $Name {
        $staged=Join-Path (Split-Path $exe) 'BloodstrikeLocal_Data/Managed/Assembly-CSharp.dll'
        if ((Get-FileHash -LiteralPath $staged).Hash -ne $binaryHash) { throw 'The staged player changed during the run.' }
        & "$PSScriptRoot/Test-FishNetBloodstrike.ps1" -Player $exe -OutputDirectory $casePath -HiddenDesktop @Flags
        $folder=Get-ChildItem -LiteralPath $casePath -Directory -Filter 'run-*' | Select-Object -First 1
        if (!$folder) {throw "Missing room logs for $Name"}
        $logs=Get-ChildItem $folder.FullName -Filter '*.log'
        foreach ($log in $logs) {
            if (Select-String -LiteralPath $log.FullName -Pattern '^[\w.]+Exception:|^\[CA Match QA\] FAIL|Serializer not found' -Quiet) {
                throw "Unexpected runtime error in $($log.Name)"
            }
        }
    }
}
$script:replayBuilt=$false
if (Test-RequestedGroup Core) {Invoke-Evidence 'core' {& "$PSScriptRoot/Test-BloodstrikeCore.ps1"}; $script:replayBuilt=$true}
if (Test-RequestedGroup Bench) {Invoke-Evidence 'bench' {& "$PSScriptRoot/Test-BloodstrikeBenchmark.ps1" -Package $Package -OutputDirectory $casePath -Runs $BenchRuns}}
if ((Test-RequestedGroup Smoke) -or (Test-RequestedGroup Network) -or (Test-RequestedGroup Round)) {
    $exe=& "$PSScriptRoot/Start-BloodstrikeDemo.ps1" -StageOnly -Package $Package
}
if (Test-RequestedGroup Smoke) {
    Invoke-RoomCheck 'motion' @{CheckProtocol=$true}
    Invoke-RoomCheck 'combat' @{Graphics=$true;Combat=$true}
    Invoke-RoomCheck 'rewind' @{Graphics=$true;Rewind=$true}
    Invoke-RoomCheck 'visual' @{Graphics=$true;Visual=$true}
    Invoke-RoomCheck 'short-match' @{Round=$true}
    Invoke-RoomCheck 'timer' @{RoundTime=$true}
}
if (Test-RequestedGroup Network) {
    for ($n=1; $n -le $Samples; $n++) {
        # Alternate the order to avoid giving only one profile a cold start.
        for($j=0; $j -lt $OneWay.Length; $j++) {
            $idx=if ($n%2) {$j} else {$OneWay.Length-1-$j}
            $delay=$OneWay[$idx]
            $lossPercent=$Loss[$idx]
            $suffix="$delay-$lossPercent-$n"
            $sim=@{SampleWeak=$true;SocketSimulation=$true;DelayMs=$delay;LossPercent=$lossPercent}
            Invoke-RoomCheck "move-$suffix" $sim
            Invoke-RoomCheck "history-$suffix" ($sim+@{Rewind=$true;TraceShotTiming=$true})
        }
    }
}
if (Test-RequestedGroup Stress) {
    Invoke-Evidence 'receipt-order' {
        & "$PSScriptRoot/Test-BloodstrikeStress.ps1" -Package $Package -OutputDirectory $casePath -DelayMs 0 -LossPercent 0 -CheckDelivery
    }
    for($j=0; $j -lt $OneWay.Length; $j++) {
        $delay=$OneWay[$j]
        $lossPercent=$Loss[$j]
        Invoke-Evidence "stress-$delay-$lossPercent" {
            & "$PSScriptRoot/Test-BloodstrikeStress.ps1" -Package $Package -OutputDirectory $casePath -DelayMs $delay -LossPercent $lossPercent
        }
    }
}
if (Test-RequestedGroup Round) {
    Invoke-RoomCheck 'ten-kill-outage' @{FullRound=$true;Outage=$true}
    Invoke-RoomCheck 'lifecycle' @{Lifecycle=$true}
}
$rows=@(Import-Csv "$root/checks.csv")
if ($rows.status -contains 'FAIL' -or !$rows.Count) {throw "Suite failed. Inspect $root/checks.csv"}
"PASS $($rows.Count) cases. Evidence $root"
