# Export the first chapter of a completed hidden Windows demo, using the recorded frame timestamps.
param(
    [Parameter(Mandatory)][string]$Run,
    [Parameter(Mandatory)][string]$Ffmpeg,
    [Parameter(Mandatory)][string]$OutputDirectory
)
$ErrorActionPreference='Stop'
$player=Get-Content "$Run/player.log" -Encoding UTF8
foreach ($expected in @('^\[CA Stage\] solid=True','shot=2 outcome=Hit live=False rewind=True .*historyHit=True','tour complete .*compare=True')){
    if (!($player -match $expected)){throw "Missing demonstration evidence $expected"}
}
if ($player -match 'Exception:|unsupported shader'){throw 'Check rendering errors in player.log'}
New-Item -ItemType Directory -Force $OutputDirectory | Out-Null
$folder=(Resolve-Path $OutputDirectory).Path
& "$PSScriptRoot/Export-BloodstrikeTour.ps1" -Run $Run -Ffmpeg $Ffmpeg -Output "$folder/Full.mp4"
$times=@(Get-Content "$Run/frames/timing.txt" | ForEach-Object {[double]::Parse($_,[Globalization.CultureInfo]::InvariantCulture)})
if ($times[-1]-$times[0] -lt 50) {throw 'Incomplete capture.'}
foreach ($item in @(@('Start',2),@('Motion',6.5),@('Now',10),@('Rewind',14.6),@('Result',18.3))){
    $i=0
    while($i -lt $times.Count-1 -and $times[$i]-$times[0] -lt $item[1]){$i++}
    Copy-Item "$Run/frames/$('{0:0000}.jpg' -f $i)" "$folder/$($item[0]).jpg" -Force
}
# Leave a small margin before the camera returns to the live match.
& $Ffmpeg -v error -y -i "$folder/Full.mp4" -t 19.85 -pix_fmt yuv420p -c:v libx264 -threads 4 -crf 16 -preset fast -movflags +faststart "$folder/Replay.mp4"
if($LASTEXITCODE){throw 'Replay encoding failed'}
& $Ffmpeg -v error -xerror -i "$folder/Replay.mp4" -f null -
if($LASTEXITCODE){throw 'Replay decode failed'}
Get-Content "$Run/player.log","$Run/server.log" | Where-Object {$_ -match '^\[CA (Echo|Stage|Demo|Compare|Rewind|Regions|Combat)\]'} | Set-Content "$folder/Tour.txt" -Encoding utf8
Get-Item "$folder/Replay.mp4" | Select-Object FullName,Length
