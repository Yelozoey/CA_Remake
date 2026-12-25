param(
    [Parameter(Mandatory)][string]$Player,
    [Parameter(Mandatory)][string]$Apk,
    [Parameter(Mandatory)][string]$Adb,
    [Parameter(Mandatory)][string]$Serial,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ipaddress]$BindAddress = [Net.IPAddress]::Loopback,
    [string]$TwoFingerDex
)

$ErrorActionPreference = 'Stop'
$package = 'local.crisisfire.fishnet'
$playerPath = (Get-Item -LiteralPath $Player).FullName
$adbPath = (Get-Item -LiteralPath $Adb).FullName
$apkPath = (Get-Item -LiteralPath $Apk).FullName
if ($BindAddress.AddressFamily -ne [Net.Sockets.AddressFamily]::InterNetwork -or $BindAddress.Equals([Net.IPAddress]::Any)) {
    throw '请指定服务端实际监听的 IPv4 地址。'
}
$androidAddress = if ($BindAddress.Equals([Net.IPAddress]::Loopback)) { '10.0.2.2' } else { $BindAddress.ToString() }
$dexPath = if ($TwoFingerDex) {
    if ($Serial -notmatch '^emulator-\d+$') { throw 'ADB 双指驱动仅用于本地模拟器。' }
    (Get-Item -LiteralPath $TwoFingerDex).FullName
}
$runName = 'run-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff')
$outputRoot = (New-Item -ItemType Directory -Path (Join-Path $OutputDirectory $runName) -Force).FullName
$device = @('-s', $Serial)
"Android logs: $outputRoot"
function Wait-AndroidDevice {
    & $adbPath start-server
    $deadline = [DateTime]::UtcNow.AddSeconds(25)
    while ([DateTime]::UtcNow -lt $deadline) {
        if ((& $adbPath @device get-state 2>$null) -eq 'device') { return }
        Start-Sleep -Milliseconds 500
    }
    throw "ADB 无法连接 $Serial。"
}
Wait-AndroidDevice
$sdk = ((& $adbPath @device shell getprop ro.build.version.sdk) -join '').Trim()
if ($sdk -ne '35') { throw "需要 Android 15（API 35），当前为 API $sdk。" }
& $adbPath @device install --no-streaming -r $apkPath
if ($LASTEXITCODE -ne 0) { throw 'APK 安装失败。' }
$activity = & $adbPath @device shell cmd package resolve-activity --brief $package |
    Where-Object { $_ -like "$package/*" } | Select-Object -Last 1
if (!$activity) { throw '找不到 Android 游戏启动入口。' }
$activity = $activity.Trim()

function Start-WindowsPlayer($path, $port, $arguments) {
    $process = [Diagnostics.Process]::new()
    $process.StartInfo.FileName = $playerPath
    $process.StartInfo.WorkingDirectory = Split-Path -Parent $playerPath
    $process.StartInfo.UseShellExecute = $false
    $process.StartInfo.CreateNoWindow = $true
    foreach ($argument in (@('-batchmode','-nographics','-fishPort',"$port",'-logFile',$path) + $arguments)) {
        [void]$process.StartInfo.ArgumentList.Add($argument)
    }
    [void]$process.Start()
    $process
}

function Wait-Log($path, $pattern) {
    $deadline = [DateTime]::UtcNow.AddSeconds(32)
    while ([DateTime]::UtcNow -lt $deadline) {
        if ((Test-Path -LiteralPath $path) -and (Select-String -LiteralPath $path -Pattern $pattern -Quiet)) { return }
        Start-Sleep -Milliseconds 250
    }
    throw "日志中没有 $pattern。参见 $path。"
}

