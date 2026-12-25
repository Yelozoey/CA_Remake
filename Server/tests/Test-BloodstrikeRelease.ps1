#Requires -Version 7.0
param(
    [Parameter(Mandatory)][string]$Package,
    [string]$OutputDirectory=(Join-Path $env:TEMP 'Bloodstrike-Release')
)
$ErrorActionPreference='Stop'
$dll=(Resolve-Path -LiteralPath "$Package/BloodstrikeLocal_Data/Managed/Assembly-CSharp.dll").Path
$stream=[IO.File]::OpenRead($dll)
try {
    $pe=[System.Reflection.PortableExecutable.PEReader]::new($stream)
    try {
        $md=[System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        $symbols=@(
            foreach ($h in $md.TypeDefinitions) { $md.GetString($md.GetTypeDefinition($h).Name) }
            foreach ($h in $md.MethodDefinitions) { $md.GetString($md.GetMethodDefinition($h).Name) }
        )
    } finally { $pe.Dispose() }
} finally { $stream.Dispose() }
foreach($sym in 'BloodstrikeProtocol','BattleLoadout','BloodstrikeInputCodec','ReceiveCombat','ApplyCombat','PoseClock','SampleDirectFrame'){
    if ($sym -notin $symbols) { throw "Missing gameplay symbol $sym" }
}
foreach($sym in 'BloodstrikeFrameRecorder','PlaybackProbe','RunBenchmark','RunStressQA','VerifyDelivery','TraceRule','RunWorkshop','DrawWorkshop'){
    if ($sym -in $symbols) { throw "Development-only symbol found in release $sym" }
}
"Release symbols PASS assembly=$((Get-FileHash -LiteralPath $dll).Hash)"
$exe=& "$PSScriptRoot/Start-BloodstrikeDemo.ps1" -StageOnly -Package $Package
& "$PSScriptRoot/Test-FishNetBloodstrike.ps1" -Player $exe -HiddenDesktop -Graphics -ConnectionOnly -OutputDirectory $OutputDirectory
