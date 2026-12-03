using Dalamud.Configuration;
using Dalamud.Plugin;

namespace CastSlideHUD;

/// <summary>
/// 插件的配置数据类。
/// 所有用户的设置都保存在这个类中，并自动序列化为 JSON 文件。
/// </summary>
public sealed class Configuration : IPluginConfiguration
{
    // ============================================================
    //  【插件版本号】  —— 一般不需要修改
    // ============================================================
    public int Version { get; set; } = 1;


    // ============================================================
    //  【滑步触发设置】  —— 修改下面的值来改变默认的滑步触发阈值
    // ============================================================

    /// <summary>
    /// 滑步判定窗口（单位：秒）。
    /// 当读条剩余时间小于等于此值时，指示框变为绿色，提示可以移动。
    /// 默认值：0.5 秒
    /// </summary>
    public float SlidecastWindowSeconds { get; set; } = 0.5f;


    // ============================================================
    //  【指示框样式设置】  —— 修改下面的值来改变指示框的外观默认值
    // ============================================================

    /// <summary>
    /// 指示框的高度占咏唱条高度的比例。
    /// 取值范围：0.1 ~ 1.0，默认 0.9（接近满高，留一点边距）
    /// </summary>
    public float BoxHeightRatio { get; set; } = 0.25f;

    /// <summary>
    /// 指示框的填充透明度。
    /// 0 = 完全透明（不可见），1 = 完全不透明。
    /// 默认 0.42（半透明，方便看到背后的读条）
    /// </summary>
    public float BoxFillAlpha { get; set; } = 0.45f;

    /// <summary>
    /// 指示框的圆角半径（单位：像素）。
    /// 0 = 直角，数值越大越圆润。
    /// 默认 0（直角）
    /// </summary>
    public float BoxCornerRadius { get; set; } = 5f;

    /// <summary>
    /// 指示框的边框粗细（单位：像素）。
    /// 默认 1.5 像素
    /// </summary>
    public float BorderThickness { get; set; } = 1.5f;


    // ============================================================
    //  【位置微调偏移量】  —— ★★★ 重点修改区域 ★★★
    //  如果你在游戏中调整好了偏移量，想把这些数值作为新的默认值，
    //  就修改下面四个属性的初始值。
    // ============================================================

    /// <summary>
    /// 左边界偏移量（单位：像素）。
    /// 正数 = 框的左边界向右收缩，负数 = 框的左边界向左扩展。
    /// 默认 3
    /// </summary>
    public float OffsetLeft { get; set; } = 65f;

    /// <summary>
    /// 上边界偏移量（单位：像素）。
    /// 正数 = 框的上边界向下收缩，负数 = 框的上边界向上扩展。
    /// 默认 2
    /// </summary>
    public float OffsetTop { get; set; } = 3.5f;

    /// <summary>
    /// 右边界偏移量（单位：像素）。
    /// 正数 = 框的右边界向左收缩（使框变窄），负数 = 框的右边界向右扩展（使框变宽）。
    /// 默认 4
    /// </summary>
    public float OffsetRight { get; set; } = 29f;

    /// <summary>
    /// 下边界偏移量（单位：像素）。
    /// 正数 = 框的下边界向上收缩，负数 = 框的下边界向下扩展。
    /// 默认 2
    /// </summary>
    public float OffsetBottom { get; set; } = 7.5f;


    // ============================================================
    //  以下为框架代码，一般不需要修改
    // ============================================================

    private IDalamudPluginInterface PluginInterface { get; set; } = null!;

    /// <summary>
    /// 初始化配置（由 Plugin 类在启动时调用）
    /// </summary>
    public void Initialize(IDalamudPluginInterface pluginInterface)
    {
        PluginInterface = pluginInterface;
    }

    /// <summary>
    /// 保存配置到磁盘
    /// </summary>
    public void Save()
    {
        PluginInterface.SavePluginConfig(this);
    }

    /// <summary>
    /// 【重置为默认值】
    /// 当用户点击配置窗口中的“恢复默认设置”按钮时，会调用此方法。
    /// 
    /// ⚠️ 注意：如果你修改了上面的属性初始值，请务必同步修改此方法中的数值，
    ///    否则“恢复默认”和“初始加载”的默认值将不一致！
    /// </summary>
    public void ResetToDefaults()
    {
        // ---- 滑步触发设置 ----
        SlidecastWindowSeconds = 0.5f;

        // ---- 指示框样式 ----
        BoxHeightRatio = 0.25f;
        BoxFillAlpha = 0.45f;
        BoxCornerRadius = 5f;
        BorderThickness = 1.5f;

        // ---- 位置微调偏移量（★ 如果你改了上面的初始值，这里也要同步改 ★） ----
        OffsetLeft = 65f;
        OffsetTop = 3.5f;
        OffsetRight = 29f;
        OffsetBottom = 7.5f;

        Save();  // 重置后自动保存
    }
}