#Requires -Version 7.0
param(
    [Parameter(Mandatory)][string]$Package,
    [string]$OutputDirectory=(Join-Path $env:TEMP 'BloodstrikeBench'),
    [ValidateRange(1,30)][int]$Runs=3,
    [switch]$Baseline
)
$ErrorActionPreference = 'Stop'
$root=[IO.Path]::GetFullPath($OutputDirectory,(Get-Location).Path)
$exe=& "$PSScriptRoot/Start-BloodstrikeDemo.ps1" -StageOnly -Package $Package
if (-not ('BloodstrikeHiddenDesktop' -as [type])) { . "$PSScriptRoot/BloodstrikeHidden.ps1" }
$children=[Collections.Generic.List[Diagnostics.Process]]::new()
function Start-BenchParticipant([string]$Role,[string[]]$Flags) {
    $info=[Diagnostics.ProcessStartInfo]::new($exe)
    $info.WorkingDirectory=Split-Path $exe
    foreach ($item in @('-fishPort',"$port",'-logFile',"$run/$Role.log",'-noaudio')+$Flags) {
        [void]$info.ArgumentList.Add($item)
    }
    $process=[BloodstrikeHiddenDesktop]::Start($info)
    $children.Add($process)
    return $process
}
function Wait-BenchLog($Participant,[string]$Role,[string]$Message) {
    $limit=[DateTime]::UtcNow.AddSeconds(38)
    $path="$run/$Role.log"
    while([DateTime]::UtcNow -lt $limit) {
        if(Test-Path -LiteralPath $path) {
            if (Select-String -LiteralPath $path -Pattern 'Exception:|^\[CA FishNet\] .*失败' -Quiet) {throw "Test error in $path"}
            if (Select-String -LiteralPath $path -SimpleMatch $Message -Quiet) {return}
        }
        if($Participant.HasExited) {break}
        Start-Sleep -Milliseconds 100
    }
    throw "Missing $Message in $path"
}
function Read-BenchRecord([string]$Tag) {
    $items=@(Select-String -LiteralPath "$run/client.log" -Pattern "^\[CA Bench\] $Tag ")
    if ($items.Count -ne 1) {throw "Expected one $Tag result."}
    $data=[ordered]@{}
    foreach ($field in [regex]::Matches($items[0].Line,'(\w+)=([0-9.]+)')) {
        $data[$field.Groups[1].Value]=[double]::Parse($field.Groups[2].Value,[Globalization.CultureInfo]::InvariantCulture)
    }
    return $data
}
[BloodstrikeHiddenDesktop]::Open()
try {
    foreach ($i in 1..$Runs) {
        $run=Join-Path $root ('bench-'+(Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
        New-Item -Path $run -ItemType Directory -Force|Out-Null
        $u=[Net.Sockets.UdpClient]::new([Net.IPEndPoint]::new([Net.IPAddress]::Loopback,0))
        try { $port=$u.Client.LocalEndPoint.Port } finally { $u.Dispose() }
        try {
            $hostProcess=Start-BenchParticipant server @('-batchmode','-nographics','-fishServer')
            Wait-BenchLog $hostProcess server 'server UDP ready address=127.0.0.1'
            $client=Start-BenchParticipant client @('-fishClient','-force-d3d11','-screen-fullscreen','0','-screen-width','1280','-screen-height','720','-fishBenchmark')
            Wait-BenchLog $client client 'local ready'
            $other=Start-BenchParticipant peer @('-batchmode','-nographics','-fishClient')
            Wait-BenchLog $other peer 'local ready'
            Wait-BenchLog $client client 'benchmark PASS'
            if (!$client.WaitForExit(8000) -or $client.ExitCode) {throw 'Benchmark exited abnormally.'}
            if(Select-String -LiteralPath "$run/server.log","$run/peer.log" -Pattern 'Exception:|Serializer not found' -Quiet){throw "Unexpected error in $run"}
            $count=if($Baseline){'21(21|53)'}else{'2153'}
            if (!(Select-String -LiteralPath "$run/client.log" -Pattern "roundtrip PASS records=$count" -Quiet)) {throw 'Missing round-trip check.'}
            $info=[ordered]@{sample=(Split-Path $run -Leaf)}
            foreach ($tag in 'codec','view','wire') { $info+=Read-BenchRecord $tag }
            if ($info.n -ne 120 -or $info.ticks -ne 180 -or $info.txBytes -le 0 -or $info.move -le 0) { throw 'Missing benchmark data.' }
            if (!$Baseline -and ($info.instances -ne 2 -or $info.meshes -ne 2 -or $info.move -gt 12)) {throw "Reuse or payload regression in $run"}
            [PSCustomObject]$info | Export-Csv -LiteralPath "$root/samples.csv" -Append
            [PSCustomObject]$info | ConvertTo-Json -Compress
        } finally {
            foreach ($proc in $children) {
                if (!$proc.HasExited) { $proc.Kill();[void]$proc.WaitForExit(3500) }
                $proc.Dispose()
            }
            $children.Clear()
        }
    }
} finally { [BloodstrikeHiddenDesktop]::Close() }
