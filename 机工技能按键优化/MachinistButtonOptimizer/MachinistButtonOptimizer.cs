using Dalamud.Game.Command;
using Dalamud.Hooking;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using System.Runtime.InteropServices;
using System.Text;

namespace MachinistButtonOptimizer
{
    public sealed unsafe class MachinistButtonOptimizer : IDalamudPlugin
    {
        private const string LogTag = "MachinistButtonOptimizer";
        private const string CommandName = "/mchbtn";
        private const uint MachinistJobId = 31;
        private const ushort ExcavatorReadyStatus = 3865;
        private const int GcdRecastGroup = 57;
        private const float BaseActionQueue = 0.5f;
        private const float BaseAnimationLock = 0.6f;
        private const long HeatBlastWeaveWindowMs = 1000;

        public string Name => "机工技能按键优化";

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
        private readonly HotbarDragManager _hotbarDrag;
        private readonly ConfigWindow _configWindow;
        private readonly WindowSystem _windowSystem = new("MachinistButtonOptimizer");

        private Hook<ActionManager.Delegates.GetAdjustedActionId>? _getAdjustedHook;
        private Hook<UseActionDelegate>? _useActionHook;

        private long _lastHeatBlastUseTick;
        private bool _weaveUsedThisGcd;
        private bool _pendingHeatBlast;
        private uint _pendingWeaveActionId;
        private uint _pendingWeaveChargesBefore;
        private long _lastErrorLogTick;

        public MachinistButtonOptimizer(
            ICommandManager commandManager,
            IObjectTable objects,
            IClientState clientState,
            IGameInteropProvider interop,
            ISigScanner sigScanner,
            IGameConfig gameConfig,
            ITextureProvider textureProvider,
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

            _hotbarDrag = new HotbarDragManager(
                sigScanner,
                _interop,
                gameConfig,
                _objects,
                _clientState,
                textureProvider,
                _pluginLog);
            _configWindow = new ConfigWindow(_config, _hotbarDrag);
            _windowSystem.AddWindow(_configWindow);

            _pluginInterface.UiBuilder.Draw += OnDraw;
            _pluginInterface.UiBuilder.OpenConfigUi += OpenConfigUi;

            _commandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
            {
                HelpMessage = "打开设置。/mchbtn on 或 off 切换总开关；/mchbtn status 查看状态；/mchbtn dump 输出状态；/mchbtn debug 切换动作日志。",
            });

            EnsureHooks();
            _pluginLog.Info($"[{LogTag}] 已加载；三个功能默认关闭，使用 /mchbtn 配置。");
        }

        public void Dispose()
        {
            _pluginInterface.UiBuilder.Draw -= OnDraw;
            _pluginInterface.UiBuilder.OpenConfigUi -= OpenConfigUi;
            _commandManager.RemoveHandler(CommandName);
            _windowSystem.RemoveAllWindows();
            _hotbarDrag.Dispose();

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

            ClearTracking();
            _pluginLog.Info($"[{LogTag}] 已卸载。");
        }

