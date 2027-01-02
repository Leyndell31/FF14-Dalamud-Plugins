using Dalamud.Game.Command;
using Dalamud.Hooking;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using System.Runtime.InteropServices;
using System.Text;

namespace BlackMageButtonOptimizer
{
    public sealed unsafe class BlackMageButtonOptimizer : IDalamudPlugin
    {
        private const string LogTag = "BlackMageButtonOptimizer";
        private const string CommandName = "/blmbtn";

        public string Name => "黑魔技能按键优化";

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate byte UseActionDelegate(
            nint manager,
            int actionType,
            uint actionId,
            ulong targetId,
            uint extraParam,
            int mode,
            uint comboRouteId,
            nint outOptAreaTargeted);

        private readonly ICommandManager _commandManager;
        private readonly IObjectTable _objects;
        private readonly IClientState _clientState;
        private readonly IGameInteropProvider _interop;
        private readonly IChatGui _chatGui;
        private readonly IPluginLog _pluginLog;
        private readonly IDalamudPluginInterface _pluginInterface;
        private readonly Configuration _config;
        private readonly ConfigWindow _configWindow;
        private readonly WindowSystem _windowSystem = new("BlackMageButtonOptimizer");

        private Hook<ActionManager.Delegates.GetAdjustedActionId>? _getAdjustedHook;
        private Hook<UseActionDelegate>? _useActionHook;
        private long _lastErrorLogTick;

        public BlackMageButtonOptimizer(
            ICommandManager commandManager,
            IObjectTable objects,
            IClientState clientState,
            IGameInteropProvider interop,
            IChatGui chatGui,
            IPluginLog pluginLog,
            IDalamudPluginInterface pluginInterface)
        {
            _commandManager = commandManager;
            _objects = objects;
            _clientState = clientState;
            _interop = interop;
            _chatGui = chatGui;
            _pluginLog = pluginLog;
            _pluginInterface = pluginInterface;

            _config = _pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
            _config.Initialize(_pluginInterface);

            _configWindow = new ConfigWindow(_config);
            _windowSystem.AddWindow(_configWindow);

            _pluginInterface.UiBuilder.Draw += OnDraw;
            _pluginInterface.UiBuilder.OpenConfigUi += OpenConfigUi;

            _commandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
            {
                HelpMessage = "打开设置。/blmbtn on 或 off 切换总开关；/blmbtn status 查看状态；/blmbtn dump 输出状态；/blmbtn debug 切换动作日志。",
            });

            EnsureAdjustedHook();
            EnsureUseActionHook();
            _pluginLog.Info($"[{LogTag}] 已加载；全部规则默认开启，使用 /blmbtn 配置。");
        }

        public void Dispose()
        {
            _pluginInterface.UiBuilder.Draw -= OnDraw;
            _pluginInterface.UiBuilder.OpenConfigUi -= OpenConfigUi;
            _commandManager.RemoveHandler(CommandName);
            _windowSystem.RemoveAllWindows();

            if (_getAdjustedHook is not null)
            {
                _getAdjustedHook.Disable();
                _getAdjustedHook.Dispose();
                _getAdjustedHook = null;
            }

            if (_useActionHook is not null)
            {
                _useActionHook.Disable();
                _useActionHook.Dispose();
                _useActionHook = null;
            }

            _pluginLog.Info($"[{LogTag}] 已卸载。");
        }

        private void OnDraw() => _windowSystem.Draw();

        private void OpenConfigUi() => _configWindow.IsOpen = true;

        private void OnCommand(string command, string arguments)
        {
            try
            {
                string arg = (arguments ?? string.Empty).Trim().ToLowerInvariant();
                switch (arg)
                {
                    case "":
                        _configWindow.IsOpen = true;
                        break;
                    case "on":
                        _config.Enabled = true;
                        _config.Save();
                        _chatGui.Print($"[{Name}] 总开关已开启。");
                        break;
                    case "off":
                        _config.Enabled = false;
                        _config.Save();
                        _chatGui.Print($"[{Name}] 总开关已关闭，炽炎恢复原生行为；绝望始终不替换。");
                        break;
                    case "status":
                        _chatGui.Print(
                            $"[{Name}] 总开关={(_config.Enabled ? "开" : "关")}；" +
                            $"低魔力改悖论={(_config.LowManaParadox ? "开" : "关")}；" +
                            $"5星极魂停止替换={(_config.FiveSoulProtection ? "开" : "关")}；" +
                            $"冰与低档火改爆炎={(_config.LowElementToFireIII ? "开" : "关")}；" +
                            $"星极火低魔力改绝望={(_config.LowManaDespair ? "开" : "关")}。");
                        break;
                    case "dump":
                        DumpState();
                        break;
                    case "debug":
                        _config.DebugLog = !_config.DebugLog;
                        _config.Save();
                        _chatGui.Print($"[{Name}] 动作诊断日志已{(_config.DebugLog ? "开启" : "关闭")}。");
                        break;
                    default:
                        _chatGui.PrintError($"[{Name}] 未知参数。可用：/blmbtn、/blmbtn on、/blmbtn off、/blmbtn status、/blmbtn dump、/blmbtn debug。");
                        break;
                }
            }
            catch (Exception ex)
            {
                _pluginLog.Error($"[{LogTag}] 命令处理异常: {ex}");
                _chatGui.PrintError($"[{Name}] 命令处理异常，详见日志。");
            }
        }

