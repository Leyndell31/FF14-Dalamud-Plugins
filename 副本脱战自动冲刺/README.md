# 副本脱战自动冲刺

在副本里脱离战斗后自动开启疾跑，省一次按键。

## 安装

在卫月「设置 → 插件仓库」添加本仓库库链后搜索「副本脱战自动冲刺」安装；
或从 [Release](https://github.com/Leyndell31/FF14-Dalamud-Plugins/releases/tag/AutoSprint) 下载 zip 手动安装。

## 源码与构建

源码在 [`AutoSprint/`](AutoSprint/)，使用 `Dalamud.CN.NET.Sdk/15.0.0`（卫月 API 15）。
在仓库根目录执行：

```powershell
.\build.ps1 -Plugin AutoSprint
```

产物 `AutoSprint\bin\Debug\AutoSprint.dll` + `.json`，填进卫月「开发插件位置」即可调试。当前版本 1.0.0.1。