        private void OnDraw()
        {
            _windowSystem.Draw();
            _hotbarDrag.DrawOverlay();
        }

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
                        _chatGui.Print($"[{Name}] 总开关已开启。三个功能仍需在窗口里分别勾选。");
                        break;
                    case "off":
                        _config.Enabled = false;
                        _config.Save();
                        ClearTracking();
                        _chatGui.Print($"[{Name}] 总开关已关闭，所有按键恢复原生行为。");
                        break;
                    case "status":
                        _chatGui.Print(
                            $"[{Name}] 总开关={(_config.Enabled ? "开" : "关")}；基础连击={(_config.BasicCombo ? "开" : "关")}；" +
                            $"热冲击能力技={(_config.HeatBlastWeave ? "开" : "关")}；大威力技能={(_config.BigHitter ? "开" : "关")}。");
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
                        _chatGui.PrintError($"[{Name}] 未知参数。可用：/mchbtn、/mchbtn on、/mchbtn off、/mchbtn status、/mchbtn dump、/mchbtn debug。");
                        break;
                }
            }
            catch (Exception ex)
            {
                _pluginLog.Error($"[{LogTag}] 命令处理异常: {ex}");
                _chatGui.PrintError($"[{Name}] 命令处理异常，详见日志。");
            }
        }

        private void EnsureHooks()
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

            try
            {
                nint address = ActionManager.Addresses.UseAction.Value;
                if (address == IntPtr.Zero)
                {
                    _pluginLog.Error($"[{LogTag}] UseAction 地址为空，#8016 的热冲击能力技切换不可用。");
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
                return ComputeAdjusted(actionManager, actionId, originalId);
            }
            catch (Exception ex)
            {
                LogErrorThrottled(ex, "计算按键替换失败");
                return originalId;
            }
        }

        private uint ComputeAdjusted(ActionManager* actionManager, uint actionId, uint originalId)
        {
            if (!_config.Enabled)
            {
                ClearTracking();
                return originalId;
            }

            if (!_clientState.IsLoggedIn || _clientState.IsPvP)
            {
                ClearTracking();
                return originalId;
            }

            var player = _objects.LocalPlayer;
            if (player is null || player.ClassJob.RowId != MachinistJobId)
            {
                ClearTracking();
                return originalId;
            }

            if (_config.BasicCombo && DecisionLogic.IsBasicComboInput(actionId))
            {
                return ResolveBasicCombo(actionManager);
            }

            if (_config.HeatBlastWeave &&
                _useActionHook is not null &&
                DecisionLogic.IsHeatBlastInput(actionId))
            {
                return ResolveHeatBlast(actionManager, originalId);
            }

            if (_config.BigHitter && DecisionLogic.IsBigHitterInput(actionId))
            {
                return ResolveBigHitter(actionManager);
            }

            return originalId;
        }

        private uint ResolveBasicCombo(ActionManager* actionManager)
        {
            float comboTimer = actionManager->Combo.Timer;
            uint comboAction = actionManager->Combo.Action;

            if (comboTimer > 0f)
            {
                if (comboAction == DecisionLogic.SplitShot)
                {
                    uint slugShot = Adjusted(actionManager, DecisionLogic.SlugShot);
                    if (IsGcdActionReady(actionManager, slugShot))
                    {
                        return slugShot;
                    }
                }
                else if (comboAction == DecisionLogic.SlugShot)
                {
                    uint cleanShot = Adjusted(actionManager, DecisionLogic.CleanShot);
                    if (IsGcdActionReady(actionManager, cleanShot))
                    {
                        return cleanShot;
                    }
                }
            }

            return Adjusted(actionManager, DecisionLogic.SplitShot);
        }

        private uint ResolveHeatBlast(ActionManager* actionManager, uint originalId)
        {
            if (!IsOverheated())
            {
                ClearTracking();
                return originalId;
            }

            UpdatePendingWeave(actionManager);
            UpdatePendingHeatBlast(actionManager);
            if (_pendingHeatBlast)
            {
                return originalId;
            }

            long now = Environment.TickCount64;
            if (_lastHeatBlastUseTick == 0 ||
                now - _lastHeatBlastUseTick > HeatBlastWeaveWindowMs ||
                _weaveUsedThisGcd ||
                !CanWeave(actionManager))
            {
                return originalId;
            }

            uint gaussRound = Adjusted(actionManager, DecisionLogic.GaussRound);
            uint ricochet = Adjusted(actionManager, DecisionLogic.Ricochet);
            CooldownState gaussCooldown = GetCooldown(actionManager, gaussRound);
            CooldownState ricochetCooldown = GetCooldown(actionManager, ricochet);

            bool gaussReady = gaussCooldown.RemainingCharges > 0 && IsActionUsableStatus(actionManager, gaussRound);
            bool ricochetReady = ricochetCooldown.RemainingCharges > 0 && IsActionUsableStatus(actionManager, ricochet);
            bool ricochetLearned = IsActionLearned(actionManager, DecisionLogic.Ricochet);

            uint chosen = DecisionLogic.ChooseWeave(
                gaussCooldown.RemainingCharges,
                ricochetCooldown.RemainingCharges,
                gaussReady,
                ricochetReady,
                ricochetLearned);

            if (chosen == DecisionLogic.GaussRound)
            {
                return gaussRound;
            }

            if (chosen == DecisionLogic.Ricochet)
            {
                return ricochet;
            }

            return originalId;
        }

        private uint ResolveBigHitter(ActionManager* actionManager)
        {
            bool excavatorLearned = IsActionLearned(actionManager, DecisionLogic.Excavator);
            float excavatorRemainingTime = excavatorLearned ? GetPlayerStatusRemainingTime(ExcavatorReadyStatus) : -1f;
            bool excavatorReady = excavatorLearned && excavatorRemainingTime >= 0f;
            bool chainsawLearned = IsActionLearned(actionManager, DecisionLogic.Chainsaw);
            bool airAnchorLearned = IsActionLearned(actionManager, DecisionLogic.AirAnchor);
            bool drillLearned = IsActionLearned(actionManager, DecisionLogic.Drill);

            uint[] candidates = DecisionLogic.GetBigHitterCandidates(
                excavatorLearned,
                excavatorReady,
                chainsawLearned,
                airAnchorLearned,
                drillLearned);

            uint chosen = DecisionLogic.ChooseBigHitterAction(
                DecisionLogic.HotShot,
                candidates,
                excavatorReady,
                excavatorRemainingTime,
                GetGcdTotal(actionManager),
                GetRemainingGcd(actionManager),
                id => GetCooldown(actionManager, id));

            return Adjusted(actionManager, chosen);
        }

        private unsafe void DumpState()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"[{LogTag}] ===== 状态 =====");
            sb.AppendLine(
                $"总开关={_config.Enabled}，基础连击={_config.BasicCombo}，热冲击能力技={_config.HeatBlastWeave}，大威力技能={_config.BigHitter}，动作诊断日志={_config.DebugLog}");
            sb.AppendLine($"IsLoggedIn={_clientState.IsLoggedIn}，IsPvP={_clientState.IsPvP}");

            var player = _objects.LocalPlayer;
            sb.AppendLine(player is null
                ? "本地玩家=不可用"
                : $"职业={player.ClassJob.RowId}，等级={player.Level}");

            var actionManager = ActionManager.Instance();
            if (actionManager is null)
            {
                sb.AppendLine("ActionManager=不可用");
            }
            else
            {
                var gcd = actionManager->GetRecastGroupDetail(GcdRecastGroup);
                sb.AppendLine(
                    $"GCD剩余={(gcd is null ? "不可用" : $"{MathF.Max(0f, gcd->Total - gcd->Elapsed):F2}s")}，" +
                    $"GCD总时长={GetGcdTotal(actionManager):F2}s，" +
                    $"动画锁定={actionManager->AnimationLock:F2}s");
                sb.AppendLine(
                    $"连击 Action={actionManager->Combo.Action}，连击计时={actionManager->Combo.Timer:F2}s");
                sb.AppendLine(
                    $"ActionQueued={actionManager->ActionQueued}，QueuedActionId={actionManager->QueuedActionId}");

                var gaugeManager = JobGaugeManager.Instance();
                sb.AppendLine(gaugeManager is null
                    ? "职业量表=不可用"
                    : $"过热={gaugeManager->Machinist.OverheatTimeRemaining > 0}，过热剩余={gaugeManager->Machinist.OverheatTimeRemaining}ms");

                long heatAge = _lastHeatBlastUseTick == 0
                    ? -1
                    : Environment.TickCount64 - _lastHeatBlastUseTick;
                sb.AppendLine(
                    $"距上次热冲击={heatAge}ms，本轮已用能力技={_weaveUsedThisGcd}，等待队列热冲击={_pendingHeatBlast}，" +
                    $"等待确认能力技={_pendingWeaveActionId}（按下前充能={_pendingWeaveChargesBefore}）");

                uint gaussRound = Adjusted(actionManager, DecisionLogic.GaussRound);
                uint ricochet = Adjusted(actionManager, DecisionLogic.Ricochet);
                CooldownState gaussCooldown = GetCooldown(actionManager, gaussRound);
                CooldownState ricochetCooldown = GetCooldown(actionManager, ricochet);
                uint gaussMax = ActionManager.GetMaxCharges(gaussRound, 0);
                uint ricochetMax = ActionManager.GetMaxCharges(ricochet, 0);
                sb.AppendLine(
                    $"虹吸弹/双将={gaussRound}，充能={gaussCooldown.RemainingCharges}/{gaussMax}，" +
                    $"充能计时={gaussCooldown.ChargeCooldownRemaining:F2}s");
                sb.AppendLine(
                    $"弹射/将死={ricochet}，充能={ricochetCooldown.RemainingCharges}/{ricochetMax}，" +
                    $"充能计时={ricochetCooldown.ChargeCooldownRemaining:F2}s");
                sb.AppendLine($"可插入能力技={CanWeave(actionManager)}");

                bool excavatorLearned = IsActionLearned(actionManager, DecisionLogic.Excavator);
                float excavatorRemainingTime = excavatorLearned ? GetPlayerStatusRemainingTime(ExcavatorReadyStatus) : -1f;
                bool excavatorReady = excavatorLearned && excavatorRemainingTime >= 0f;
                uint[] candidates = DecisionLogic.GetBigHitterCandidates(
                    excavatorLearned,
                    excavatorReady,
                    IsActionLearned(actionManager, DecisionLogic.Chainsaw),
                    IsActionLearned(actionManager, DecisionLogic.AirAnchor),
                    IsActionLearned(actionManager, DecisionLogic.Drill));
                uint bigHitterChoice = DecisionLogic.ChooseBigHitterAction(
                    DecisionLogic.HotShot,
                    candidates,
                    excavatorReady,
                    excavatorRemainingTime,
                    GetGcdTotal(actionManager),
                    GetRemainingGcd(actionManager),
                    id => GetCooldown(actionManager, id));
                sb.AppendLine(
                    $"大威力候选=[{string.Join(",", candidates)}]，当前选择={bigHitterChoice}，掘地飞轮就绪={excavatorReady}，剩余={excavatorRemainingTime:F2}s");
            }

            _pluginLog.Info(sb.ToString());
            _chatGui.Print($"[{Name}] 调试状态已写入卫月日志（/xllog 查看）。");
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
            uint weaveChargesBefore = 0;
            try
            {
                if (actionType == (int)ActionType.Action)
                {
                    originalAdjusted = Adjusted(actionManager, actionId);
                    resolvedActionId = ComputeAdjusted(actionManager, actionId, originalAdjusted);
                    actionToExecute = DecisionLogic.GetActionToExecute(actionId, originalAdjusted, resolvedActionId);
                    if (_lastHeatBlastUseTick != 0 && DecisionLogic.IsWeaveAbility(resolvedActionId))
                    {
                        weaveChargesBefore = GetCooldown(actionManager, resolvedActionId).RemainingCharges;
                    }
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

            if (result != 0 && actionType == (int)ActionType.Action)
            {
                try
                {
                    TrackAcceptedAction(actionManager, resolvedActionId, weaveChargesBefore);
                }
                catch (Exception ex)
                {
                    LogErrorThrottled(ex, "记录动作状态失败");
                }
            }

            if (_config.DebugLog && actionType == (int)ActionType.Action)
            {
                LogUseAction(
                    actionManager,
                    actionId,
                    originalAdjusted,
                    resolvedActionId,
                    actionToExecute,
                    weaveChargesBefore,
                    result);
            }

            return result;
        }

        private unsafe void LogUseAction(
            ActionManager* actionManager,
            uint requestedActionId,
            uint originalAdjusted,
            uint resolvedActionId,
            uint actionToExecute,
            uint weaveChargesBefore,
            byte result)
        {
            try
            {
                var gaugeManager = JobGaugeManager.Instance();
                bool overheated = gaugeManager is not null && gaugeManager->Machinist.OverheatTimeRemaining > 0;
                long heatAge = _lastHeatBlastUseTick == 0
                    ? -1
                    : Environment.TickCount64 - _lastHeatBlastUseTick;

                _pluginLog.Info(
                    $"[{LogTag}] UseAction raw={requestedActionId} original={originalAdjusted} resolved={resolvedActionId} " +
                    $"sent={actionToExecute} result={result} queued={actionManager->ActionQueued} queuedId={actionManager->QueuedActionId} " +
                    $"weaveBefore={weaveChargesBefore} overheat={overheated} heatAge={heatAge}ms " +
                    $"weaved={_weaveUsedThisGcd} pendingHeat={_pendingHeatBlast} pendingWeave={_pendingWeaveActionId}/{_pendingWeaveChargesBefore}");
            }
            catch (Exception ex)
            {
                _pluginLog.Warning($"[{LogTag}] 记录动作诊断日志失败: {ex.Message}");
            }
        }

        private void TrackAcceptedAction(ActionManager* actionManager, uint resolvedActionId, uint weaveChargesBefore)
        {
            if (!_config.Enabled || !_config.HeatBlastWeave || _useActionHook is null)
            {
                ClearTracking();
                return;
            }

            if (!_clientState.IsLoggedIn || _clientState.IsPvP)
            {
                ClearTracking();
                return;
            }

            var player = _objects.LocalPlayer;
            if (player is null || player.ClassJob.RowId != MachinistJobId || !IsOverheated())
            {
                ClearTracking();
                return;
            }

            if (DecisionLogic.IsHeatBlastInput(resolvedActionId))
            {
                _pendingWeaveActionId = 0;
                _pendingWeaveChargesBefore = 0;
                if (actionManager->ActionQueued &&
                    DecisionLogic.IsHeatBlastInput(actionManager->QueuedActionId))
                {
                    _pendingHeatBlast = true;
                }
                else if (actionManager->ActionQueued)
                {
                    _pendingHeatBlast = false;
                    if (_lastHeatBlastUseTick != 0)
                    {
                        _weaveUsedThisGcd = true;
                    }
                }
                else
                {
                    _pendingHeatBlast = false;
                    _lastHeatBlastUseTick = Environment.TickCount64;
                    _weaveUsedThisGcd = false;
                }

                return;
            }

            bool usesGcd = actionManager->GetRecastGroup((int)ActionType.Action, resolvedActionId) == GcdRecastGroup;
            if (actionManager->ActionQueued)
            {
                if (!DecisionLogic.IsHeatBlastInput(actionManager->QueuedActionId))
                {
                    _pendingHeatBlast = false;
                }
            }
            else if (usesGcd)
            {
                _pendingHeatBlast = false;
            }

            if (_lastHeatBlastUseTick != 0)
            {
                if (DecisionLogic.IsWeaveAbility(resolvedActionId))
                {
                    uint chargesAfter = GetCooldown(actionManager, resolvedActionId).RemainingCharges;
                    if (chargesAfter < weaveChargesBefore)
                    {
                        // 能力技已经真正消耗了充能：此时才认为本轮已插入，图标可以切回热冲击/烈焰弹。
                        _weaveUsedThisGcd = true;
                        _pendingWeaveActionId = 0;
                        _pendingWeaveChargesBefore = 0;
                    }
                    else
                    {
                        // UseAction 只表示动作被接受，可能还在队列/等待真正发出。
                        // 先保持图标显示，等后续帧确认充能扣除后再切回。
                        _pendingWeaveActionId = resolvedActionId;
                        _pendingWeaveChargesBefore = weaveChargesBefore;
                    }
                }
                else
                {
                    _weaveUsedThisGcd = true;
                    _pendingWeaveActionId = 0;
                    _pendingWeaveChargesBefore = 0;
                }
            }
        }

        private void UpdatePendingWeave(ActionManager* actionManager)
        {
            if (_pendingWeaveActionId == 0)
            {
                return;
            }

            if (_weaveUsedThisGcd || !IsOverheated() || _lastHeatBlastUseTick == 0)
            {
                _pendingWeaveActionId = 0;
                _pendingWeaveChargesBefore = 0;
                return;
            }

            long now = Environment.TickCount64;
            if (now - _lastHeatBlastUseTick > HeatBlastWeaveWindowMs)
            {
                // 窗口已过，按键本来就该回到热冲击/烈焰弹，不再等待确认。
                _pendingWeaveActionId = 0;
                _pendingWeaveChargesBefore = 0;
                return;
            }

            uint chargesNow = GetCooldown(actionManager, _pendingWeaveActionId).RemainingCharges;
            if (chargesNow < _pendingWeaveChargesBefore)
            {
                _weaveUsedThisGcd = true;
                _pendingWeaveActionId = 0;
                _pendingWeaveChargesBefore = 0;
            }
        }

        private void UpdatePendingHeatBlast(ActionManager* actionManager)
        {
            if (!_pendingHeatBlast)
            {
                return;
            }

            if (!IsOverheated())
            {
                ClearTracking();
                return;
            }

            if (actionManager->ActionQueued)
            {
                return;
            }

            var gcd = actionManager->GetRecastGroupDetail(GcdRecastGroup);
            if (gcd is null || !gcd->IsActive || gcd->Total <= 0f || gcd->Elapsed > 0.5f)
            {
                return;
            }

            _pendingHeatBlast = false;
            _lastHeatBlastUseTick = Environment.TickCount64;
            _weaveUsedThisGcd = false;
        }

        private bool CanWeave(ActionManager* actionManager)
        {
            var player = _objects.LocalPlayer;
            if (player is null)
            {
                return false;
            }

            float remainingCast = player.TotalCastTime - player.CurrentCastTime;
            float remainingGcd = GetRemainingGcd(actionManager);
            float animationLock = actionManager->AnimationLock;

            return animationLock <= BaseAnimationLock &&
                   remainingCast <= BaseActionQueue &&
                   remainingGcd > remainingCast + BaseAnimationLock + animationLock;
        }

        private bool IsOverheated()
        {
            var gaugeManager = JobGaugeManager.Instance();
            return gaugeManager is not null && gaugeManager->Machinist.OverheatTimeRemaining > 0;
        }

        private float GetPlayerStatusRemainingTime(uint statusId)
        {
            var player = _objects.LocalPlayer;
            if (player is null)
            {
                return -1f;
            }

            float remainingTime = -1f;
            var statusList = player.StatusList;
            for (int i = 0; i < statusList.Length; i++)
            {
                var status = statusList[i];
                if (status is not null && status.StatusId == statusId)
                {
                    if (remainingTime < 0f || status.RemainingTime > remainingTime)
                    {
                        remainingTime = status.RemainingTime;
                    }
                }
            }

            return remainingTime;
        }

        private uint Adjusted(ActionManager* actionManager, uint actionId) =>
            _getAdjustedHook is { } hook ? hook.Original(actionManager, actionId) : actionId;

        private static bool IsActionLearned(ActionManager* actionManager, uint actionId)
        {
            if (actionId == 0)
            {
                return false;
            }

            return actionManager->GetActionStatus(
                ActionType.Action,
                actionId,
                0xE0000000,
                checkRecastActive: false,
                checkCastingActive: false,
                outOptExtraInfo: null) != 573;
        }

        private static bool IsActionUsableStatus(ActionManager* actionManager, uint actionId)
        {
            uint status = actionManager->GetActionStatus(
                ActionType.Action,
                actionId,
                0xE0000000,
                checkRecastActive: false,
                checkCastingActive: false,
                outOptExtraInfo: null);
            return status is 0 or 580 or 582;
        }

        private static bool IsGcdActionReady(ActionManager* actionManager, uint actionId)
        {
            CooldownState cooldown = GetCooldown(actionManager, actionId);
            return (cooldown.HasCharges || cooldown.CooldownRemaining <= GetRemainingGcd(actionManager) + BaseActionQueue) &&
                   IsActionUsableStatus(actionManager, actionId);
        }

        private static CooldownState GetCooldown(ActionManager* actionManager, uint actionId)
        {
            float remaining = actionManager->GetRecastTime(ActionType.Action, actionId) -
                              actionManager->GetRecastTimeElapsed(ActionType.Action, actionId);
            remaining = MathF.Max(0f, remaining);

            uint maxCharges = ActionManager.GetMaxCharges(actionId, 0);
            bool hasCharges = maxCharges > 1;
            uint remainingCharges = hasCharges
                ? actionManager->GetCurrentCharges(actionId)
                : (actionManager->GetActionStatus(ActionType.Action, actionId) == 0 || remaining == 0f ? 1u : 0u);

            float baseRecast = ActionManager.GetAdjustedRecastTime(ActionType.Action, actionId) / 1000f;
            float chargeRemaining = baseRecast > 0f ? remaining % baseRecast : remaining;

            return new CooldownState(remaining > 0f, hasCharges, remainingCharges, remaining, chargeRemaining);
        }

        private static float GetRemainingGcd(ActionManager* actionManager)
        {
            var gcd = actionManager->GetRecastGroupDetail(GcdRecastGroup);
            return gcd is null ? 0f : MathF.Max(0f, gcd->Total - gcd->Elapsed);
        }

        private static float GetGcdTotal(ActionManager* actionManager)
        {
            var gcd = actionManager->GetRecastGroupDetail(GcdRecastGroup);
            return gcd is null ? 0f : MathF.Max(0f, gcd->Total);
        }

        private void ClearTracking()
        {
            _lastHeatBlastUseTick = 0;
            _weaveUsedThisGcd = false;
            _pendingHeatBlast = false;
            _pendingWeaveActionId = 0;
            _pendingWeaveChargesBefore = 0;
        }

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
