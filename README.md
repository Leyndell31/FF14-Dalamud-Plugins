# FF14 国服卫月插件与模组库

个人开发的 FF14 国服（卫月 Dalamud / XIVLauncherCN）插件与 Penumbra 外观模组，源码公开，欢迎读代码、提 issue。

## 卫月插件库链接

在卫月「设置 → 插件仓库」里添加：

```
https://raw.githubusercontent.com/Leyndell31/FF14-Dalamud-Plugins/refs/heads/main/repo.json
```

## 卫月插件

| 插件 | 说明 | 源码 |
|---|---|---|
| 副本脱战自动冲刺 | 副本里脱离战斗后自动开启疾跑 | [副本脱战自动冲刺](副本脱战自动冲刺/AutoSprint) |
| 副本中自动召唤 | 副本里非战斗状态自动召唤宝石兽/小仙女，重登后也会补召 | [副本中自动召唤](副本中自动召唤/AutoSummonPet) |
| 读条滑步提示 | 咏唱结束前 0.5 秒画红绿滑步方框 | [读条滑步提示](读条滑步提示/CastSlideHUD) |
| 自定义玩家名称 | 改铭牌、聊天框、目标信息栏里的名字/称号 | [自定义玩家名称](自定义玩家名称/PlayerNameDIY) |
| 强调显示自身Buff | 自己给的 Buff 排最前并放大图标 | [强调显示自身Buff](强调显示自身Buff/FocusOnYourBuffs) |
| 跨服小队列表优化 | 跨服小队列表也能左键选中、右键菜单 | [跨服小队列表优化](跨服小队列表优化/PartyListOptimization) |
| 远程莫古邮件 | 任意地图打开莫古邮件窗口（DTR 左键或 `/mmail`） | [远程莫古邮件](远程莫古邮件/RemoteMoogleMail) |
| 查看指定玩家装等 | 检视界面显示对方平均品级（✿0000） | [查看指定玩家装等](查看指定玩家装等/InspectItemLevel) |
| 坐骑投影 | 把任意坐骑的模型、音效、姿势和 BGM 投影到你的坐骑上 | [坐骑投影](坐骑投影/MountModelSwap) |
| 绿宝石兽投影为朝日小仙女 | 只把自己的绿宝石兽投影为学者的朝日小仙女，内置并自动安装 Penumbra 模组（需要 Penumbra） | [绿宝石兽投影为朝日小仙女](绿宝石兽投影为朝日小仙女/EosPetHelper) |
| 机工技能按键优化 | 把机工士的狙击弹、热冲击和大威力技能键变成随状态变化的技能键 | [机工技能按键优化](机工技能按键优化/MachinistButtonOptimizer) |
| 黑魔技能按键优化 | 把黑魔法师的炽炎键按魔力、星极档位、星极魂和悖论水晶替换为绝望、爆炎或悖论 | [黑魔技能按键优化](黑魔技能按键优化/BlackMageButtonOptimizer) |

## Penumbra 模组

下面的是 **Penumbra 模组**，不是卫月插件：它们不在 `repo.json` 中，**不能**通过卫月插件库安装，也不会出现在 `/xlplugins` 里。请先安装并启用 Penumbra，再下载 `.pmp` 包在 Penumbra 的「模组列表」中导入并启用。

| 模组 | 说明 | 下载 | 源码 |
|---|---|---|---|
| 巡航驱逐者去除尾气 | 只去掉飞行时的遮挡浓烟，保留尾焰和喷口发光 | [PMP](https://github.com/Leyndell31/FF14-Dalamud-Plugins/releases/download/CruiseChaserNoSmoke/CruiseChaserNoSmoke.pmp) | [巡航驱逐者去除尾气](巡航驱逐者去除尾气/README.md) |
| 巡航驱逐者尾气优化 | 保留动态的轻量暖色尾气，更短更淡、平滑透明，接近加力燃烧室的短尾焰 | [PMP](https://github.com/Leyndell31/FF14-Dalamud-Plugins/releases/download/CruiseChaserExhaust/CruiseChaserExhaust.pmp) | [巡航驱逐者尾气优化](巡航驱逐者尾气优化/README.md) |
| 三神召唤特效隐藏 | 隐藏火神、风神、土神召唤II的释放阶段光效与径向模糊，保留登场、退场、本体模型和宠物后续技能 | [PMP](https://github.com/Leyndell31/FF14-Dalamud-Plugins/releases/download/SummonVfxHide/SummonVfxHide.pmp) | [三神召唤特效隐藏](三神召唤特效隐藏/README.md) |

> 两款巡航驱逐者尾气模组修改同一个特效文件，请只启用其中一个。
> 三神召唤特效隐藏只修改三神的召唤释放特效，可与任意一款巡航驱逐者尾气模组同时启用。

## 构建

以下仅适用于卫月插件；Penumbra 模组不需要编译。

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

`机工技能按键优化` 的部分实现参考并改编自 Wrath Combo（BSD-3-Clause，Copyright (c) 2024, Puni.sh），
第三方声明与完整许可见 [THIRD-PARTY-NOTICES.txt](机工技能按键优化/MachinistButtonOptimizer/THIRD-PARTY-NOTICES.txt)。

Penumbra 模组中修改后的游戏资源来自《最终幻想14》，版权归 Square Enix 所有，仅用于本地视觉修改与学习交流。

本仓库与 Square Enix 无关。使用第三方插件可能违反游戏条款，请自行判断风险。
