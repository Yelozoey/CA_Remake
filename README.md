# 血战回廊 · CA Remake

基于 Unity 6 和 FishNet 的单图 1v1 FPS 联机战斗工程。一个独立服务端与两个 Windows 客户端在本机通过 UDP 直连，支持移动、射击、切枪、换弹、复活、计分与结算。

![同一枪的两种查询结果。青色轮廓对应开火时的目标，实体对应裁决时的位置。](Reports/FishNet/Engineering/Preview.jpg)

上图来自开发版实测。开火时画面年龄为 **116.1 ms**。横移目标在裁决时已离开准星，按射手看到的历史姿态查询则命中。两次查询只结算一次。[查看对应记录](Reports/FishNet/Engineering/Evidence/tour-client.log)

## 先运行离线测试

安装 .NET 9 SDK 后，在仓库根目录执行以下命令。它直接编译项目中的 C# 战斗规则，不需要 Unity，也不会启动游戏或监听端口。

```sh
dotnet run --project Server/tests/RulesLab/RulesLab.csproj -c Release
```

预期通过 15 项规则测试，比较三种插值时钟，复算 51 份服务端记录中的 950 条事件，并验证三个故障反例。[规则实验说明](Server/tests/RulesLab/README.md)

## 构建与运行

使用 Unity **6000.6.8f1**、Windows x64 Mono、Git 和 PowerShell 7。首次导入需联网解析 [Packages/manifest.json](Packages/manifest.json) 中固定提交的 FishNet 4.7.4 及相关包。传输层为 Tugboat / LiteNetLib，协议为 v3。

### 方式一　用 Unity 编辑器

在 Unity Hub 中添加仓库根目录，等待资源导入和脚本编译完成。在菜单中选择 **CA → FishNet → Build Windows release**，程序会生成入口场景和角色预制体并构建到 `Reports/FishNet/WindowsRelease`。开发版菜单为 **Build Windows local**。构建脚本会自动加入入口和地图，无需手动设置场景列表。

### 方式二　用隔离构建脚本

在仓库根目录打开 PowerShell 7。下列命令创建独立的临时 Unity 工程和新的输出目录。默认使用 Unity Hub 的标准安装路径，其他路径可通过 `-Editor` 指定。去掉 `-Release` 可生成开发版。

```powershell
$run = Join-Path $env:TEMP ('CA_Remake-' + [guid]::NewGuid().ToString('N'))
$bin = Join-Path $run 'Release'
& ./Server/tests/Build-BloodstrikeWindows.ps1 -Stage "$run/Project" -OutputDirectory $bin -Release
```

### 同机双端对局

用同一份构建启动三个进程。使用编辑器构建时，先设置 `$bin = (Resolve-Path ./Reports/FishNet/WindowsRelease).Path`。先启动服务端，确认日志中出现 `server UDP ready` 后，在同一终端启动两名玩家。

```powershell
# 服务端，监听 127.0.0.1:27025
Set-Location $bin
$log = Join-Path $bin 'server.log'
$server = Start-Process -FilePath .\BloodstrikeLocal.exe -PassThru -WindowStyle Hidden -ArgumentList ('-batchmode -nographics -noaudio -fishServer -fishBind 127.0.0.1 -fishPort 27025 -logFile "' + $log + '"')
while (!(Test-Path $log) -and !$server.HasExited) { Start-Sleep -Milliseconds 300 }
Get-Content $log -Wait  # 看到 ready 后按 Ctrl+C 停止查看日志
```

```powershell
# 在包含 BloodstrikeLocal.exe 的目录运行
1..2 | ForEach-Object {
    Start-Process -FilePath .\BloodstrikeLocal.exe -ArgumentList '-fishClient -fishAddress 127.0.0.1 -fishPort 27025 -screen-fullscreen 0 -screen-width 960 -screen-height 540'
}
```

两个窗口均由玩家控制。右键锁定鼠标，Esc 释放，WASD 移动，空格跳跃，左 Ctrl 下蹲，左键开火，R 换弹，1 / 2 切换武器。关闭两个玩家窗口后，在同一终端运行 `if (!$server.HasExited) { $server.Kill() }` 结束本次对局的服务端。

## 从哪里读代码

| 问题 | 实现 |
| --- | --- |
| 为什么按下移动后不用等一趟网络往返？ | [输入采样](Assets/AuthorityPilot/PilotMovementReview.cs)按渲染帧去重。[网络角色](Assets/AuthorityFishNet/BloodstrikePlayer.cs)接入预测、权威校正和未确认输入的重放。服务端以 30 Hz 模拟移动。 |
| 远端角色如何平滑移动？ | [姿态时钟](Assets/AuthorityFishNet/PoseClock.cs)按到包抖动调整插值缓冲，常规快照频率为 15 Hz。 |
| 移动目标如何判定命中？ | [快照历史](Assets/AuthorityFishNet/SnapshotWindow.cs)按快照编号和插值比例重建所见时刻。[受击区域](Assets/AuthorityFishNet/BloodstrikeRegions.cs)独立于移动碰撞，历史超过 200 ms 时改查当前姿态。 |
| 本地动作和服务端结果如何对齐？ | [武器状态机](Assets/AuthorityFishNet/BattleLoadout.cs)处理换弹中断、冷却和库存。[战斗同步](Assets/AuthorityFishNet/BloodstrikeCombat.cs)按版本去重，避免确认到达时重复反馈。 |

## 测试数据与范围

- [优化前](Reports/FishNet/Engineering/Evidence/before.csv)与[优化后](Reports/FishNet/Engineering/Evidence/after.csv)各测五轮。每轮预热 8 次，再切枪 120 次。[武器视图](Assets/AuthorityPilot/PilotViewWeapon.cs)按槽复用骨架与网格，表现层切换调用 P50 的五轮中位数从 523.9 μs 降至 22.8 μs。
- [输入编码](Assets/AuthorityFishNet/BloodstrikeInputCodec.cs)优化后，180 步纯移动的上行数据量中位数由 13,888 B 降到 4,872 B。Tugboat 层计数不含 IP 和 UDP 头。
- [四档模拟网络](Reports/FishNet/Engineering/Evidence/network.csv)覆盖移动校正和历史查询。[连续操作测试](Reports/FishNet/Engineering/Evidence/stress.csv)中 132 次开火全部得到确认，无重复播放。[3 秒断流测试](Reports/FishNet/Engineering/Evidence/ten-kill-outage.log)验证的是连接仍存在时的状态恢复。原局断线重连、公网部署和多房间容量均未在本版验证。

这些数据来自同一重制工程的本机对照。在仓库根目录的 PowerShell 7 中执行 `./Reports/FishNet/Engineering/Review.ps1 -Replay` 可检查存档证据、对应的 59 份 C# 源码和规则回放。`-Builds` 仅适用于原始验收包，重新构建的二进制文件哈希可能不同。修改源码后，请用当前代码重新运行独立规则测试。

## 资源范围

本仓库聚焦《全民枪战》血战回廊单图的技术重制，保留构建依赖的地图、角色、手部动画、贴图和 HUD。原有游戏素材的权利归各自权利人。本仓库不含原 APK、完整素材库、反编译目录、已构建客户端或个人面试资料。

