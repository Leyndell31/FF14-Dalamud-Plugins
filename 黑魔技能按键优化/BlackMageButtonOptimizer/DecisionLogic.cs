namespace BlackMageButtonOptimizer
{
    internal readonly record struct BlackMageButtonState(
        uint CurrentMp,
        bool ParadoxReady,
        int AstralSoulStacks,
        int AstralStacks,
        int UmbralStacks);

    internal readonly record struct BlackMageRuleSwitches(
        bool Enabled,
        bool LowManaParadox,
        bool FiveSoulProtection,
        bool LowElementToFireIII,
        bool LowManaDespair);

    internal enum ReplacementKind
    {
        None,
        FireIII,
        Paradox,
        Despair,
    }

    internal readonly record struct ActionResolution(uint ActionId, ReplacementKind Kind);

    /// <summary>
    /// 纯逻辑：不读取游戏内存，供插件和离线测试共用。
    /// 规则顺序：总开关 → 仅处理炽炎（绝望始终不替换） → 恰好 5 星极魂时停止所有替换
    /// → 满足规则 2 时停止规则 1/3 → 星极火低魔力改为绝望 → 无星极档位/冰/低档火改为爆炎
    /// → 低魔力且悖论水晶亮改为悖论。
    /// </summary>
    internal static class DecisionLogic
    {
        public const uint FireIII = 152;
        public const uint FireIV = 3577;
        public const uint Despair = 16505;
        public const uint Paradox = 25797;
        public const uint BlackMageJobId = 25;
        public const uint LowManaFloor = 800;
        public const uint DespairManaUpper = 2400;
        public const uint LowManaThreshold = 3200;
        public const int FiveAstralSouls = 5;

        public static bool IsRelevantInput(uint actionId) => actionId == FireIV;

        public static bool IsFireIIIStance(int astralStacks, int umbralStacks) =>
            umbralStacks > 0 || astralStacks is 0 or 1 or 2;

        public static ActionResolution Resolve(
            uint actionId,
            BlackMageButtonState state,
            BlackMageRuleSwitches rules)
        {
            if (!rules.Enabled || !IsRelevantInput(actionId))
            {
                return new ActionResolution(actionId, ReplacementKind.None);
            }

            // 用户确认的新规则 2：只有在星极魂恰好为 5、魔力为 800–3199、悖论水晶亮时，
            // 才同时停止规则 1 和规则 3；条件不满足时规则 3 照常判断。
            if (rules.FiveSoulProtection &&
                state.AstralSoulStacks == FiveAstralSouls &&
                state.CurrentMp >= LowManaFloor &&
                state.CurrentMp < LowManaThreshold &&
                state.ParadoxReady)
            {
                return new ActionResolution(actionId, ReplacementKind.None);
            }

            // 规则 4 优先级最高：只限任意档位星极火；星极冰或无档位不能发动绝望。
            if (rules.LowManaDespair &&
                state.AstralStacks > 0 &&
                state.CurrentMp >= LowManaFloor &&
                state.CurrentMp < DespairManaUpper &&
                state.AstralSoulStacks != FiveAstralSouls)
            {
                return new ActionResolution(Despair, ReplacementKind.Despair);
            }

            // 规则 3：无星极档位、星极冰任意档、星极火 1/2 档；优先于规则 1。
            if (rules.LowElementToFireIII && IsFireIIIStance(state.AstralStacks, state.UmbralStacks))
            {
                return new ActionResolution(FireIII, ReplacementKind.FireIII);
            }

            // 规则 1：魔力为 800–3199 且悖论水晶亮。
            if (rules.LowManaParadox &&
                state.CurrentMp >= LowManaFloor &&
                state.CurrentMp < LowManaThreshold &&
                state.ParadoxReady)
            {
                return new ActionResolution(Paradox, ReplacementKind.Paradox);
            }

            return new ActionResolution(actionId, ReplacementKind.None);
        }

        /// <summary>
        /// 图标显示插件解析后的技能，但游戏执行时可能仍按技能栏原始 ID 走原生解析。
        /// 只在插件确实改变结果时把解析后的 ID 交给 UseAction；没有改变时保留原始 ID。
        /// </summary>
        public static uint GetActionToExecute(uint requestedActionId, uint withoutPlugin, uint withPlugin) =>
            withPlugin != withoutPlugin ? withPlugin : requestedActionId;
    }
}