function Wait-AndroidLog($appPid, $path, $pattern) {
    $deadline = [DateTime]::UtcNow.AddSeconds(45)
    $lines = @()
    while ([DateTime]::UtcNow -lt $deadline) {
        $lines = @(& $adbPath @device logcat -d --pid=$appPid -s Unity:I AndroidRuntime:E)
        if ($lines -match $pattern) {
            Set-Content -LiteralPath $path -Value $lines -Encoding utf8
            return
        }
        Start-Sleep -Milliseconds 500
    }
    Set-Content -LiteralPath $path -Value $lines -Encoding utf8
    throw "Android 日志中没有 $pattern。参见 $path。"
}

function Save-AndroidFrame($path) {
    $process = [Diagnostics.Process]::new()
    $process.StartInfo.FileName = $adbPath
    $process.StartInfo.UseShellExecute = $false
    $process.StartInfo.CreateNoWindow = $true
    $process.StartInfo.RedirectStandardOutput = $true
    foreach ($arg in ($device + @('exec-out', 'screencap', '-p'))) {
        [void]$process.StartInfo.ArgumentList.Add($arg)
    }
    [void]$process.Start()
    $file = [IO.File]::Create($path)
    try { $process.StandardOutput.BaseStream.CopyTo($file) } finally { $file.Dispose() }
    $process.WaitForExit()
    if ($process.ExitCode -ne 0) { throw '无法截取 Android 画面。' }
}

