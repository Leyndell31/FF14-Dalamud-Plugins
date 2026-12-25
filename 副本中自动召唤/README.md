# 副本中自动召唤

在副本里不处于战斗状态时自动召唤宝石兽 / 小仙女，死亡后复活、或在副本内下线再上线后也会自动补召唤。

## 安装

在卫月「设置 → 插件仓库」添加本仓库库链后搜索「副本中自动召唤」安装；
或从 [Release](https://github.com/Leyndell31/FF14-Dalamud-Plugins/releases/tag/AutoSummonPet) 下载 zip 手动安装。

## 源码与构建

源码在 [`AutoSummonPet/`](AutoSummonPet/)，使用 `Dalamud.CN.NET.Sdk/15.0.0`（卫月 API 15）。
在仓库根目录执行：

```powershell
.\build.ps1 -Plugin AutoSummonPet
```

产物 `AutoSummonPet\bin\Debug\AutoSummonPet.dll` + `.json`，填进卫月「开发插件位置」即可调试。当前版本 1.0.1.2。
