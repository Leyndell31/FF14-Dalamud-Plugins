# 强调显示自身Buff

让「状态效果：强化状态」里自己给出的 Buff 排在最前，并把图标放大 50%，方便看清自己身上挂着的增益。

多变迷宫（如「商客奇谭」）里可以携带多变技能，这些「设置多变XX」状态会常驻 Buff 栏并占据前排位置。
插件默认把它们当作非自身 Buff 处理（不放大、排到自身 Buff 之后），可在设置里用「忽略多变技能状态」开关关闭该行为。

设置里还有一个「自身Buff按剩余时间升序（快到期在前）」开关，默认关闭（保持游戏原生优先级顺序）。
开启后只在出现新的自身 Buff、或已有 Buff 续时（剩余时间变长，例如战场风暴 30→60 秒）时重排一次：
无倒计时的状态（如守护）排在最后，非自身 Buff 始终排在后面且顺序不变，倒计时自然递减不会触发重排。

## 安装

在卫月「设置 → 插件仓库」添加本仓库库链后搜索「强调显示自身Buff」安装；
或从 [Release](https://github.com/Leyndell31/FF14-Dalamud-Plugins/releases/tag/FocusOnYourBuffs) 下载 zip 手动安装。

## 源码与构建

源码在 [`FocusOnYourBuffs/`](FocusOnYourBuffs/)，使用 `Dalamud.CN.NET.Sdk/15.0.0`（卫月 API 15）。
在仓库根目录执行：

```powershell
.\build.ps1 -Plugin FocusOnYourBuffs
```

产物 `FocusOnYourBuffs\bin\Debug\FocusOnYourBuffs.dll` + `.json`，填进卫月「开发插件位置」即可调试。当前版本 1.0.0.4。