        private void EnsureAdjustedHook()
        {
            try
            {
                nint address = ActionManager.Addresses.GetAdjustedActionId.Value;
                if (address == IntPtr.Zero)
                {
                    _pluginLog.Error($"[{LogTag}] GetAdjustedActionId 地址为空，按键替换未安装。");
                }
                else
                {
                    _getAdjustedHook = _interop.HookFromAddress<ActionManager.Delegates.GetAdjustedActionId>(
                        address,
                        GetAdjustedActionIdDetour);
                    _getAdjustedHook.Enable();
                    _pluginLog.Debug($"[{LogTag}] GetAdjustedActionId 钩子已启用 @ 0x{address.ToInt64():X}。");
                }
            }
            catch (Exception ex)
            {
                _getAdjustedHook?.Dispose();
                _getAdjustedHook = null;
                _pluginLog.Error($"[{LogTag}] 安装 GetAdjustedActionId 钩子失败: {ex}");
            }
        }

        private void EnsureUseActionHook()
        {
            try
            {
                nint address = ActionManager.Addresses.UseAction.Value;
                if (address == IntPtr.Zero)
                {
                    _pluginLog.Error($"[{LogTag}] UseAction 地址为空，按键替换可能只改变图标而无法正确执行。");
                }
                else
                {
                    _useActionHook = _interop.HookFromAddress<UseActionDelegate>(address, UseActionDetour);
                    _useActionHook.Enable();
                    _pluginLog.Debug($"[{LogTag}] UseAction 钩子已启用 @ 0x{address.ToInt64():X}。");
                }
            }
            catch (Exception ex)
            {
                _useActionHook?.Dispose();
                _useActionHook = null;
                _pluginLog.Error($"[{LogTag}] 安装 UseAction 钩子失败: {ex}");
            }
        }

        private uint GetAdjustedActionIdDetour(ActionManager* actionManager, uint actionId)
        {
            var hook = _getAdjustedHook;
            if (hook is null)
            {
                return actionId;
            }

            uint originalId;
            try
            {
                originalId = hook.Original(actionManager, actionId);
            }
            catch (Exception ex)
            {
                LogErrorThrottled(ex, "读取原始技能失败");
                return actionId;
            }

            try
            {
                return ComputeAdjusted(actionId, originalId);
            }
            catch (Exception ex)
            {
                LogErrorThrottled(ex, "计算按键替换失败");
                return originalId;
            }
        }

        private uint ComputeAdjusted(uint actionId, uint originalId)
        {
            if (!_config.Enabled ||
                !_clientState.IsLoggedIn ||
                _clientState.IsPvP ||
                !DecisionLogic.IsRelevantInput(actionId))
            {
                return originalId;
            }

            var player = _objects.LocalPlayer;
            if (player is null || player.ClassJob.RowId != DecisionLogic.BlackMageJobId)
            {
                return originalId;
            }

            if (!TryBuildState(player.CurrentMp, out var state))
            {
                return originalId;
            }

            var resolution = DecisionLogic.Resolve(actionId, state, CreateSwitches());
            return resolution.Kind == ReplacementKind.None ? originalId : resolution.ActionId;
        }

        private BlackMageRuleSwitches CreateSwitches() =>
            new(
                _config.Enabled,
                _config.LowManaParadox,
                _config.FiveSoulProtection,
                _config.LowElementToFireIII,
                _config.LowManaDespair);

        private bool TryBuildState(uint currentMp, out BlackMageButtonState state)
        {
            state = default;
            var gaugeManager = JobGaugeManager.Instance();
            if (gaugeManager is null)
            {
                return false;
            }

            var gauge = gaugeManager->BlackMage;
            state = new BlackMageButtonState(
                currentMp,
                gauge.ParadoxActive,
                gauge.AstralSoulStacks,
                gauge.AstralStacks,
                gauge.UmbralStacks);
            return true;
        }

