#Requires -Version 7.0
param([string[]]$Replay=@())
$ErrorActionPreference='Stop'
$artifacts=Join-Path $env:TEMP 'CA-Bloodstrike-CoreTests'
& dotnet build "$PSScriptRoot/BloodstrikeRules/BloodstrikeRules.csproj" --configuration Release --artifacts-path $artifacts --nologo -v:q
if ($LASTEXITCODE) {throw 'Build failed'}
$dll="$artifacts/bin/BloodstrikeRules/release/BloodstrikeRules.dll"
if ($Replay.Count) {
    foreach($path in $Replay) {
        & dotnet $dll --replay (Resolve-Path -LiteralPath $path).Path
        if ($LASTEXITCODE) { throw "Rule divergence in $path" }
    }
    return
}
& dotnet $dll
if ($LASTEXITCODE) {throw 'Battle rules tests failed'}
& "$PSScriptRoot/Test-BloodstrikePoseClock.ps1"
