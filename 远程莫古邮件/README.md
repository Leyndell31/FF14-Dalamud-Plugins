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

走的是游戏自己的界面流程，不直接构造或发送网络包，不改角色数据：

1. 通过 `InfoProxyLetter.RequestData()` 让游戏去取邮件列表，而不是只把窗口打开；
2. 用卫月的 `HookFromAddress` 观察 `InfoProxyLetter` 的 `EndRequest` 虚函数，只转发原处理函数并记录响应次数，不改动回包内容；
3. 等本次请求的回包处理完成后，再调用 `AgentLetter.Show()` 打开窗口；
4. 请求前会核对已登录、角色已加载、窗口未打开；等待回包超过 10 秒则放弃本次打开；
5. 打开动作放在 Framework 更新里执行，命令和鼠标回调里只记录请求。

## 源码与构建

源码在 [`RemoteMoogleMail/`](RemoteMoogleMail/)，使用 `Dalamud.CN.NET.Sdk/15.0.0`（卫月 API 15）。
在仓库根目录执行：

```powershell
.\build.ps1 -Plugin RemoteMoogleMail
```

产物 `RemoteMoogleMail\bin\Debug\RemoteMoogleMail.dll` + `.json`，填进卫月「开发插件位置」即可调试。当前版本 1.0.0.2。

> 说明：邮件相关结构与虚函数定义来自 `FFXIVClientStructs`；若游戏大版本更新后无法打开，需要更新依赖并重新核对。

## 致谢

功能灵感来自 Omni Toolbox（作者 YouShux）的「虚空莫古邮件」模块，已征得作者同意复刻该功能。

本插件使用 `Dalamud` API 15、`FFXIVClientStructs` 的公开类型与接口（`InfoProxyLetter`、`AgentLetter`、`AtkUnitBase` 等）实现。排查 1.0.0.1 空列表问题时，查看了本机安装的 Omni Toolbox 模块的中间语言，用来确认它调用游戏接口的顺序（先请求邮件列表、等回包、再打开窗口）。本仓库不包含 Omni Toolbox 的任何代码或二进制文件。
