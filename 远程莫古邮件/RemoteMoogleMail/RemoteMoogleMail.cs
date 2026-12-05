using Dalamud.Game.Command;
using Dalamud.Game.Gui.Dtr;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System;
using System.Runtime.InteropServices;

namespace RemoteMoogleMail
{
    /// <summary>
    /// 在任意地图直接打开莫古邮件窗口（LetterList），不依赖邮差莫古力。
    /// 入口有两个：服务器信息栏（DTR）上的「远程邮件」条目（左键点击），以及 /mmail 命令。
    ///
    /// 实现要点（均在本机 CN 客户端实测）：
    /// 1. 邮件列表窗口的 addon 名是 "LetterList"；本客户端不存在 "Letter"。
    /// 2. RaptureAtkModule.OpenAddon 的第一个参数是 addon 名字表序号，
    ///    运行时从 RaptureAtkModule.AddonNames 按名字查（本机为 73），不要写死。
    /// 3. 该窗口的 setup 会无条件读取传入的 AtkValues（至少到 index 10），
    ///    传 null 会在 setup 阶段空指针崩溃；正常打开时游戏传 19 个值，
    ///    这里按实测的类型与文本重建。
    /// 4. 必须把 AgentLetter 作为事件接口传入，否则窗口拿不到代理数据。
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

        /// <summary>
        /// 正常打开 LetterList 时游戏传入的 AtkValue 文本。
        /// index 17 是 Bool(true)，其余为字符串；index 15/18 在原版中是特殊字符串类型，
        /// 这里用空串占位即可（只是界面提示文本，不影响邮件数据）。
        /// </summary>
        private static readonly string[] MailValueStrings =
        {
            "…",
            "查看好友邮件发送记录",
            "仅显示未读邮件或含有未领取道具、金币的邮件",
            "未领取道具数（不包含金币）。",
            "当前分类的邮件已达到上限。",
            "当前分类的邮箱已被填满80%。",
            "当前分类邮件的未领取道具数已满。",
            "正在处理中。",
            "当前分类暂无邮件。",
            "当前没有未读邮件或含有未领取道具、金币的邮件。",
            "好友邮件",
            "特典与商城道具邮件",
            "游戏管理员邮件",
            "20/0",
            "100/0",
            string.Empty,
            "10/0",
            string.Empty,
            string.Empty,
        };

        private readonly ICommandManager _commands;
        private readonly IFramework _framework;
        private readonly IClientState _clientState;
        private readonly IGameGui _gameGui;
        private readonly IPluginLog _log;
        private readonly IDtrBarEntry _dtrEntry;

        private IntPtr _valueBuffer;
        private bool _openRequested;
        private int _pollLeft;
        private long _nextPollAt;
        private bool _lastVisible;
        private bool _lastReady;

        public RemoteMoogleMail(
            ICommandManager commands,
            IFramework framework,
            IClientState clientState,
            IGameGui gameGui,
            IDtrBar dtrBar,
            IPluginLog log)
        {
            _commands = commands;
            _framework = framework;
            _clientState = clientState;
            _gameGui = gameGui;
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
                    OpenMailAddon();
                    return;
                }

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
                }
                else if (_pollLeft == 0)
                {
                    _log.Warning(
                        visible
                            ? $"{LogPrefix} 邮件窗口已出现但未就绪。"
                            : $"{LogPrefix} 未能打开邮件窗口，可能被当前游戏状态阻止。");
                }
            }
            catch (Exception ex)
            {
                _pollLeft = 0;
                _log.Error($"{LogPrefix} 更新时异常: {ex}");
            }
        }

        private unsafe void OpenMailAddon()
        {
            var rapture = RaptureAtkModule.Instance();
            if (rapture == null)
            {
                _log.Warning($"{LogPrefix} 取不到 RaptureAtkModule。");
                return;
            }

            var agent = AgentLetter.Instance();
            if (agent == null)
            {
                _log.Warning($"{LogPrefix} 取不到 AgentLetter。");
                return;
            }

            var addonNameId = FindAddonNameId(rapture, MailAddonName);
            if (addonNameId == uint.MaxValue)
            {
                _log.Warning($"{LogPrefix} 在 addon 名单里找不到 {MailAddonName}。");
                return;
            }

            var values = BuildMailValues();
            rapture->OpenAddon(
                addonNameId,
                (uint)MailValueStrings.Length,
                values,
                (AtkModuleInterface.AtkEventInterface*)agent,
                0,
                0,
                0);

            _pollLeft = PollCount;
            _nextPollAt = Environment.TickCount64 + PollIntervalMs;
            _lastVisible = false;
            _lastReady = false;
            _log.Info($"{LogPrefix} 已请求打开莫古邮件窗口。");
        }

        /// <summary>
        /// 构造 AtkValue 数组并常驻非托管内存：窗口 setup 和后续刷新都可能持有这些指针，
        /// 因此不在打开后释放（每次进程只分配一次）。
        /// </summary>
        private unsafe AtkValue* BuildMailValues()
        {
            if (_valueBuffer != IntPtr.Zero)
            {
                return (AtkValue*)_valueBuffer;
            }

            _valueBuffer = Marshal.AllocHGlobal(MailValueStrings.Length * sizeof(AtkValue));
            var values = (AtkValue*)_valueBuffer;

            for (var i = 0; i < MailValueStrings.Length; i++)
            {
                if (i == 17)
                {
                    values[i].Type = AtkValueType.Bool;
                    values[i].Bool = true;
                    continue;
                }

                values[i].Type = AtkValueType.String;
                values[i].Pointer = (void*)Marshal.StringToCoTaskMemUTF8(MailValueStrings[i]);
            }

            return values;
        }

        private unsafe uint FindAddonNameId(RaptureAtkModule* rapture, string addonName)
        {
            var names = rapture->AddonNames;
            for (var i = 0; i < names.Count; i++)
            {
                if (string.Equals(names[i].ToString(), addonName, StringComparison.Ordinal))
                {
                    return (uint)i;
                }
            }

            return uint.MaxValue;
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
            _log.Info($"{LogPrefix} 已卸载");
        }
    }
}
