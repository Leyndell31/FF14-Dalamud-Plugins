using Dalamud.Configuration;

namespace PartyListOptimization;

/// <summary>插件配置：目前只保存坐标校准偏移。</summary>
public sealed class PluginConfiguration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    /// <summary>游戏节点坐标 → 光标坐标的横向偏移。</summary>
    public float OffsetX { get; set; } = 12f;

    /// <summary>游戏节点坐标 → 光标坐标的纵向偏移。</summary>
    public float OffsetY { get; set; } = 10f;
}
