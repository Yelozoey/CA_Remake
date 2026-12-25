param(
 [Parameter(Mandatory)][string]$Run,
 [Parameter(Mandatory)][string]$Ffmpeg,
 [Parameter(Mandatory)][string]$Output,
 [ValidateRange(1,8)][int]$Threads=4
)
$ErrorActionPreference='Stop'
$frames=(Resolve-Path "$Run/frames").Path
$times=@(Get-Content "$frames/timing.txt" | ForEach-Object {[double]::Parse($_,[Globalization.CultureInfo]::InvariantCulture)})
if ($times.Count -lt 2) {throw 'No recorded tour'}
# Map each 30 Hz output time to the closest captured frame. Using per-image concat
# durations directly would quantize timing to the image demuxer's default 25 Hz.
for ($i=0; $i -lt $times.Count; $i++){
 if (![double]::IsFinite($times[$i]) -or ($i -gt 0 -and $times[$i] -le $times[$i-1])) {throw "Non-monotonic timestamp at frame $i"}
 if (!(Test-Path -LiteralPath (Join-Path $frames ('{0:d4}.jpg' -f $i)))) {throw "Missing recorded frame $i"}
}
$origin=$times[0]
$duration=$times[-1]-$origin
$frameCount=1+[int][Math]::Round($duration*30)
if (Test-Path -LiteralPath "$frames/frame-index.csv"){
 $expected=if (Test-Path -LiteralPath "$Run/events.csv"){43}else{77}
 if ($times[0] -gt .2 -or [Math]::Abs($times[-1]-$expected) -gt .2) {throw "Capture gap at recording boundary."}
 $origin=0
 $frameCount=$expected*30
}
$index=0
$lines=for($n=0;$n -lt $frameCount;$n++){
 $target=$origin+$n/30.0
 while($index+1 -lt $times.Count -and ($times[$index]+$times[$index+1])/2 -le $target){$index++}
 "file '{0:d4}.jpg'" -f $index
}
$lines | Set-Content "$frames/sequence.txt" -Encoding ascii
& $Ffmpeg -nostdin -v error -y -threads $Threads -r 30 -f concat -safe 1 -i "$frames/sequence.txt" -frames:v $frameCount -vf "scale=in_range=full:out_range=tv:in_color_matrix=bt601:out_color_matrix=bt709,format=yuv420p" -color_range tv -colorspace bt709 -color_primaries bt709 -color_trc bt709 -c:v libx264 -g 30 -threads $Threads -crf 17 -preset fast -movflags +faststart $Output
if($LASTEXITCODE){throw 'Tour encoding failed'}
& $Ffmpeg -nostdin -v error -xerror -threads $Threads -i $Output -f null -
if($LASTEXITCODE){throw 'Tour decode failed'}
Get-Item $Output | Select-Object FullName,Length
