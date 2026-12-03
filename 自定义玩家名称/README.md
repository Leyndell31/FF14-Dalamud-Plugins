# 自定义玩家名称

自定义铭牌、聊天框、目标信息栏等界面里显示的玩家名称、称号和部队简称。

## 安装

在卫月「设置 → 插件仓库」添加本仓库库链后搜索「自定义玩家名称」安装；
或从 [Release](https://github.com/Leyndell31/FF14-Dalamud-Plugins/releases/tag/PlayerNameDIY) 下载 zip 手动安装。

## 源码与构建

源码在 [`PlayerNameDIY/`](PlayerNameDIY/)，使用 `Dalamud.CN.NET.Sdk/15.0.0`（卫月 API 15）。
在仓库根目录执行：

```powershell
.\build.ps1 -Plugin PlayerNameDIY
```

产物 `PlayerNameDIY\bin\Debug\PlayerNameDIY.dll` + `.json`，填进卫月「开发插件位置」即可调试。当前版本 1.0.0.1。

## 第三方代码

部分底层实现（SeString 可见文本重写、原生文本缓冲区、姓名解析索引等）改编自
[FFXIV_BetterFakeName](https://github.com/J1ntttao/FFXIV_BetterFakeName)（MIT），
完整声明见 [THIRD-PARTY-NOTICES.txt](PlayerNameDIY/THIRD-PARTY-NOTICES.txt)。
