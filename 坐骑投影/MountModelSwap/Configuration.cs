using System;
using Dalamud.Configuration;

namespace MountModelSwap;

[Serializable]
public sealed class PluginConfiguration : IPluginConfiguration
{
    /// <summary> 目标坐骑 ID，0 表示未启用投影。 </summary>
    public int TargetMountId { get; set; }

    /// <summary> 投影时记住的真实坐骑 ID，用于重载后仍能正确还原。 </summary>
    public int RealMountId { get; set; }

    public int Version { get; set; } = 1;
}
