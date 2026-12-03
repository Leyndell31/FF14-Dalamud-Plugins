# 读条滑步提示

在咏唱条上标出滑步点：剩余 0.5 秒时方框由红变绿，位置随本次咏唱总时长动态变化。

## 安装

在卫月「设置 → 插件仓库」添加本仓库库链后搜索「读条滑步提示」安装；
或从 [Release](https://github.com/Leyndell31/FF14-Dalamud-Plugins/releases/tag/CastSlideHUD) 下载 zip 手动安装。

## 功能说明

- 读取当前咏唱的真实总时长与已读时长，滑步点固定为结束前 0.5 秒，而不是固定百分比。
- 只在 `_CastBar` 咏唱条上画方框，不拦截游戏输入。
- 配置窗口可调滑步剩余时间、方框宽度 / 高度比例 / 透明度 / 圆角 / 边框粗细，修改自动保存。

## 源码与构建

源码在 [`CastSlideHUD/`](CastSlideHUD/)，使用 `Dalamud.CN.NET.Sdk/15.0.0`（卫月 API 15）。
在仓库根目录执行：

```powershell
.\build.ps1 -Plugin CastSlideHUD
```

产物 `CastSlideHUD\bin\Debug\CastSlideHUD.dll` + `.json`，填进卫月「开发插件位置」即可调试。当前版本 1.0.0.1。
