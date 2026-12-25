#Requires -Version 7.0
# Build disposable, isolated copies. Never open the user's asset library in the Unity editor.
[CmdletBinding()]
param(
    [string]$Stage = (Join-Path $env:TEMP 'CA-Remake-Isolated-Unity'),
    [string]$OutputDirectory,
    [string]$Editor,
    [string]$PackageCache,
    [switch]$Release
)
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/../..").Path
$Stage=[IO.Path]::GetFullPath($Stage,(Get-Location).Path)
$tempRoot=[IO.Path]::GetFullPath($env:TEMP).TrimEnd('\')+'\'
if (!$Stage.StartsWith($tempRoot,[StringComparison]::OrdinalIgnoreCase) -or $Stage.TrimEnd('\') -eq $tempRoot.TrimEnd('\')) {
    throw 'Choose a dedicated staging directory under TEMP.'
}
$tag=Join-Path $Stage '.bloodstrike-stage'
if ((Test-Path -LiteralPath $Stage) -and (!(Test-Path -LiteralPath $tag) -or (Get-Content $tag -Raw).Trim() -ne $root)) {
    throw "Refusing to modify an unrecognized staging folder $Stage."
}
if (Test-Path "$Stage/Temp/UnityLockfile") { throw "The staging project is already open." }
$version=(Get-Content "$root/ProjectSettings/ProjectVersion.txt" -First 1).Split(' ')[1]
if (!$Editor) { $Editor="C:/Program Files/Unity/Hub/Editor/$version/Editor/Unity.exe" }
if (!(Test-Path -LiteralPath $Editor)) { throw "Missing Unity $version editor." }
$variant=if($Release){'Release'}else{'Development'}
if (!$OutputDirectory) {
    $OutputDirectory=Join-Path $env:LOCALAPPDATA "CAReverse/BloodstrikeEngineering/$variant"
}
$out=[IO.Path]::GetFullPath($OutputDirectory,(Get-Location).Path)
if (Test-Path "$out/BloodstrikeLocal.exe") {throw 'Use a new output directory to keep old builds reproducible.'}
$bin=Join-Path $out 'BloodstrikeLocal.exe'
$log=Join-Path (Split-Path $out) ("build-"+(Split-Path $out -Leaf)+'.log')
$method=if($Release){'AuthorityFishNetBuild.BuildWindowsRelease'}else{'AuthorityFishNetBuild.Build'}
function Copy-StageTree([string]$From,[string]$To) {
    & robocopy $From $To /E /XJ /COPY:DAT /R:1 /W:1 /MT:4 /NDL /NFL /NP /NJH /NJS
    if ($LASTEXITCODE -gt 7){throw "Cannot stage $From, robocopy exit $LASTEXITCODE"}
}
foreach($p in $out,$Stage,"$Stage/Packages","$Stage/Assets/Editor","$Stage/Server/crisisfire/gamedata") {
    [void][IO.Directory]::CreateDirectory($p)
}
Set-Content -LiteralPath $tag -Value $root -Encoding utf8
foreach($folder in '02_Geometry','03_Animations','04_Textures','05_Materials','07_Prefabs','08_Scenes','10_Shaders','AuthorityPilot','AuthorityFishNet') {
    Copy-StageTree "$root/Assets/$folder" "$Stage/Assets/$folder"
    Copy-Item -LiteralPath "$root/Assets/$folder.meta" -Destination "$Stage/Assets/" -Force
}
foreach ($name in 'AuthorityPilotBuild','AuthorityPilotLighting','AuthorityPilotOriginalVisuals','AuthorityFishNetBuild','AuthorityFishNetCharacters','AuthorityFishNetProbes') {
    Copy-Item -LiteralPath "$root/Assets/Editor/$name.cs","$root/Assets/Editor/$name.cs.meta" -Destination "$Stage/Assets/Editor/" -Force
}
foreach($file in 'Role.json','DamageCoefficient.json') {
    Copy-Item -LiteralPath "$root/Server/crisisfire/gamedata/$file" -Destination "$Stage/Server/crisisfire/gamedata/" -Force
}
Copy-StageTree "$root/ProjectSettings" "$Stage/ProjectSettings"
$manifest=Get-Content -LiteralPath "$root/Packages/manifest.json" -Raw | ConvertFrom-Json -AsHashtable
$cache=if ($PackageCache) { $PackageCache } else { Join-Path $root 'Library/PackageCache' }
# Use the exact resolved FishNet 4.7.4 package and its local dependencies when the checkout has them.
$cached=@('com.firstgeargames.fishnet@669674f58d09','com.unity.nuget.mono-cecil@e899d8bace39','com.unity.nuget.newtonsoft-json@4dfd81071c64')
if (!($cached | Where-Object {!(Test-Path "$cache/$_/package.json")})) {
    foreach ($folder in $cached) {
        $path=(Resolve-Path -LiteralPath "$cache/$folder").Path.Replace('\','/')
        $manifest.dependencies[$folder.Split('@')[0]]="file:$path"
    }
}
$manifest | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath "$Stage/Packages/manifest.json" -Encoding utf8
$argList=@('-batchmode','-nographics','-quit','-projectPath',$Stage,'-executeMethod',$method,'-fishOutput',$bin,'-logFile',$log,'-job-worker-count','4')
$quoted=foreach($item in $argList){ '"'+$item+'"' }
$process=Start-Process -FilePath $Editor -ArgumentList $quoted -WindowStyle Hidden -PassThru
$process.WaitForExit()
if ($process.ExitCode -ne 0 -or !(Test-Path $bin)) {
    Select-String -LiteralPath $log -Pattern 'error CS|error |[Ee]xception|failed|aborting|BuildFailedException' |
        Select-Object -Last 12 | ForEach-Object Line
    throw "Build failed. See $log"
}
$files=Get-ChildItem -LiteralPath "$Stage/Assets/AuthorityPilot","$Stage/Assets/AuthorityFishNet","$Stage/Assets/Editor" -Filter '*.cs' -File -Recurse
$hashes=foreach($file in $files){
    $relative=[IO.Path]::GetRelativePath($Stage,$file.FullName).Replace('\','/')
    $hash=(Get-FileHash $file.FullName).Hash
    if (!(Test-Path "$root/$relative") -or (Get-FileHash "$root/$relative").Hash -ne $hash) {throw "Source mismatch $relative"}
    "$hash  $relative"
}
$hashes | Sort-Object | Set-Content "$log.sha256" -Encoding utf8
"Built $variant $bin"
