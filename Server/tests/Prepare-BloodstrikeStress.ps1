# The Windows development player includes a loopback-only fixture guarded by DEVELOPMENT_BUILD.
# Older CI can retain this preflight. No text substitution into the player sources is needed.
param([Parameter(Mandatory)][string]$StagingProject)
$ErrorActionPreference='Stop'
$folder=Join-Path $StagingProject 'Assets/AuthorityFishNet'
if (!(Test-Path "$folder/BloodstrikeStressProbe.cs") -or (Test-Path "$folder/MatchQA.cs")) {
    throw 'Refresh the staged project. Use the current development sources without the legacy injected MatchQA file.'
}
Write-Verbose 'Bloodstrike stress probe is built in.'