foreach ($scenario in 'Touch','Round') {
    $out = Join-Path $outputRoot $scenario
    New-Item -ItemType Directory -Path $out -Force | Out-Null
    $socket = [Net.Sockets.UdpClient]::new([Net.IPEndPoint]::new($BindAddress, 0))
    $port = $socket.Client.LocalEndPoint.Port
    $socket.Dispose()
    $serverArgs = @('-fishServer', '-fishBind', $BindAddress.ToString())
    $clientArgs = @('-fishClient', '-fishAddress', $BindAddress.ToString())
    $extras = @('--ez', 'fishTouchVerify', 'true')
    if ($scenario -eq 'Round') {
        $serverArgs += '-fishRoundVerify'
        $clientArgs += @('-fishProbe', 'round-shooter')
        $extras = @('--es', 'fishProbe', 'round-target')
    }
    $server = $null
    $client = $null
    $remoteDex = $null
    try {
        $server = Start-WindowsPlayer "$out/server.log" $port $serverArgs
        Wait-Log "$out/server.log" 'server UDP ready'
        $client = Start-WindowsPlayer "$out/windows.log" $port $clientArgs
        Wait-Log "$out/windows.log" 'local ready'
        for ($attempt = 0; $attempt -lt 3; $attempt++) {
            Wait-AndroidDevice
            $launch = & $adbPath @device shell am start -S -W -n $activity --ez fishClient true --es fishAddress $androidAddress --ei fishPort $port @extras
            $launch
            if ($LASTEXITCODE -eq 0 -and ($launch -match 'Status: ok')) { break }
        }
        if ($attempt -eq 3) { throw "Android 启动失败（$scenario）。" }
        $appPid = ((& $adbPath @device shell pidof $package) -join '').Trim()
        if ($appPid -notmatch '^\d+$') { throw '未找到 Android 游戏进程。' }
        Wait-AndroidLog $appPid "$out/android.log" 'local ready'
        if ($scenario -eq 'Touch') {
            Wait-Log "$out/server.log" 'started kills='
            Start-Sleep -Seconds 1
            Save-AndroidFrame "$out/android-hud.png"
            $bytes = [IO.File]::ReadAllBytes("$out/android-hud.png")
            if ($bytes.Length -lt 24 -or $bytes[0] -ne 137) { throw 'Android 未生成 PNG 截图。' }
            $width = [Net.IPAddress]::NetworkToHostOrder([BitConverter]::ToInt32($bytes, 16))
            $height = [Net.IPAddress]::NetworkToHostOrder([BitConverter]::ToInt32($bytes, 20))
            $scale = [Math]::Min($width / 1024.0, $height / 768.0)
            $dockY = [int]($height / 2 + 174 * $scale)
            $moveX = [int]($width / 2 - 292 * $scale)
            $fireX = [int]($width / 2 + 292 * $scale)
            if ($dexPath) {
                $remoteDex = "/data/local/tmp/ca-fishnet-two-finger-$port.jar"
                & $adbPath @device push $dexPath $remoteDex
                if ($LASTEXITCODE -ne 0) { throw '双指驱动上传失败。' }
                $windows = & $adbPath @device shell dumpsys window
                if (!($windows -match 'mCurrentFocus=.*local\.crisisfire\.fishnet/')) { throw '请将测试游戏置于模拟器前台。' }
                & $adbPath @device shell "CLASSPATH=$remoteDex" app_process /system/bin AndroidTwoFinger `
                    $moveX $dockY ([int]($width * .62)) ([int]($height * .37)) ([int](95 * $scale)) ([int]($width * .16))
                if ($LASTEXITCODE -ne 0) { throw '安卓双指事件发送失败。' }
                Wait-AndroidLog $appPid "$out/android.log" '\[CA Touch\] dual move=.*turn='
                Save-AndroidFrame "$out/android-dual.png"
            }
            else {
                & $adbPath @device shell input swipe $moveX $dockY $moveX ($dockY - [int](95 * $scale)) 750
            }
            Wait-AndroidLog $appPid "$out/android.log" '\[CA Touch\] move='
            & $adbPath @device shell input swipe $fireX $dockY $fireX $dockY 64
            Wait-AndroidLog $appPid "$out/android.log" '\[CA Touch\] server ammo=29/60'
            Save-AndroidFrame "$out/android-fired.png"
            if ($dexPath) {
                $reloadX = [int]($width / 2 - 74 * $scale)
                $reloadY = [int]($height / 2 + 328 * $scale)
                & $adbPath @device shell input swipe $reloadX $reloadY $reloadX $reloadY 64
                Wait-AndroidLog $appPid "$out/android.log" '\[Original weapon action\] item=403061 action=Reload'
                Start-Sleep -Milliseconds 3750
                Save-AndroidFrame "$out/android-reloaded.png"
                & $adbPath @device shell input swipe $fireX $dockY $fireX $dockY 64
                Wait-AndroidLog $appPid "$out/android.log" '\[CA Touch\] server ammo=29/59'

                $switchX = [int]($width / 2 + 316 * $scale)
                $switchY = [int]($height / 2 + 320 * $scale)
                & $adbPath @device shell input swipe $switchX $switchY $switchX $switchY 64
                Wait-AndroidLog $appPid "$out/android.log" '\[Original weapon action\] item=105021 action=TakeIn'
                Start-Sleep -Milliseconds 350
                & $adbPath @device shell input swipe $fireX $dockY $fireX $dockY 64
                Wait-AndroidLog $appPid "$out/android.log" '\[CA Touch\] server ammo=9/30'
                Save-AndroidFrame "$out/android-pistol.png"
            }
        }
        else {
            Wait-AndroidLog $appPid "$out/android.log" 'client result role=round-target'
            Save-AndroidFrame "$out/android-result.png"
            Wait-AndroidLog $appPid "$out/android.log" 'round PASS role=round-target'
            Wait-Log "$out/windows.log" 'round PASS role=round-shooter'
            Wait-Log "$out/server.log" 'lobby reset'
        }
    }
    finally {
        if ($remoteDex) { & $adbPath @device shell rm -f $remoteDex | Out-Null }
        & $adbPath @device shell am force-stop $package | Out-Null
        foreach ($p in @($client, $server)) {
            if ($null -ne $p -and !$p.HasExited) { $p.Kill(); [void]$p.WaitForExit(3000) }
        }
    }
    "Android $scenario PASS"
    Select-String -LiteralPath "$out/android.log" -Pattern '\[CA (Touch|Round|Remote)\]|round PASS|local ready' |
        Select-Object -Last 12 | ForEach-Object { $_.Line }
}
