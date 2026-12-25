#Requires -Version 7.0
# Assemble offline artifacts from ONE immutable development build and its captures.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Package,
    [Parameter(Mandatory)][string]$SourceManifest,
    [Parameter(Mandatory)][string]$Suite,
    [Parameter(Mandatory)][string]$Workshop,
    [Parameter(Mandatory)][string]$NetworkTour,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$Control=(Join-Path $PSScriptRoot '../../Reports/FishNet/Engineering/Evidence'),
    [string]$EarlierExpired,
    [string]$EarlierDelayed,
    [string]$Python='python',
    [string]$Ffmpeg='ffmpeg',
    [ValidateRange(1,8)][int]$Threads=4,
    [switch]$TestPage
)
$ErrorActionPreference='Stop'
$dest=[IO.Path]::GetFullPath($OutputDirectory,(Get-Location).Path)
if (Test-Path -LiteralPath $dest) {throw 'Choose a new directory. Existing reports are immutable.'}
$pythonExe=(Get-Command -Name $Python -CommandType Application|Select-Object -First 1).Source
$codec=(Get-Command -Name $Ffmpeg -CommandType Application|Select-Object -First 1).Source
$extra=@()
if ($EarlierExpired -or $EarlierDelayed) {
    if (!$EarlierExpired -or !$EarlierDelayed) {throw 'Provide both historical samples or leave both out.'}
    $extra=@('--boundary',$EarlierExpired,'--slow',$EarlierDelayed)
}
$evidence=Join-Path $dest 'Evidence'
& $pythonExe -B "$PSScriptRoot/export_bloodstrike_evidence.py" --suite $Suite --control $Control --main $Workshop --tour $NetworkTour --out $evidence --player $Package --sources $SourceManifest @extra
if ($LASTEXITCODE) { throw 'Evidence verification failed. No page generated.' }
& "$PSScriptRoot/Test-BloodstrikeEvidence.ps1" -Evidence $evidence -Package $Package |
    Where-Object {$_ -match 'PASS'} | Tee-Object -FilePath "$evidence/offline-replay.log"
& "$PSScriptRoot/Export-BloodstrikeTour.ps1" -Run $Workshop -Ffmpeg $codec -Threads $Threads -Output "$dest/Workshop.mp4"
& "$PSScriptRoot/Export-BloodstrikeTour.ps1" -Run $NetworkTour -Ffmpeg $codec -Threads $Threads -Output "$dest/Network.mp4"
& $pythonExe -B "$PSScriptRoot/build_bloodstrike_showcase.py" $dest
if ($LASTEXITCODE) {throw 'Offline report build failed.'}
if ($TestPage) {
    $snapshots=Join-Path $env:TEMP ('Bloodstrike-Page-'+[guid]::NewGuid().ToString('N'))
    & node "$PSScriptRoot/BloodstrikeShowcase/test_offline.cjs" "$dest/index.html" $snapshots |
        Tee-Object -FilePath "$evidence/page-test.log"
    if ($LASTEXITCODE) {throw 'Headless offline test failed.'}
}
$entries=Get-ChildItem -LiteralPath $dest -Recurse -File | Sort-Object FullName
$entries | ForEach-Object {
    $name=[IO.Path]::GetRelativePath($dest,$_.FullName).Replace('\','/')
    "$((Get-FileHash -LiteralPath $_.FullName).Hash.ToLowerInvariant())  $name"
} | Set-Content -LiteralPath "$dest/checksums.sha256" -Encoding utf8
"Export PASS $dest/index.html"
