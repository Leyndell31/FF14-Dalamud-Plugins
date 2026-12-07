# FF14 国服卫月插件库

个人开发的 FF14 国服（卫月 Dalamud / XIVLauncherCN）插件，源码公开，欢迎读代码、提 issue。

## 库链接

在卫月「设置 → 插件仓库」里添加：

```
https://raw.githubusercontent.com/Leyndell31/FF14-Dalamud-Plugins/refs/heads/main/repo.json
```

## 插件

| 插件 | 说明 | 源码 |
|---|---|---|
| 副本脱战自动冲刺 | 副本里脱离战斗后自动开启疾跑 | [副本脱战自动冲刺](副本脱战自动冲刺/AutoSprint) |
| 副本中自动召唤 | 副本里非战斗状态自动召唤宝石兽/小仙女 | [副本中自动召唤](副本中自动召唤/AutoSummonPet) |
| 读条滑步提示 | 咏唱结束前 0.5 秒画红绿滑步方框 | [读条滑步提示](读条滑步提示/CastSlideHUD) |
| 自定义玩家名称 | 改铭牌、聊天框、目标信息栏里的名字/称号 | [自定义玩家名称](自定义玩家名称/PlayerNameDIY) |
| 强调显示自身Buff | 自己给的 Buff 排最前并放大图标 | [强调显示自身Buff](强调显示自身Buff/FocusOnYourBuffs) |
| 跨服小队列表优化 | 跨服小队列表也能左键选中、右键菜单 | [跨服小队列表优化](跨服小队列表优化/PartyListOptimization) |
| 远程莫古邮件 | 任意地图打开莫古邮件窗口（DTR 左键或 `/mmail`） | [远程莫古邮件](远程莫古邮件/RemoteMoogleMail) |
| 查看指定玩家装等 | 检视界面显示对方平均品级（✿0000） | [查看指定玩家装等](查看指定玩家装等/InspectItemLevel) |
| 坐骑投影 | 把任意坐骑的模型、音效、姿势和 BGM 投影到你的坐骑上 | [坐骑投影](坐骑投影/MountModelSwap) |

## 构建

需要 .NET 10 SDK、Visual Studio 2026（或 dotnet CLI），以及本机的国服卫月开发程序集
`%APPDATA%\XIVLauncherCN\addon\Hooks\dev\`（装了 XIVLauncherCN 并开启开发模式就有）。
所有工程都用 `Dalamud.CN.NET.Sdk/15.0.0`，自动引用 Dalamud API 15，不需要手写 `<Reference>`。

```powershell
# 编译单个插件
.\build.ps1 -Plugin AutoSprint

# 编译全部（Release 会额外打 latest.zip）
.\build.ps1 -Plugin all -Configuration Release
```

产物在 `<中文名>\<InternalName>\bin\Debug\`（`.dll` + `.json`）；Release 还会在
`bin\Release\<InternalName>\latest.zip` 打一个可直接安装的包。

## 许可证

MIT，见 [LICENSE](LICENSE)。`PlayerNameDIY` 的部分实现改编自 FFXIV_BetterFakeName（MIT），
第三方声明见 [THIRD-PARTY-NOTICES.txt](自定义玩家名称/PlayerNameDIY/THIRD-PARTY-NOTICES.txt)。

本仓库与 Square Enix 无关。使用第三方插件可能违反游戏条款，请自行判断风险。
