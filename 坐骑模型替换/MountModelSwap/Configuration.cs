using System;
using Dalamud.Configuration;

namespace MountModelSwap;

[Serializable]
public sealed class PluginConfiguration : IPluginConfiguration
{
    /// <summary> 目标坐骑 ID，0 表示未启用。 </summary>
    public int TargetMountId { get; set; }

    /// <summary> 是否替换上下坐骑音效。 </summary>
    public bool ReplaceMountSound { get; set; } = true;

    public int Version { get; set; } = 1;
}
