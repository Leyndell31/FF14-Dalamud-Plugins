using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using System;

namespace AutoSummonPet
{
    public sealed class AutoSummonPet : IDalamudPlugin
    {
        public string Name => "AutoSummonPet";

        private const uint JobSummoner = 27;
        private const uint JobScholar = 28;

        private const uint ActionSummonCarbuncle = 25798;
        private const uint ActionSummonEos = 17215;

        private const ulong SelfTargetId = 0xE0000000;
        private const int RetryIntervalMs = 1000;

        private readonly ICondition _condition;
        private readonly IDutyState _dutyState;
        private readonly IFramework _framework;
        private readonly IObjectTable _objectTable;
        private readonly IBuddyList _buddyList;
        private readonly IPluginLog _pluginLog;

        private DateTime _lastAttempt = DateTime.MinValue;
        private bool _inDuty;
        private bool _dead;
        private uint _lastActionStatus;

        public AutoSummonPet(
            ICondition condition,
            IDutyState dutyState,
            IFramework framework,
            IObjectTable objectTable,
            IBuddyList buddyList,
            IPluginLog pluginLog)
        {
            _condition = condition;
            _dutyState = dutyState;
            _framework = framework;
            _objectTable = objectTable;
            _buddyList = buddyList;
            _pluginLog = pluginLog;

            _framework.Update += OnFrameworkUpdate;

            _pluginLog.Info("[AutoSummonPet] 插件已加载 (API 15)");
        }

        private void OnFrameworkUpdate(IFramework framework)
        {
            try
            {
                // 只在副本内工作：
                // IsDutyStarted 在副本内重登后会保持 false，直到再次战斗才由卫月兜底置位；
                // 因此再用游戏下发的副本约束条件识别“人在副本里但尚未开打”的状态。
                if (!IsInDuty())
                {
                    if (_inDuty)
                    {
                        _inDuty = false;
                        _dead = false;
                        _lastAttempt = DateTime.MinValue;
                        _lastActionStatus = 0;
                        _pluginLog.Debug("[AutoSummonPet] 已离开副本，停止检查");
                    }

                    return;
                }

                if (!_inDuty)
                {
                    _inDuty = true;
                    _lastAttempt = DateTime.MinValue;
                    _pluginLog.Info("[AutoSummonPet] 进入副本，开始持续检查宠物");
                }

                var player = _objectTable.LocalPlayer;
                if (player == null)
                    return;

                // 仅处理召唤师与学者
                var jobId = player.ClassJob.RowId;
                if (jobId != JobSummoner && jobId != JobScholar)
                    return;

                // 跟踪死亡/复活：复活瞬间清空重试计时，让召唤立即生效
                var dead = _condition[ConditionFlag.Unconscious];
                if (dead != _dead)
                {
                    _dead = dead;
                    _lastAttempt = DateTime.MinValue;
                    _pluginLog.Debug(dead
                        ? "[AutoSummonPet] 玩家死亡，暂停召唤"
                        : "[AutoSummonPet] 玩家复活，重新检查宠物");
                }

                // 死亡、战斗中、读条、过场、骑乘等状态不尝试
                if (IsBusy())
                    return;

                // 快路径：宠物槽已有宝石兽 / 小仙女
                if (_buddyList.PetBuddy != null)
                    return;

                // 1 秒重试间隔，直到召唤成功
                if ((DateTime.Now - _lastAttempt).TotalMilliseconds < RetryIntervalMs)
                    return;

                // 兜底：对象表中由自己拥有的战斗 NPC（宠物）
                if (HasPetByObjectTable(player.EntityId))
                    return;

                _lastAttempt = DateTime.Now;

                var actionId = jobId == JobSummoner ? ActionSummonCarbuncle : ActionSummonEos;

                unsafe
                {
                    var actionManager = ActionManager.Instance();
                    if (actionManager == null)
                        return;

                    // 动作当前不可用（冷却中、复活动画、未学会等）时跳过，等下一轮
                    var status = actionManager->GetActionStatus(ActionType.Action, actionId, SelfTargetId);
                    if (status != 0)
                    {
                        if (status != _lastActionStatus)
                        {
                            _lastActionStatus = status;
                            _pluginLog.Debug($"[AutoSummonPet] 召唤动作暂不可用 (status={status})，稍后重试");
                        }

                        return;
                    }

                    _lastActionStatus = 0;

                    if (actionManager->UseAction(ActionType.Action, actionId, SelfTargetId))
                        _pluginLog.Info($"[AutoSummonPet] 已尝试召唤，ActionId={actionId}");
                }
            }
            catch (Exception ex)
            {
                _pluginLog.Error($"[AutoSummonPet] 更新异常: {ex.Message}");
            }
        }

        private bool IsInDuty()
        {
            return _dutyState.IsDutyStarted
                || _condition[ConditionFlag.BoundByDuty]
                || _condition[ConditionFlag.BoundByDuty56]
                || _condition[ConditionFlag.BoundByDuty95];
        }

        private bool HasPetByObjectTable(uint playerEntityId)
        {
            // 兜底：对象表中由自己拥有的战斗 NPC（宠物）
            foreach (var obj in _objectTable)
            {
                if (obj.ObjectKind == ObjectKind.BattleNpc && obj.OwnerId == playerEntityId)
                    return true;
            }

            return false;
        }

        private bool IsBusy()
        {
            return _condition[ConditionFlag.InCombat]
                || _condition[ConditionFlag.Casting]
                || _condition[ConditionFlag.Unconscious]
                || _condition[ConditionFlag.Mounted]
                || _condition[ConditionFlag.Mounting]
                || _condition[ConditionFlag.BetweenAreas]
                || _condition[ConditionFlag.BetweenAreas51]
                || _condition[ConditionFlag.OccupiedInCutSceneEvent]
                || _condition[ConditionFlag.WatchingCutscene]
                || _condition[ConditionFlag.WatchingCutscene78]
                || _condition[ConditionFlag.Crafting]
                || _condition[ConditionFlag.Gathering]
                || _condition[ConditionFlag.Fishing]
                || _condition[ConditionFlag.Occupied]
                || _condition[ConditionFlag.OccupiedInEvent]
                || _condition[ConditionFlag.OccupiedInQuestEvent]
                || _condition[ConditionFlag.TradeOpen]
                || _condition[ConditionFlag.Performing]
                || _condition[ConditionFlag.UsingChocoboTaxi]
                || _condition[ConditionFlag.LoggingOut];
        }

        public void Dispose()
        {
            _framework.Update -= OnFrameworkUpdate;

            _pluginLog.Info("[AutoSummonPet] 插件已卸载");
        }
    }
}
