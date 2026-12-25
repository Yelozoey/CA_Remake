#Requires -Version 7.0
# No Unity player, live sockets, desktop windows or external modules are required.
[CmdletBinding()]
param(
    [string]$Evidence=(Join-Path $PSScriptRoot '../../Reports/FishNet/Engineering/Evidence'),
    [string]$Package,
    [switch]$WorkshopOnly
)
$ErrorActionPreference='Stop'
$Evidence=(Resolve-Path -LiteralPath $Evidence).Path
$root=(Resolve-Path -LiteralPath "$PSScriptRoot/../..").Path
$data=Get-Content -LiteralPath "$Evidence/data.json" -Raw | ConvertFrom-Json
if ($data.binary -notmatch '^[0-9a-f]{64}$') {throw 'Missing player hash.'}
if ($Package -and (Get-FileHash -LiteralPath "$Package/BloodstrikeLocal_Data/Managed/Assembly-CSharp.dll").Hash -ne $data.binary) {
    throw 'The development player was not used in these tests.'
}
$manifest=Get-Content -LiteralPath "$Evidence/source.sha256"
$matched=0
foreach($row in $manifest){
    if ($row -notmatch '^([0-9a-f]{64})  (Assets/(?:AuthorityFishNet|AuthorityPilot|Editor)/[A-Za-z0-9_/]+\.cs)$') {throw 'Bad project source manifest.'}
    $expected=$Matches[1]
    $path=$Matches[2]
    if ((Get-FileHash -LiteralPath "$root/$path").Hash -ne $expected) {throw "Source changed since capture $path"}
    $matched++
}
if (!$matched) {throw 'Empty source manifest.'}
$checks=@(Import-Csv -LiteralPath "$Evidence/checks.csv")
if ($checks.Count -ne $data.tests -or @($checks|Where-Object status -ne 'PASS').Count) {throw 'Missing or failed checks.'}
$traces=@(Import-Csv -LiteralPath "$Evidence/replay.csv")
if ($traces.Count -ne $data.network.replayCases -or ($traces|Measure-Object rows -Sum).Sum -ne $data.network.replayRows) {
    throw 'Rule index counts do not match the report.'
}
$logs=@(Get-ChildItem -LiteralPath "$Evidence/rules" -File -Filter '*.log')
if ($logs.Count -ne $traces.Count+1) {throw 'Rule trace count mismatch.'}
"Sources PASS files=$matched checks=$($checks.Count) binary=$($data.binary)"
$work=Join-Path ([IO.Path]::GetTempPath()) ('Bloodstrike-Offline-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
$work=(Resolve-Path -LiteralPath $work).Path
try {
    & dotnet build "$PSScriptRoot/BloodstrikeRules/BloodstrikeRules.csproj" --configuration Release --artifacts-path $work --nologo -v:q
    if ($LASTEXITCODE) {throw 'Cannot compile the replay tool.'}
    $tool="$work/bin/BloodstrikeRules/release/BloodstrikeRules.dll"
    $verified=0
    $total=0
    foreach($log in $logs) {
        if ($WorkshopOnly -and $log.BaseName -ne 'workshop') {continue}
        $out=& dotnet $tool --replay $log.FullName
        if ($LASTEXITCODE -or $out -notmatch '^Replay PASS rows=(\d+) actors=(\d+) lives=(\d+) accepted=(\d+) deferred=(\d+)$') {throw "Diverged in $($log.Name)"}
        $stats=$Matches.Clone()
        if ($log.BaseName -eq 'workshop') {
            if ([int]$stats[1] -ne $data.workshop.journal -or [int]$stats[4] -ne $data.workshop.shots.Count) {throw 'Workshop trace mismatch.'}
            "Workshop $out"
        } else {
            $item=@($traces | Where-Object test -eq $log.BaseName)
            if ($item.Count -ne 1) {throw "Missing index entry for $($log.Name)"}
            $i=1
            foreach($k in 'rows','actors','lives','accepted','deferred'){
                if ($item[0].$k -ne $stats[$i]) {throw "Index mismatch in $($log.Name) $k"}
                $i++
            }
        }
        $verified++
        $total+=[int]$stats[1]
    }
    if (!$verified) {throw 'No valid traces.'}
    "Offline replay PASS logs=$verified rows=$total"
    # Negative controls modify only a disposable copy of the recorded expected state.
    $lines=[IO.File]::ReadAllLines("$Evidence/rules/workshop.log")
    $i=0
    while($i -lt $lines.Count -and $lines[$i] -notmatch ',offer,.+Accepted\|.+,29,60,') {$i++}
    if ($i -ge $lines.Count-1) {throw 'Missing first accepted request.'}
    $bad="$work/synthetic.log"
    foreach($type in 'inventory','duplicate','missing'){
        $test=[Collections.Generic.List[string]]::new([string[]]$lines)
        if ($type -eq 'inventory') {$test[$i]=$test[$i].Replace(',29,60,',',28,60,')}
        if ($type -eq 'duplicate') {$test.Insert($i+1,$lines[$i])}
        if ($type -eq 'missing') {$test.RemoveAt($i)}
        [IO.File]::WriteAllLines($bad,$test)
        $expect=$i+1+[int]($type -eq 'duplicate')
        $PSNativeCommandUseErrorActionPreference=$false
        $msg=(& dotnet $tool --replay $bad 2>&1|Out-String)
        if ($LASTEXITCODE -ne 1 -or $msg -notmatch "Replay divergence line=$expect row=$expect ") {throw "Negative control failed $type"}
        "Negative control PASS type=$type firstDivergence=$expect"
    }
} finally {
    $parent=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\','/')
    if ((Split-Path -Parent $work) -eq $parent -and (Split-Path -Leaf $work) -match '^Bloodstrike-Offline-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}

# The last deliberately corrupted trace exits 1. All assertions above must pass first.
exit 0
