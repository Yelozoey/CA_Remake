# Standalone replay of the production clock on an identical jitter trace.
param([string]$Root=(Join-Path $PSScriptRoot '../../Assets/AuthorityFishNet'))
$ErrorActionPreference='Stop'
$src=Get-Content -LiteralPath "$Root/PoseClock.cs" -Raw
$tests=Get-Content -LiteralPath "$PSScriptRoot/PlaybackTests.cs.txt" -Raw
if (-not ('PlaybackTests' -as [type])) {
    Add-Type -TypeDefinition ("using AuthorityFishNet;`n"+$src+"`n"+$tests)
}
[PlaybackTests]::Run()
