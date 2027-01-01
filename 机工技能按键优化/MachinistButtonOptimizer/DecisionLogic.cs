namespace MachinistButtonOptimizer
{
    /// <summary>技能冷却快照，含义与 Wrath Combo 的 CooldownData 对应。</summary>
    internal readonly record struct CooldownState(
        bool IsOnCooldown,
        bool HasCharges,
        uint RemainingCharges,
        float CooldownRemaining,
        float ChargeCooldownRemaining);

    /// <summary>
    /// 纯逻辑：不读取游戏内存，方便离线测试。
    /// 行为按 Wrath Combo 1.0.4.29 的 #8117、#8016、#8004 编写。
    /// </summary>
    internal static class DecisionLogic
    {
        public const uint CleanShot = 2873;
        public const uint HeatedCleanShot = 7413;
        public const uint SplitShot = 2866;
        public const uint SlugShot = 2868;
        public const uint HeatedSlugShot = 7412;
        public const uint GaussRound = 2874;
        public const uint Ricochet = 2890;
        public const uint DoubleCheck = 36979;
        public const uint CheckMate = 36980;
        public const uint HeatBlast = 7410;
        public const uint BlazingShot = 36978;
        public const uint HotShot = 2872;
        public const uint Drill = 16498;
        public const uint AirAnchor = 16500;
        public const uint Chainsaw = 25788;
        public const uint Excavator = 36981;

        private static readonly uint[] ExcavatorCandidates = [Excavator, Chainsaw, AirAnchor, Drill];
        private static readonly uint[] ChainsawCandidates = [Chainsaw, AirAnchor, Drill];
        private static readonly uint[] AirAnchorCandidates = [AirAnchor, Drill];
        private static readonly uint[] DrillCandidates = [Drill, HotShot];
        private static readonly uint[] HotShotOnly = [HotShot];

        public static bool IsBasicComboInput(uint actionId) =>
            actionId is CleanShot or HeatedCleanShot;

        public static bool IsHeatBlastInput(uint actionId) =>
            actionId is HeatBlast or BlazingShot;

        /// <summary>
        /// 大威力功能只认专用的真实热弹入口（HotShot 2872）。
        /// 满级原版空气锚 16500、钻头 16498、回转飞锯 25788 都不应被此功能替换。
        /// </summary>
        public static bool IsBigHitterInput(uint actionId) =>
            actionId == HotShot;

        /// <summary>#8016 会在热冲击键上显示的四种能力技。</summary>
        public static bool IsWeaveAbility(uint actionId) =>
            actionId is GaussRound or Ricochet or DoubleCheck or CheckMate;

        /// <summary>
        /// 图标显示的是插件解析后的技能，但游戏执行时可能仍按技能栏原始 ID 走原生解析。
        /// 只要插件确实改了结果，就把解析后的 ID 直接交给 UseAction，确保显示与执行一致。
        /// 插件没有改动时保留原始 actionId，避免改变游戏和别的插件原本的调用方式。
        /// </summary>
        public static uint GetActionToExecute(uint requestedActionId, uint withoutPlugin, uint withPlugin) =>
            withPlugin != withoutPlugin ? withPlugin : requestedActionId;

        /// <summary>#8117：根据当前连击进度返回应当显示的基础技能；升级技能由调用方再解析。</summary>
        public static uint GetBasicComboStep(uint comboAction, float comboTimer, bool slugShotReady, bool cleanShotReady)
        {
            if (comboTimer > 0f)
            {
                if (comboAction == SplitShot && slugShotReady)
                {
                    return SlugShot;
                }

                if (comboAction == SlugShot && cleanShotReady)
                {
                    return CleanShot;
                }
            }

            return SplitShot;
        }

        /// <summary>
        /// #8016：虹吸弹/弹射（或双将/将死）的选择。
        /// 剩余充能更多的一组优先；相同则优先虹吸弹/双将；未学会弹射时使用虹吸弹。
        /// 返回 0 表示当前没有可用的一组。
        /// </summary>
        public static uint ChooseWeave(
            uint gaussRoundCharges,
            uint ricochetCharges,
            bool gaussRoundReady,
            bool ricochetReady,
            bool ricochetLearned)
        {
            if (gaussRoundCharges > 0 &&
                ((gaussRoundReady && gaussRoundCharges >= ricochetCharges) || !ricochetLearned))
            {
                return GaussRound;
            }

            if (ricochetCharges > 0 && ricochetReady && ricochetCharges > gaussRoundCharges)
            {
                return Ricochet;
            }

            return 0;
        }

        /// <summary>#8004：按等级和“掘地飞轮准备就绪”状态生成候选，顺序与 Wrath 一致。</summary>
        public static uint[] GetBigHitterCandidates(
            bool excavatorLearned,
            bool excavatorReady,
            bool chainsawLearned,
            bool airAnchorLearned,
            bool drillLearned)
        {
            if (excavatorLearned && excavatorReady)
            {
                return ExcavatorCandidates;
            }

            if (chainsawLearned)
            {
                return ChainsawCandidates;
            }

            if (airAnchorLearned)
            {
                return AirAnchorCandidates;
            }

            if (drillLearned)
            {
                return DrillCandidates;
            }

            return HotShotOnly;
        }

        public static uint ChooseBestAction(uint original, uint[] candidates, Func<uint, CooldownState> getCooldown)
        {
            if (candidates.Length == 0)
            {
                return original;
            }

            uint bestId = candidates[0];
            CooldownState best = getCooldown(bestId);

            for (int i = 1; i < candidates.Length; i++)
            {
                uint nextId = candidates[i];
                CooldownState next = getCooldown(nextId);
                uint pickedId = CompareActions(original, bestId, best, nextId, next);

                if (pickedId == nextId)
                {
                    bestId = nextId;
                    best = next;
                }
            }

            return bestId;
        }

        /// <summary>
        /// 与 Wrath Combo 的 CalcBestAction 比较规则一致：
        /// 都不可用选最快转好的；多个可用时沿用其并列处理；充能技能先比较剩余充能。
        /// </summary>
        public static uint CompareActions(
            uint original,
            uint firstId,
            CooldownState first,
            uint secondId,
            CooldownState second)
        {
            if (!first.IsOnCooldown && !second.IsOnCooldown)
            {
                return original == firstId ? firstId : secondId;
            }

            if (first.IsOnCooldown && second.IsOnCooldown)
            {
                if (first.HasCharges && second.HasCharges)
                {
                    if (first.RemainingCharges == second.RemainingCharges)
                    {
                        return first.ChargeCooldownRemaining < second.ChargeCooldownRemaining
                            ? firstId
                            : secondId;
                    }

                    return first.RemainingCharges > second.RemainingCharges ? firstId : secondId;
                }

                if (first.HasCharges)
                {
                    if (first.RemainingCharges > 0)
                    {
                        return firstId;
                    }

                    return first.ChargeCooldownRemaining < second.CooldownRemaining ? firstId : secondId;
                }

                if (second.HasCharges)
                {
                    if (second.RemainingCharges > 0)
                    {
                        return secondId;
                    }

                    return second.ChargeCooldownRemaining < first.CooldownRemaining ? secondId : firstId;
                }

                return first.CooldownRemaining < second.CooldownRemaining ? firstId : secondId;
            }

            return first.IsOnCooldown ? secondId : firstId;
        }
    }
}
