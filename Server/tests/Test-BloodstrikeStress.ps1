param(
 [Parameter(Mandatory)][string]$Package,
 [ValidateRange(0,250)][int]$DelayMs=40,
 [ValidateRange(0,20)][int]$LossPercent=2,
 [switch]$CheckDelivery,
 [string]$OutputDirectory=(Join-Path $env:TEMP 'BloodstrikeStress')
)
$ErrorActionPreference='Stop'
if ($CheckDelivery -and ($DelayMs -or $LossPercent)) { throw 'Use zero socket delay and loss to isolate the receipt-order test.' }
$root=[IO.Path]::GetFullPath($OutputDirectory,(Get-Location).Path)
$qaExe=& "$PSScriptRoot/Start-BloodstrikeDemo.ps1" -StageOnly -Package $Package
if (-not ('BloodstrikeHiddenDesktop' -as [type])) { . "$PSScriptRoot/BloodstrikeHidden.ps1" }
$stack=[Collections.Generic.List[Diagnostics.Process]]::new()
function Reserve-Port {
  $u=[Net.Sockets.UdpClient]::new([Net.IPEndPoint]::new([Net.IPAddress]::Loopback,0))
  try { $u.Client.LocalEndPoint.Port } finally { $u.Dispose() }
}
function New-Game($run,$port,$exe,$role,$flags) {
  $info=[Diagnostics.ProcessStartInfo]::new($exe)
  $info.WorkingDirectory=Split-Path $exe
  foreach($arg in @('-fishPort',"$port",'-logFile',"$run/$role.log") + $flags){[void]$info.ArgumentList.Add($arg)}
  $g=[BloodstrikeHiddenDesktop]::Start($info)
  $stack.Add($g)
  return $g
}
function Wait-Log($g,$run,$who,$rx,$seconds) {
  $deadline=[DateTime]::UtcNow.AddSeconds($seconds)
  $log="$run/$who.log"
  while([DateTime]::UtcNow -lt $deadline){
    if((Test-Path -LiteralPath $log) -and (Select-String -LiteralPath $log -Pattern $rx -Quiet)){return}
    if($g.HasExited){break}
    Start-Sleep -Milliseconds 150
  }
  throw "Evidence missing $who $rx in $run"
}
function Cleanup {
  foreach($g in $stack){
    if(!$g.HasExited){$g.Kill();[void]$g.WaitForExit(3000)}
  }
  $stack.Clear()
}
function Capture($run,[string]$output) {
  $logs=Get-ChildItem -LiteralPath $run -Filter '*.log'
  "Logs: $run" | Set-Content -LiteralPath $output
  foreach($log in $logs){
    $log.Name | Add-Content -LiteralPath $output
    Select-String -LiteralPath $log.FullName -Pattern '^\[CA (Stress|Actual|Match QA|Weak|Round|FishNet|Combat|Action|Delivery)\]|^Exception' |
      ForEach-Object Line | Add-Content -LiteralPath $output
  }
}
$failed=$false
[BloodstrikeHiddenDesktop]::Open()
try {
  $name='stress-'+(Get-Date -Format 'yyyyMMdd-HHmmss-fff')
  $run=Join-Path $root $name
  New-Item -Path $run -ItemType Directory -Force | Out-Null
  $port=Reserve-Port
  $head=@('-batchmode','-nographics')
  $sim=@('-fishWeakSample',"$DelayMs","$LossPercent",'-fishSocketSimulation')
  try {
   $server=New-Game $run $port $qaExe 'server' ($head + @('-fishServer','-fishCombatVerify') + $sim)
   Wait-Log $server $run server 'server UDP ready' 25
   $extra=if ($CheckDelivery){@('-qaDelivery')}else{@()}
   $actor=New-Game $run $port $qaExe 'actor' (@('-force-d3d11','-screen-fullscreen','0','-screen-width','1280','-screen-height','720','-fishClient','-qaStress')+$sim+@($extra))
   Wait-Log $actor $run actor 'local ready' 25
   $other=New-Game $run $port $qaExe 'target' ($head + @('-fishClient') + $sim)
   Wait-Log $actor $run actor 'stress PASS' 65
   if(!$actor.WaitForExit(3500) -or $actor.ExitCode -ne 0){throw 'Graphical stress exit failed'}
   if ($CheckDelivery -and !(Select-String -LiteralPath "$run/actor.log" -SimpleMatch '[CA Delivery] PASS' -Quiet)) { throw 'Missing deterministic receipt evidence.' }
   $events=@(Select-String -LiteralPath "$run/server.log" -Pattern '^\[CA Combat\] server shot=(\d+) slot=(\d+) result=(\w+) ammo=(\d+)/(\d+) targetHp=(\d+)')
   if ($events.Count -ne 33) { throw "Expected 33 commits, got $($events.Count)" }
   foreach ($i in 1..33) {
     $m=$events[$i-1].Matches[0].Groups
     $expected=if($i -le 30){"$i 11 Wall $(30-$i) 60 100"}elseif($i -lt 33){"$i 11 Hit $(60-$i) 30 $(100-($i-30)*27)"}else{'33 12 Hit 9 30 26'}
     if (($m[1..6].Value -join ' ') -ne $expected) {throw "State diverged at $i in $run"}
   }
   $deferred=@(Select-String -LiteralPath "$run/server.log" -Pattern '^\[CA Action\].+status=Deferred').Count
   foreach($participant in 'actor','server','target'){
     if (!(Select-String -LiteralPath "$run/$participant.log" -Pattern 'socket simulation active' -Quiet)) { throw "Missing socket simulation for $participant" }
     if (Select-String -LiteralPath "$run/$participant.log" -Pattern 'Exception:|^\[CA Match QA\] FAIL' -Quiet) { throw "Error in $participant" }
   }
   "Stress PASS oneWayMs=$DelayMs loss=$LossPercent commits=33 deferred=$deferred $run"
  } catch { $failed=$true; Write-Output "Stress failed $($_.Exception.Message)" }
  finally {
   Cleanup
   Capture $run (Join-Path $root 'Stress.txt')
   if (Test-Path "$run/actor.log") { Select-String -LiteralPath "$run/actor.log" -Pattern '^\[CA (Stress\] (held |repeated |rapid=|localFire=|stress PASS)|Match QA\])' | ForEach-Object Line }
  }
 
} finally { Cleanup; [BloodstrikeHiddenDesktop]::Close() }
if ($failed) {throw 'Hidden stress failed'}
