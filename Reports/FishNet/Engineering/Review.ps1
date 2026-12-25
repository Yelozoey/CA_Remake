#Requires -Version 7.0
# Read-only verification by default. No game, listener, network fetch or change to the firewall.
[CmdletBinding()]
param(
    [switch]$Replay,
    [switch]$Builds,
    [string]$BuildRoot=(Join-Path $env:LOCALAPPDATA 'CAReverse/BloodstrikeEngineering/20261216-34c730d7ad')
)
$ErrorActionPreference='Stop'
function Test-BloodstrikeManifest {
    param([string]$Folder,[string]$Manifest,[string]$Label)
    $dir=(Resolve-Path -LiteralPath $Folder).Path
    $checked=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach($row in Get-Content -LiteralPath $Manifest){
        if ($row -notmatch '^([a-f0-9]{64})  (.+)$') {throw "Malformed $Label manifest"}
        $expected=$Matches[1]
        $name=$Matches[2]
        $file=[IO.Path]::GetFullPath($name,$dir)
        if (!$file.StartsWith($dir.TrimEnd('\','/')+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) -or !$checked.Add($file)) {throw "Unexpected entry $name"}
        if ($expected -ne (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash) {throw "$Label hash mismatch $name"}
    }
    if (!$checked.Count) {throw "Missing entries in $Label"}
    "$Label PASS files=$($checked.Count)"
}
Test-BloodstrikeManifest $PSScriptRoot "$PSScriptRoot/checksums.sha256" 'Evidence'
if ($Builds) {
    foreach($variant in 'Development','Release'){
        Test-BloodstrikeManifest "$BuildRoot/$variant" "$PSScriptRoot/Evidence/$variant.sha256" $variant
    }
}
if ($Replay){
    $cmd=Join-Path $PSScriptRoot '../../../Server/tests/Test-BloodstrikeEvidence.ps1'
    if (!(Test-Path -LiteralPath $cmd)) {throw 'Replay requires the original source checkout and .NET 9 SDK.'}
    $params=@{Evidence="$PSScriptRoot/Evidence"}
    if ($Builds) {$params.Package=Join-Path $BuildRoot Development}
    & $cmd @params
}
