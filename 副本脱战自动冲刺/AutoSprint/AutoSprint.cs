using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using System;
using System.Linq;

namespace AutoSprint
{
    public sealed class AutoSprint : IDalamudPlugin
    {
        public string Name => "AutoSprint";

        private readonly ICondition _condition;
        private readonly IDutyState _dutyState;
        private readonly IFramework _framework;
        private readonly IObjectTable _objectTable;
        private readonly IPluginLog _pluginLog;

        private DateTime _lastActionTime = DateTime.MinValue;
        private const int COOLDOWN_MS = 500;

        public AutoSprint(
            ICondition condition,
            IDutyState dutyState,
            IFramework framework,
            IObjectTable objectTable,
            IPluginLog pluginLog)
        {
            _condition = condition;
            _dutyState = dutyState;
            _framework = framework;
            _objectTable = objectTable;
            _pluginLog = pluginLog;

            _framework.Update += OnFrameworkUpdate;
            _pluginLog.Info("AutoSprint 插件已加载 (API 15)");
        }

        private void OnFrameworkUpdate(IFramework framework)
        {
            try
            {
                // 获取本地玩家
                var localPlayer = _objectTable.LocalPlayer;
                if (localPlayer == null)
                    return;

                // 检查是否在副本中
                bool inDuty = _dutyState.IsDutyStarted;

                // 检查是否在战斗状态
                bool inCombat = _condition[ConditionFlag.InCombat];

                // 检查疾跑是否已激活（Status ID 50 = 疾跑）
                bool sprintActive = localPlayer.StatusList.Any(s => s.StatusId == 50);

                // 判断是否需要开启疾跑
                bool shouldSprint = inDuty && !inCombat && !sprintActive;

                if (shouldSprint && (DateTime.Now - _lastActionTime).TotalMilliseconds > COOLDOWN_MS)
                {
                    unsafe
                    {
                        var actionManager = ActionManager.Instance();
                        if (actionManager != null)
                        {
                            // 直接尝试使用疾跑，UseAction 会返回是否成功
                            // 如果疾跑在冷却中或不可用，会返回 false
                            bool success = actionManager->UseAction(
                                ActionType.Action,  // 动作类型
                                3,                  // 疾跑技能 ID
                                0xE0000000          // 目标 ID：0xE0000000 表示自己
                            );

                            if (success)
                            {
                                _lastActionTime = DateTime.Now;
                                _pluginLog.Info("自动开启疾跑");
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _pluginLog.Error($"更新异常: {ex.Message}");
            }
        }

        public void Dispose()
        {
            _framework.Update -= OnFrameworkUpdate;
            _pluginLog.Info("插件已卸载");
        }
    }
}