        private byte UseActionDetour(
            nint manager,
            int actionType,
            uint actionId,
            ulong targetId,
            uint extraParam,
            int mode,
            uint comboRouteId,
            nint outOptAreaTargeted)
        {
            var hook = _useActionHook;
            if (hook is null)
            {
                return 0;
            }

            var actionManager = (ActionManager*)manager;
            uint originalAdjusted = actionId;
            uint resolvedActionId = actionId;
            uint actionToExecute = actionId;
            try
            {
                if (actionType == (int)ActionType.Action)
                {
                    originalAdjusted = Adjusted(actionManager, actionId);
                    resolvedActionId = ComputeAdjusted(actionId, originalAdjusted);
                    actionToExecute = DecisionLogic.GetActionToExecute(actionId, originalAdjusted, resolvedActionId);
                }
            }
            catch (Exception ex)
            {
                LogErrorThrottled(ex, "动作发送前解析技能失败");
            }

            byte result;
            try
            {
                result = hook.Original(
                    manager,
                    actionType,
                    actionToExecute,
                    targetId,
                    extraParam,
                    mode,
                    comboRouteId,
                    outOptAreaTargeted);
            }
            catch (Exception ex)
            {
                LogErrorThrottled(ex, "执行原始 UseAction 失败");
                return 0;
            }

            if (_config.DebugLog && actionType == (int)ActionType.Action)
            {
                LogUseAction(actionId, originalAdjusted, resolvedActionId, actionToExecute, result);
            }

            return result;
        }

        private unsafe void LogUseAction(
            uint requestedActionId,
            uint originalAdjusted,
            uint resolvedActionId,
            uint actionToExecute,
            byte result)
        {
            try
            {
                var player = _objects.LocalPlayer;
                string stateText = player is not null && TryBuildState(player.CurrentMp, out var state)
                    ? $"mp={state.CurrentMp} astral={state.AstralStacks} umbral={state.UmbralStacks} souls={state.AstralSoulStacks} paradox={state.ParadoxReady}"
                    : "state=unavailable";

                _pluginLog.Info(
                    $"[{LogTag}] UseAction raw={requestedActionId} original={originalAdjusted} resolved={resolvedActionId} " +
                    $"sent={actionToExecute} result={result} {stateText}");
            }
            catch (Exception ex)
            {
                _pluginLog.Warning($"[{LogTag}] 记录动作诊断日志失败: {ex.Message}");
            }
        }

        private unsafe void DumpState()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"[{LogTag}] ===== 状态 =====");
            sb.AppendLine(
                $"总开关={_config.Enabled}，低魔力改悖论={_config.LowManaParadox}，" +
                $"5星极魂停止替换={_config.FiveSoulProtection}，冰与低档火改爆炎={_config.LowElementToFireIII}，" +
                $"星极火低魔力改绝望={_config.LowManaDespair}，" +
                $"动作诊断日志={_config.DebugLog}");
            sb.AppendLine($"IsLoggedIn={_clientState.IsLoggedIn}，IsPvP={_clientState.IsPvP}");

            var player = _objects.LocalPlayer;
            if (player is null)
            {
                sb.AppendLine("本地玩家=不可用");
            }
            else
            {
                sb.AppendLine(
                    $"职业={player.ClassJob.RowId}，等级={player.Level}，魔力={player.CurrentMp}/{player.MaxMp}");

                if (!TryBuildState(player.CurrentMp, out var state))
                {
                    sb.AppendLine("职业量表=不可用");
                }
                else
                {
                    sb.AppendLine(
                        $"星极火={state.AstralStacks}档，星极冰={state.UmbralStacks}档，" +
                        $"星极魂={state.AstralSoulStacks}，悖论水晶点亮={state.ParadoxReady}");

                    var switches = CreateSwitches();
                    var fireIV = DecisionLogic.Resolve(DecisionLogic.FireIV, state, switches);
                    sb.AppendLine(
                        $"当前判定：炽炎(3577)→{DescribeAction(fireIV.ActionId)}，绝望(16505)始终不替换");
                }
            }

            _pluginLog.Info(sb.ToString());
            _chatGui.Print($"[{Name}] 调试状态已写入卫月日志（/xllog 查看）。");
        }

        private static string DescribeAction(uint actionId) => actionId switch
        {
            DecisionLogic.FireIV => "炽炎(3577)",
            DecisionLogic.Despair => "绝望(16505)",
            DecisionLogic.FireIII => "爆炎(152)",
            DecisionLogic.Paradox => "悖论(25797)",
            _ => actionId.ToString(),
        };

        private uint Adjusted(ActionManager* actionManager, uint actionId) =>
            _getAdjustedHook is { } hook ? hook.Original(actionManager, actionId) : actionId;

        private void LogErrorThrottled(Exception ex, string context)
        {
            long now = Environment.TickCount64;
            if (now - _lastErrorLogTick < 5000)
            {
                return;
            }

            _lastErrorLogTick = now;
            _pluginLog.Error($"[{LogTag}] {context}: {ex}");
        }
    }
}
