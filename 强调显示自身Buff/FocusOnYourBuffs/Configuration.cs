using Dalamud.Configuration;
using Dalamud.Plugin;
using System;

namespace FocusOnYourBuffs
{
    [Serializable]
    public sealed class Configuration : IPluginConfiguration
    {
        public int Version { get; set; } = 1;

        /// <summary>是否启用。</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>自身 Buff 图标的放大倍数。</summary>
        public float Scale { get; set; } = 1.5f;

        /// <summary>
        /// 是否忽略多变迷宫的「设置多变XX」状态。
        /// 这类状态只是技能携带标记，默认不放大、并排到自身Buff之后。
        /// </summary>
        public bool IgnoreVariantSkills { get; set; } = true;

        private IDalamudPluginInterface? _pluginInterface;

        public void Initialize(IDalamudPluginInterface pluginInterface) => _pluginInterface = pluginInterface;

        public void Save() => _pluginInterface?.SavePluginConfig(this);
    }
}
