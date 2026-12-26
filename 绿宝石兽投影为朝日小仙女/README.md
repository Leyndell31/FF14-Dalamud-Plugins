# 绿宝石兽投影为朝日小仙女

把召唤师**自己的绿宝石兽**投影为学者的朝日小仙女（Eos），包括模型、动画、随身光效、悬浮高度、头顶铭牌，以及完整的登场与退场效果。只在本机显示，不改变技能、伤害或服务器数据。

这是卫月插件，**不是需要手动导入的 Penumbra 模组文件**：Eos 模组已经内嵌在插件里。启用插件后如果检测到 Penumbra，会自动把内置模组交给 Penumbra 并按需控制；如果没有 Penumbra，会提示需要它并保持空闲。

## 效果

- 只有**自己的、当前为绿宝石兽**（ModelChara 409）的宠物显示为 Eos；黄 / 红 / 普通宝石兽、路人宝石兽和学者原生 Eos 不受影响。
- 外观与动作：Eos 模型、骨架、共用材质、随身 VFX、待机 / 移动骨骼动画。
- 悬浮高度与原版 Eos 一致：由统一的渲染根偏移控制，模型与独立登场光效一起抬高；自己的宠物铭牌及头顶选中标记也会同步抬高。
- 登场特效与音效、退场动作 / 特效 / 声音完整；连续重新召唤时旧 Eos 的退场与新 Eos 的登场同时正确播放。

## 前置

- XIVLauncherCN 的卫月（Dalamud），API 等级 **15**。
- **Penumbra 已安装并启用**。插件启动时会通过 Penumbra 官方接口检查；没有它时插件不会崩溃，也不会修改游戏，只会每次启动时红字提示需要 Penumbra。

## 安装

在卫月「设置 → 插件仓库」添加本仓库的库链：

```
https://raw.githubusercontent.com/Leyndell31/FF14-Dalamud-Plugins/refs/heads/main/repo.json
```

搜索并安装 **绿宝石兽投影为朝日小仙女**（内部名 `EosPetHelper`）。也可以从 [Release](https://github.com/Leyndell31/FF14-Dalamud-Plugins/releases/tag/EosPetHelper) 下载 `EosPetHelper.zip` 手动安装。当前版本 **2.0.0.8**。

安装并启用后正常开游戏即可，不需要在 Penumbra 里手动导入或启用任何模组。召唤师在游戏内把下一次召唤的宝石兽外貌选为「绿宝石兽」，然后召唤。

## 启动时发生什么

1. 插件在标题画面加载后检查 Penumbra。
2. 有 Penumbra：自动取出 DLL 内嵌的 Eos 模组，释放到 Penumbra 的模组目录并登记；随后只在自己的绿宝石兽出现时临时应用，并抬高铭牌。
3. 没有 Penumbra：约等待 2.5 秒后出现红色通知，内容为需要安装并启用 Penumbra 才能正常工作；插件保持空闲并继续等待，不修改游戏。

### 提示规则

- **绿色成功通知**只在首次安装、内置模组版本升级或插件更新后的第一次启动出现一次；之后启动静默，只写卫月日志 `[EosPetHelper]`。
- **红色“需要 Penumbra”通知**在没有 Penumbra 时每次启动都会提示。
- 检测到 Penumbra 但初始化失败时也会红色提示，并要求查看卫月日志。

## 说明

- 内部名：`EosPetHelper`；显示名：绿宝石兽投影为朝日小仙女；作者：AkhMorn。
- 插件 DLL 内嵌完整模组，源码工程在 [`EosPetHelper/`](EosPetHelper/)，使用 `Dalamud.CN.NET.Sdk/15.0.0`。
- 自动释放的模组会出现在 Penumbra 中并由插件控制，请让它在 Default 集合保持禁用；不要在 Penumbra 里手动全局启用它。禁用本插件即停止全部效果，游戏恢复原版。
- 仅本机视觉投影，其他玩家看不到。
- 第三方运行库与许可提示见 [`EosPetHelper/THIRD-PARTY-NOTICES.txt`](EosPetHelper/THIRD-PARTY-NOTICES.txt)。本项目源码采用仓库根目录的 MIT 许可；第三方程序集保留各自许可，不适用 MIT。

## 源码与构建

需要 .NET 10 SDK、Visual Studio 2026（或 dotnet CLI）和本机已开启开发模式的 XIVLauncherCN。工程已包含编译与运行所需的第三方引用。

在仓库根目录执行：

```powershell
.\build.ps1 -Plugin EosPetHelper -Configuration Release
```

产物位于 `EosPetHelper\bin\Release\EosPetHelper\latest.zip`（含 DLL、清单、deps 和全部运行依赖）。Debug 输出是 `EosPetHelper\bin\Debug\EosPetHelper.dll` + `.json`。

## 结语

这只是外观替换，使用第三方插件或修改客户端显示的风险请自行判断。本仓库与 Square Enix 无关。
