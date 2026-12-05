# 查看指定玩家装等（InspectItemLevel）

在《最终幻想14》“检视”（查看他人装备）界面里，直接显示对方的**平均品级**（装等）。

外观完全照搬“角色”界面装备栏顶部的品级标识：**金色五瓣花图标 + 青色四位数字**（不足四位补零，例如 17 → 0017），数字用游戏原生 Meidinger 20 字体、颜色是从游戏画面上直接取样的 `#45B2AE`（不是截图里看着更亮的 `#35F5EE`），位置也和“角色”界面一样压在预览框上边框的右上角。

## 安装

### 从插件库安装（推荐）

1. 卫月「设置 → 插件仓库」里添加仓库地址：

   ```
   https://raw.githubusercontent.com/Leyndell31/FF14-Dalamud-Plugins/main/repo.json
   ```

2. 打开「插件安装器」→ 搜索「查看指定玩家装等」→ 安装 → 启用。

### 本地开发加载

卫月设置 → 实验性 → 开发插件位置 → 填 `bin\Debug\InspectItemLevel.dll`，然后在插件安装器里启用。
注意：开发版与插件库版的 `InternalName` 相同，**不能同时安装**，装插件库版之前要先清掉开发插件位置。

## 功能

- 打开任意玩家的“检视”窗口时，在角色预览框上边框右上角显示 `✿0764`（和“角色”界面同款同位置）。
- 数值直接读游戏自己算好的 `UIState.Inspect.AverageItemLevel`，不自己算装备，所以和“角色”界面显示的数字一定一致。
- 窗口换目标、关掉、切场景都会自动跟随，不需要重新加载插件。

## 命令

| 命令 | 作用 |
| --- | --- |
| `/inspectil` 或 `/装等` | 打开/关闭设置窗口 |
| `/inspectil dump` | 把检视窗口、读到的装等和节点树写进卫月日志（排查用） |
| `/inspectil on` / `/inspectil off` | 开关显示 |

## 设置

插件安装器里点“配置”按钮，或输入 `/inspectil`：

- 在检视界面显示装等
- 显示五瓣花图标
- 显示窗口描边（调试，用来核对坐标）
- 横向偏移 / 纵向偏移 / 字号（打开检视窗口后一边拖一边看）

默认位置：检视窗口内 `(180, 192)`，字号 21.5（150% UI 缩放下实际约 32px；实测四位数 84px 宽 / 17px 高，游戏原生 84×16；数字右边缘到预览框右边线 5px，与原生一致）。

## 实现要点

- 窗口：原生 addon `CharacterInspect`；`addon->IsVisible && addon->IsReady` 才绘制。
- 数值：`FFXIVClientStructs.FFXIV.Client.Game.UI.UIState.Instance()->Inspect.AverageItemLevel`（`ushort`），格式化为 `D4`。
- 图标：`ITextureProvider.GetFromGame("ui/uld/Character.tex")` + UV 裁出 `(176,136)` 起的 24×24 那块，就是“角色”界面里那个五瓣花贴图；用卫月的共享贴图缓存，不自己创建/销毁 GPU 贴图。
- 字体：`FontAtlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.Meidinger20))`，和“角色”界面品级数字同一款游戏字体，第一次需要显示时才申请句柄。
- 图标与数字间距：数字起点再往左收 2.3 个窗口单位（图标贴图四周自带透明留白），实测与原生一样是 6~7px。
- 绘制：`UiBuilder.Draw` + `ImGui.GetForegroundDrawList()`，用 `addon->X/Y/Scale` 换算坐标，所以会跟随 UI 缩放。
- 只为显示，不读写游戏节点、不发任何请求。

## 开发

- 工程：`InspectItemLevel.csproj`（`Dalamud.CN.NET.Sdk/15.0.0`，API 15，`net10.0-windows`）
- 编译（在仓库根目录执行，产物在 `bin\Debug\`）：
  ```powershell
  .\build.ps1 -Plugin InspectItemLevel
  ```
  也可以直接调 `dotnet build`：
  ```powershell
  dotnet build "查看指定玩家装等/InspectItemLevel/InspectItemLevel.csproj" -c Release
  ```
- 产物：`bin\Debug\InspectItemLevel.dll` + `InspectItemLevel.json`（改代码后卫月会自动重载开发插件）
