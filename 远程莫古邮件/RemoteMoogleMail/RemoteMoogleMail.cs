using Dalamud.Game.Command;
using Dalamud.Game.Gui.Dtr;
using Dalamud.Hooking;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System;

namespace RemoteMoogleMail
{
    /// <summary>
    /// 在任意地图直接打开莫古邮件窗口（LetterList），不依赖邮差莫古力。
    /// 入口有两个：服务器信息栏（DTR）上的「远程邮件」条目（左键点击），以及 /mmail 命令。
    ///
    /// 实现要点（本机 CN 客户端实测）：
    /// 1. 只调用 OpenAddon 创建 LetterList 时，客户端本地还没有邮件列表数据，
    ///    窗口能打开但会显示「当前分类暂无邮件」。
    /// 2. 必须像游戏自己开邮箱那样，先调用 InfoProxyLetter.Instance()->RequestData()
    ///    向服务器请求邮件列表；等客户端处理完回包（虚函数 EndRequest 被调用）后，
    ///    再调用 AgentLetter.Instance()->Show()，窗口就会带着刚取回的邮件数据打开。
    /// 3. EndRequest 是 InfoProxyLetter 虚函数表里的一项，这里用卫月的 HookFromAddress
    ///    只做转发与原样调用，并记录响应次数，用来判断本次请求是否已经完成。
    /// 4. 打开动作全部放在 Framework 更新里执行，不在命令/鼠标回调中直接调用原生接口。
    /// </summary>
    public sealed class RemoteMoogleMail : IDalamudPlugin
    {
        public string Name => "远程莫古邮件";

        private const string Command = "/mmail";
        private const string AliasCommand = "/rmail";
        private const string LogPrefix = "[RemoteMoogleMail]";
        private const string MailAddonName = "LetterList";
        private const string DtrTitle = "远程邮件";
        private const int PollIntervalMs = 250;
        private const int PollCount = 12;
        private const int ResponseTimeoutMs = 10000;

        private readonly ICommandManager _commands;
        private readonly IFramework _framework;
        private readonly IClientState _clientState;
        private readonly IPlayerState _playerState;
        private readonly IGameGui _gameGui;
        private readonly IGameInteropProvider _gameInterop;
        private readonly IPluginLog _log;
        private readonly IDtrBarEntry _dtrEntry;

        private Hook<InfoProxyLetter.Delegates.EndRequest>? _endRequestHook;
        private int _responseVersion;
        private bool _openRequested;
        private bool _waitingForResponse;
        private int _requestVersion;
        private ulong _requestContentId;
        private uint _requestTerritory;
        private long _requestDeadline;
        private int _pollLeft;
        private long _nextPollAt;
        private bool _lastVisible;
        private bool _lastReady;

        public RemoteMoogleMail(
            ICommandManager commands,
            IFramework framework,
            IClientState clientState,
            IPlayerState playerState,
            IGameGui gameGui,
            IGameInteropProvider gameInterop,
            IDtrBar dtrBar,
            IPluginLog log)
        {
            _commands = commands;
            _framework = framework;
            _clientState = clientState;
            _playerState = playerState;
            _gameGui = gameGui;
            _gameInterop = gameInterop;
            _log = log;

            _commands.AddHandler(Command, new CommandInfo(OnCommand)
            {
                HelpMessage = "在任意地点打开莫古邮件窗口。",
                ShowInHelp = true,
            });

            _commands.AddHandler(AliasCommand, new CommandInfo(OnCommand)
            {
                HelpMessage = "同 /mmail。",
                ShowInHelp = false,
            });

            _dtrEntry = dtrBar.Get(DtrTitle, DtrTitle);
            _dtrEntry.Tooltip = "左键：打开莫古邮件";
            _dtrEntry.OnClick = OnDtrClick;
            _dtrEntry.Shown = true;

            _framework.Update += OnFrameworkUpdate;
            _log.Info($"{LogPrefix} 已加载（DTR「{DtrTitle}」+ 命令 {Command}）");
        }

        private void OnCommand(string command, string arguments)
        {
            RequestOpen();
        }

        private void OnDtrClick(DtrInteractionEvent evt)
        {
            if (evt.ClickType != MouseClickType.Left)
            {
                return;
            }

            RequestOpen();
        }

