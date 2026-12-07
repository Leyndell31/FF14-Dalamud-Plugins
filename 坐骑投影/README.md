# 坐骑投影

把任意坐骑的模型、上下坐骑音效、骑乘姿势和 BGM 投影到你当前骑乘的坐骑上。投影只影响本地显示，别人看不到也听不到。

> 注意：投影期间插件会在本地把你的坐骑 `MountId` 指向目标坐骑（仅客户端，不上报服务器），以获得正确的模型、姿势、音效和 BGM。是否使用请自行权衡。

## 安装

在卫月「设置 → 插件仓库」添加本仓库库链后搜索「坐骑投影」安装；
或从 [Release](https://github.com/Leyndell31/FF14-Dalamud-Plugins/releases/tag/MountModelSwap) 下载 zip 手动安装。

## 使用

- 输入 `/mtrial` 打开窗口，搜索坐骑名字或 ID，点一下即可投影；
- `/mtrial <ID>` 直接投影，`/mtrial off` 解除投影，`/mtrial status` 查看状态；
- 选择的目标会保存在插件配置里，插件重载或游戏重启后自动恢复；
- 投影后上坐骑自动套用，换图、进副本会自动重新投影；
- 解除投影立即恢复真实坐骑。

## 源码与构建

源码在 [`MountModelSwap/`](MountModelSwap/)，使用 `Dalamud.CN.NET.Sdk/15.0.0`（卫月 API 15）。
在仓库根目录执行：

```powershell
.\build.ps1 -Plugin MountModelSwap
```

产物 `MountModelSwap\bin\Debug\MountModelSwap.dll` + `.json`，填进卫月「开发插件位置」即可调试。当前版本 1.0.0.1。
