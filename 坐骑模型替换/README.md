# 坐骑模型替换

把任意坐骑的模型和上下坐骑音效长期替换到你当前骑乘的坐骑上，不改真实骑乘状态（不改 `MountId`、不发包），可正常飞行、下坐骑和换图。支持窗口内搜索坐骑、持久化保存。

## 安装

在卫月「设置 → 插件仓库」添加本仓库库链后搜索「坐骑模型替换」安装；
或从 [Release](https://github.com/Leyndell31/FF14-Dalamud-Plugins/releases/tag/MountModelSwap) 下载 zip 手动安装。

## 使用

- 输入 `/mtrial` 打开窗口，搜索坐骑名字或 ID，点一下即可替换；
- `/mtrial <ID>` 直接替换，`/mtrial off` 取消，`/mtrial status` 查看状态；
- 目标会保存在插件配置里，插件重载或游戏重启后自动恢复；
- 骑乘状态下点试用会播放目标坐骑的召唤音，取消时播放其下马音；
- 只影响自己的客户端，别人看不到也听不到。

## 源码与构建

源码在 [`MountModelSwap/`](MountModelSwap/)，使用 `Dalamud.CN.NET.Sdk/15.0.0`（卫月 API 15）。
在仓库根目录执行：

```powershell
.\build.ps1 -Plugin MountModelSwap
```

产物 `MountModelSwap\bin\Debug\MountModelSwap.dll` + `.json`，填进卫月「开发插件位置」即可调试。当前版本 1.0.0.0。