        private unsafe void RequestOpen()
        {
            try
            {
                if (!_clientState.IsLoggedIn)
                {
                    _log.Warning($"{LogPrefix} 尚未登录角色，无法打开邮件窗口。");
                    return;
                }

                if (IsMailAddonVisible())
                {
                    _log.Info($"{LogPrefix} 邮件窗口已经是打开状态。");
                    return;
                }

                _openRequested = true;
            }
            catch (Exception ex)
            {
                _openRequested = false;
                _log.Error($"{LogPrefix} 处理打开请求时异常: {ex}");
            }
        }

        /// <summary>
        /// 打开动作放在 Framework 更新里执行，避免在命令/鼠标事件处理过程中直接创建窗口。
        /// </summary>
        private unsafe void OnFrameworkUpdate(IFramework framework)
        {
            try
            {
                if (_openRequested)
                {
                    _openRequested = false;
                    BeginOpenMail();
                    return;
                }

                if (_waitingForResponse)
                {
                    PollMailResponse();
                    return;
                }

                PollAddonState();
            }
            catch (Exception ex)
            {
                _waitingForResponse = false;
                _pollLeft = 0;
                _log.Error($"{LogPrefix} 更新时异常: {ex}");
            }
        }

        /// <summary>
        /// 第一步：先向游戏请求邮件列表数据。等 EndRequest 回调确认数据已到达后，
        /// 下一帧再由 PollMailResponse 调 AgentLetter.Show()。
        /// </summary>
        private unsafe void BeginOpenMail()
        {
            if (!_clientState.IsLoggedIn || !_playerState.IsLoaded)
            {
                _log.Warning($"{LogPrefix} 角色尚未加载完成，无法打开邮件窗口。");
                return;
            }

            if (_waitingForResponse)
            {
                _log.Info($"{LogPrefix} 正在等待邮件列表数据返回，请稍候。");
                return;
            }

            if (IsMailAddonVisible())
            {
                _log.Info($"{LogPrefix} 邮件窗口已经是打开状态。");
                return;
            }

            var agent = AgentLetter.Instance();
            if (agent == null)
            {
                _log.Warning($"{LogPrefix} 取不到 AgentLetter。");
                return;
            }

            var proxy = InfoProxyLetter.Instance();
            if (proxy == null)
            {
                _log.Warning($"{LogPrefix} 取不到 InfoProxyLetter。");
                return;
            }

            if (agent->IsAgentActive())
            {
                _log.Info($"{LogPrefix} 邮件窗口已经是打开状态。");
                return;
            }

            if (!TryEnsureEndRequestHook(proxy))
            {
                return;
            }

            var cachedBefore = proxy->EntryCount;
            _requestVersion = _responseVersion;
            _requestContentId = _playerState.ContentId;
            _requestTerritory = _clientState.TerritoryType;

            if (!proxy->RequestData())
            {
                _log.Warning($"{LogPrefix} 游戏未接受邮件列表请求（RequestData 返回 false）。");
                return;
            }

            _waitingForResponse = true;
            _requestDeadline = Environment.TickCount64 + ResponseTimeoutMs;
            _log.Info($"{LogPrefix} 已向游戏请求邮件列表数据（请求前本地缓存 {cachedBefore} 封），等待服务器回包…");
        }

        /// <summary>
        /// EndRequest 是 InfoProxyLetter 的虚函数。只安装一次；插件卸载时统一释放。
        /// </summary>
        private unsafe bool TryEnsureEndRequestHook(InfoProxyLetter* proxy)
        {
            if (_endRequestHook != null && !_endRequestHook.IsDisposed)
            {
                return true;
            }

            if (proxy->VirtualTable == null || proxy->VirtualTable->EndRequest == null)
            {
                _log.Warning($"{LogPrefix} InfoProxyLetter 的 EndRequest 虚函数不可用，无法等待邮件数据。");
                return false;
            }

            try
            {
                var address = (nint)proxy->VirtualTable->EndRequest;
                _endRequestHook = _gameInterop.HookFromAddress<InfoProxyLetter.Delegates.EndRequest>(
                    address,
                    OnEndRequest);
                _endRequestHook.Enable();
                _log.Debug($"{LogPrefix} 已安装 InfoProxyLetter.EndRequest 钩子，地址=0x{address:X}。");
                return true;
            }
            catch (Exception ex)
            {
                _endRequestHook?.Dispose();
                _endRequestHook = null;
                _log.Error($"{LogPrefix} 安装 EndRequest 钩子失败: {ex}");
                return false;
            }
        }

