using Dalamud.Configuration;
using Dalamud.Plugin;

namespace MachinistButtonOptimizer
{
    [Serializable]
    public sealed class Configuration : IPluginConfiguration
    {
        public int Version { get; set; } = 1;

        /// <summary>总开关。三个功能默认关闭，由用户逐项开启。</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>Wrath Combo 子项 #8117：狙击弹键变成单目标三段连击。</summary>
        public bool BasicCombo { get; set; }

        /// <summary>Wrath Combo 子项 #8016：仅过热期间的热冲击/能力技切换，不包含 #8006。</summary>
        public bool HeatBlastWeave { get; set; }

        /// <summary>Wrath Combo 子项 #8004：热弹键按冷却选择大威力技能。</summary>
        public bool BigHitter { get; set; }

        /// <summary>把按键解析和实际发送情况写入日志，仅在排查问题时打开。</summary>
        public bool DebugLog { get; set; }

        private IDalamudPluginInterface? _pluginInterface;

        public void Initialize(IDalamudPluginInterface pluginInterface) => _pluginInterface = pluginInterface;

        public void Save() => _pluginInterface?.SavePluginConfig(this);
    }
}
