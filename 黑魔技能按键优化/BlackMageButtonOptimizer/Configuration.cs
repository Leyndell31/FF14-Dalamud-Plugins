using Dalamud.Configuration;
using Dalamud.Plugin;

namespace BlackMageButtonOptimizer
{
    [Serializable]
    public sealed class Configuration : IPluginConfiguration
    {
        public int Version { get; set; } = 1;

        /// <summary>总开关。首次安装时全部功能默认开启。</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>规则 1：魔力小于 3200 且悖论水晶点亮时，只把炽炎替换为悖论；绝望不替换。</summary>
        public bool LowManaParadox { get; set; } = true;

        /// <summary>规则 2：星极魂恰好 5 档时，停止规则 1 和规则 3 的替换。</summary>
        public bool FiveSoulProtection { get; set; } = true;

        /// <summary>规则 3：无星极档位、星极冰任意档或星极火 1/2 档时，只把炽炎替换为爆炎；绝望不替换。</summary>
        public bool LowElementToFireIII { get; set; } = true;

        /// <summary>规则 4：任意星极火档位、魔力 800–2399、星极魂不为 5 时，把炽炎替换为绝望。</summary>
        public bool LowManaDespair { get; set; } = true;

        /// <summary>把按键解析和实际发送情况写入日志，仅在排查问题时打开。</summary>
        public bool DebugLog { get; set; }

        private IDalamudPluginInterface? _pluginInterface;

        public void Initialize(IDalamudPluginInterface pluginInterface) => _pluginInterface = pluginInterface;

        public void Save() => _pluginInterface?.SavePluginConfig(this);
    }
}