        /// <summary>
        /// 只做转发与原样调用；响应计数用于确认本次 RequestData 的邮件列表回包已处理完。
        /// 不改动回包内容，也不吞掉游戏自己的处理函数。
        /// </summary>
        private unsafe void OnEndRequest(InfoProxyLetter* proxy)
        {
            try
            {
                var hook = _endRequestHook;
                if (hook != null)
                {
                    hook.Original(proxy);
                }

                if (proxy == InfoProxyLetter.Instance())
                {
                    _responseVersion++;
                    _log.Debug($"{LogPrefix} 收到 InfoProxyLetter.EndRequest，responseVersion={_responseVersion}。");
                }
            }
            catch (Exception ex)
            {
                _log.Error($"{LogPrefix} EndRequest 钩子异常: {ex}");
            }
        }

        /// <summary>
        /// 第二步：等待本次请求的回包处理完，然后让游戏自己的 AgentLetter 打开窗口。
        /// </summary>
        private unsafe void PollMailResponse()
        {
            if (!_clientState.IsLoggedIn || !_playerState.IsLoaded)
            {
                CancelWait("角色已登出或尚未加载完成，放弃本次打开。");
                return;
            }

            if (_playerState.ContentId != _requestContentId || _clientState.TerritoryType != _requestTerritory)
            {
                CancelWait("角色或地区发生变化，放弃本次打开。");
                return;
            }

            if (_responseVersion != _requestVersion)
            {
                _waitingForResponse = false;

                var agent = AgentLetter.Instance();
                if (agent == null)
                {
                    _log.Warning($"{LogPrefix} 邮件列表数据已返回，但取不到 AgentLetter。");
                    return;
                }

                _pollLeft = PollCount;
                _nextPollAt = Environment.TickCount64 + PollIntervalMs;
                _lastVisible = false;
                _lastReady = false;

                var proxy = InfoProxyLetter.Instance();
                var cachedAfter = proxy == null ? 0u : proxy->EntryCount;
                agent->Show();
                _log.Info($"{LogPrefix} 邮件列表数据已返回（本地缓存 {cachedAfter} 封），已调用 AgentLetter.Show() 打开窗口。");
                return;
            }

            if (Environment.TickCount64 >= _requestDeadline)
            {
                CancelWait($"等待邮件列表数据超时（{ResponseTimeoutMs / 1000} 秒）。");
            }
        }

        private void CancelWait(string reason)
        {
            _waitingForResponse = false;
            _log.Warning($"{LogPrefix} {reason}");
        }

        private unsafe void PollAddonState()
        {
            if (_pollLeft <= 0 || Environment.TickCount64 < _nextPollAt)
            {
                return;
            }

            _pollLeft--;
            _nextPollAt = Environment.TickCount64 + PollIntervalMs;

            var (visible, ready) = GetMailAddonState();
            if (visible != _lastVisible || ready != _lastReady)
            {
                _lastVisible = visible;
                _lastReady = ready;
                _log.Debug($"{LogPrefix} {MailAddonName}: visible={visible} ready={ready}");
            }

            if (visible && ready)
            {
                _pollLeft = 0;
                _log.Info($"{LogPrefix} 邮件窗口已打开并就绪。");
            }
            else if (_pollLeft == 0)
            {
                _log.Warning(
                    visible
                        ? $"{LogPrefix} 邮件窗口已出现但未就绪。"
                        : $"{LogPrefix} 未能打开邮件窗口，可能被当前游戏状态阻止。");
            }
        }

        private unsafe (bool Visible, bool Ready) GetMailAddonState()
        {
            var addon = _gameGui.GetAddonByName<AtkUnitBase>(MailAddonName, 1);
            return addon == null ? (false, false) : (addon->IsVisible, addon->IsReady);
        }

        private unsafe bool IsMailAddonVisible()
        {
            var addon = _gameGui.GetAddonByName<AtkUnitBase>(MailAddonName, 1);
            return addon != null && addon->IsVisible;
        }

        public void Dispose()
        {
            _framework.Update -= OnFrameworkUpdate;
            _commands.RemoveHandler(Command);
            _commands.RemoveHandler(AliasCommand);
            _dtrEntry.Remove();

            try
            {
                if (_endRequestHook != null)
                {
                    if (!_endRequestHook.IsDisposed)
                    {
                        _endRequestHook.Disable();
                        _endRequestHook.Dispose();
                    }

                    _endRequestHook = null;
                }
            }
            catch (Exception ex)
            {
                _log.Error($"{LogPrefix} 释放 EndRequest 钩子时异常: {ex}");
            }

            _log.Info($"{LogPrefix} 已卸载");
        }
    }
}
