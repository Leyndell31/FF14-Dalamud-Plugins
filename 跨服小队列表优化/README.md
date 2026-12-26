# 跨服小队列表优化

让跨服小队列表像本地小队列表一样可点击：左键选中队员，右键打开队员菜单。

## 安装

在卫月「设置 → 插件仓库」添加本仓库库链后搜索「跨服小队列表优化」安装；
或从 [Release](https://github.com/Leyndell31/FF14-Dalamud-Plugins/releases/tag/PartyListOptimization) 下载 zip 手动安装。

## 实现说明

跨服队员不在游戏原生的可点击行里，插件用 ImGui 不可见窗口盖住队员行来接管点击。
光标位置若被上层的游戏原生窗口接管，插件会让这次点击正常落到那个窗口；原生窗口只遮住一行的一部分时，
露出的队友行仍可交互。选中走 `ITargetManager` 并观察若干帧确认没有被游戏清掉；右键菜单通过把队员数据写进空闲槽位后调用
`AgentHUD.OpenContextMenuFromPartyAddon` 实现。细节见 `Core/PartyListInteraction.cs` 里的注释。

## 源码与构建

源码在 [`PartyListOptimization/`](PartyListOptimization/)，使用 `Dalamud.CN.NET.Sdk/15.0.0`（卫月 API 15）。
在仓库根目录执行：

```powershell
.\build.ps1 -Plugin PartyListOptimization
```

产物 `PartyListOptimization\bin\Debug\PartyListOptimization.dll` + `.json`，填进卫月「开发插件位置」即可调试。当前版本 1.0.0.3。
