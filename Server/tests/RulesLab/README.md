# 血战回廊 · 纯 C# 规则实验

在 `RulesLab.csproj` 同级目录运行。需要 .NET 9 SDK，无需安装 Unity、FishNet、Python 或 PowerShell。只读取本地记录，未引用第三方包。项目内的 NuGet 配置关闭包源。实验不会启动游戏、打开端口或改写日志。

```sh
dotnet run -c Release
```

单次运行依次完成 15 项规则测试、三种插值时钟的同轨迹回放、51 份服务端日志的 950 条记录核对和 3 个预期失败的反例。在任一环节得到意外结果，退出码为非零值。日志和程序的运行时拷贝由 .NET 放在本地 `bin`、`obj` 目录。

## 看哪几行

| 模拟步 | 事件 | 结果 |
| ---: | --- | --- |
| 831、965、1044 | 三次开火 | 主槽从 30/60 依次变成 29/60、28/60、27/60 |
| 1108 | 开始换弹 | 计划到第 1205 步才转移弹药 |
| 1152 | 切到副槽 | 第一次换弹中断。副槽显示 10/30，主槽保持 27/60 |
| 1194 | 切回主槽 | 在完整记录中可看到 27/60 |
| 1266、1363 | 再次换弹并到期 | 一次转移 3 发，主槽变为 30/57 |

`slot` 为当前槽位，11 是主槽，12 是副槽。`version` 为该次装备选择的版本。`ready` 是该动作的截止步，`ammo` 为当前槽位的弹匣与备弹。`accepted` 为当前生命内累计通过的开火次数。

```sh
dotnet run -c Release -- --steps
dotnet run -c Release -- --clock
dotnet run -c Release -- --negative
dotnet run -c Release -- --replay ../../../Reports/FishNet/Engineering/Evidence/rules/ten-kill-outage.log
```

`--steps` 显示实录的全部规则变化，也可追加日志文件路径。`--clock` 对同一条合成抖动序列比较直接显示、固定缓冲和自适应缓冲。`--negative` 仅在内存副本改错弹药、插入重复记录或删除记录，检查首次分歧行号为 13、14 和 13。

## 代码与验证范围

- `../../../Assets/AuthorityFishNet` 中五份 C# 代码直接参与规则实验编译。`BattleLoadout.cs` 负责规则状态，`BattleTrace.cs` 输出状态，`PendingActions.cs` 处理本地动作反馈额度，`SnapshotWindow.cs` 与 `PoseClock.cs` 负责历史有效性与插值时钟。
- `../BloodstrikeRules/Replay.cs` 对每个角色重建独立状态机，验证操作顺序、时钟、决定与全部 16 个状态字段。源记录中竖线前是输入和决定，竖线后是服务端的执行后状态。
- `../BloodstrikeRules/Program.cs` 用独立预期检查边界与 30 万个模拟步。`../PlaybackTests.cs.txt` 负责时钟回放。`Lab.cs` 只负责命令行、批量运行和展示。
- 这个命令不加载美术资源、Unity 运行时和网络库。它不模拟 Unity 物理、角色命中几何、真实延迟或丢包。复算与游戏共享状态机代码，配合独立预期与 Unity 双端检查使用。
