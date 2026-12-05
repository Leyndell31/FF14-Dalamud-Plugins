# 远程莫古邮件

在任意地图直接打开莫古邮件窗口，不需要跑到邮差莫古力旁边。

## 安装

在卫月「设置 → 插件仓库」添加本仓库库链后搜索「远程莫古邮件」安装；
或从 [Release](https://github.com/Leyndell31/FF14-Dalamud-Plugins/releases/tag/RemoteMoogleMail) 下载 zip 手动安装。

## 用法

- **服务器信息栏（DTR）**：出现「远程邮件」条目，**左键点击**即可打开莫古邮件窗口。
- **命令**：`/mmail`（别名 `/rmail`）。

窗口已经打开时再点击不会重复创建，只会在日志里记一条「已经是打开状态」。

## 实现说明

走的是游戏自己的界面打开流程，不涉及包发送、不改内存里的角色状态：

1. 邮件列表窗口的 addon 名是 `LetterList`（本客户端不存在 `Letter`）；
2. `RaptureAtkModule.OpenAddon` 的第一个参数是 addon 名字表序号，运行时从
   `RaptureAtkModule.AddonNames` 按名字查，不写死；
3. 该窗口的 setup 会无条件读取传入的 `AtkValues`，传 `null` 会在 setup 阶段空指针崩溃，
   所以按正常打开时的 19 个值重建（字符串占位文本 + 一个 `Bool(true)`），并用非托管内存常驻；
4. 必须把 `AgentLetter` 作为事件接口传给 `OpenAddon`；
5. 打开动作放在 Framework 更新里执行，鼠标/命令回调里只标记请求。

## 源码与构建

源码在 [`RemoteMoogleMail/`](RemoteMoogleMail/)，使用 `Dalamud.CN.NET.Sdk/15.0.0`（卫月 API 15）。
在仓库根目录执行：

```powershell
.\build.ps1 -Plugin RemoteMoogleMail
```

产物 `RemoteMoogleMail\bin\Debug\RemoteMoogleMail.dll` + `.json`，填进卫月「开发插件位置」即可调试。当前版本 1.0.0.1。

> 注意：第 3 条的 `AtkValues` 数量与布局跟随客户端版本。若国服大版本更新后邮件窗口打不开或崩溃，
> 需要用 `IAddonLifecycle` 监听 `LetterList` 的 setup 重新抓一次参数。

## 致谢

功能灵感来自 Omni Toolbox（作者 YouShux）的「虚空莫古邮件」模块，已征得作者同意复刻该功能。

本插件**没有使用 Omni Toolbox 的任何代码**（该项目未开源）。实现完全基于公开接口与游戏运行时行为独立完成：
`Dalamud` API 15、`FFXIVClientStructs` 的 `RaptureAtkModule` / `AgentLetter` / `AtkUnitBase`，
以及用 `IAddonLifecycle` 观察游戏自身打开该窗口时传入的参数。仓库内不含任何反编译或复制自第三方插件的代码。
