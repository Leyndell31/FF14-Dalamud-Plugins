using Dalamud.Configuration;

namespace InspectItemLevel;

/// <summary>插件配置：显示开关与品级标识的位置校准。</summary>
public sealed class PluginConfiguration : IPluginConfiguration
{
    public int Version { get; set; } = 2;

    /// <summary>是否在检视界面显示品级标识。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>是否绘制五瓣花图标（复刻“角色”界面）。</summary>
    public bool ShowIcon { get; set; } = true;

    /// <summary>图标左上角相对检视窗口左上角的横向偏移（窗口坐标，会按 UI 缩放换算）。</summary>
    public float OffsetX { get; set; } = 180f;

    /// <summary>图标左上角相对检视窗口左上角的纵向偏移（窗口坐标，会按 UI 缩放换算）。</summary>
    public float OffsetY { get; set; } = 192f;

    /// <summary>数字字号（100% UI 缩放下的像素大小，游戏原生为 16）。</summary>
    public float FontSize { get; set; } = 21.5f;

    /// <summary>是否在检视窗口四周画一个调试描边框。</summary>
    public bool DebugBox { get; set; }
}
