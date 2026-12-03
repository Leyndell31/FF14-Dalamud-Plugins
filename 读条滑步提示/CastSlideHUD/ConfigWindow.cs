using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace CastSlideHUD;

public sealed class ConfigWindow : Window
{
    // 范围常量
    private const float MinSlidecast = 0.1f;
    private const float MaxSlidecast = 1f;
    private const float MinHeightRatio = 0.1f;
    private const float MaxHeightRatio = 1f;
    private const float MinAlpha = 0f;
    private const float MaxAlpha = 1f;
    private const float MinRadius = 0f;
    private const float MaxRadius = 20f;
    private const float MinBorder = 0.5f;
    private const float MaxBorder = 5f;
    private const float MinOffset = -10f;
    private const float MaxOffset = 100f;

    private readonly Configuration configuration;

    public ConfigWindow(Configuration configuration)
        : base("读条滑步提示配置")
    {
        this.configuration = configuration;
        Size = new Vector2(480f, 450f);  // 稍微加高以容纳按钮
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void Draw()
    {
        // ========== 滑步触发设置 ==========
        ImGui.Text("滑步触发设置");
        var slide = configuration.SlidecastWindowSeconds;
        if (ImGui.InputFloat("剩余时间 (秒)", ref slide, 0.01f, 0.05f, "%.2f"))
        {
            slide = Math.Clamp(slide, MinSlidecast, MaxSlidecast);
            configuration.SlidecastWindowSeconds = slide;
            configuration.Save();
        }
        ImGui.SameLine();
        ImGui.TextDisabled($"({MinSlidecast:F1} ~ {MaxSlidecast:F1})");

        ImGui.Separator();

        // ========== 位置微调 ==========
        ImGui.Text("位置微调（点击数字直接输入）");
        var offsetLeft = configuration.OffsetLeft;
        if (ImGui.InputFloat("左偏移 (px)", ref offsetLeft, 0.1f, 0.5f, "%.1f"))
        {
            offsetLeft = Math.Clamp(offsetLeft, MinOffset, MaxOffset);
            configuration.OffsetLeft = offsetLeft;
            configuration.Save();
        }
        ImGui.SameLine();
        ImGui.TextDisabled($"({MinOffset:F0} ~ {MaxOffset:F0})");

        var offsetTop = configuration.OffsetTop;
        if (ImGui.InputFloat("上偏移 (px)", ref offsetTop, 0.1f, 0.5f, "%.1f"))
        {
            offsetTop = Math.Clamp(offsetTop, MinOffset, MaxOffset);
            configuration.OffsetTop = offsetTop;
            configuration.Save();
        }
        ImGui.SameLine();
        ImGui.TextDisabled($"({MinOffset:F0} ~ {MaxOffset:F0})");

        var offsetRight = configuration.OffsetRight;
        if (ImGui.InputFloat("右偏移 (px)", ref offsetRight, 0.1f, 0.5f, "%.1f"))
        {
            offsetRight = Math.Clamp(offsetRight, MinOffset, MaxOffset);
            configuration.OffsetRight = offsetRight;
            configuration.Save();
        }
        ImGui.SameLine();
        ImGui.TextDisabled($"({MinOffset:F0} ~ {MaxOffset:F0})");

        var offsetBottom = configuration.OffsetBottom;
        if (ImGui.InputFloat("下偏移 (px)", ref offsetBottom, 0.1f, 0.5f, "%.1f"))
        {
            offsetBottom = Math.Clamp(offsetBottom, MinOffset, MaxOffset);
            configuration.OffsetBottom = offsetBottom;
            configuration.Save();
        }
        ImGui.SameLine();
        ImGui.TextDisabled($"({MinOffset:F0} ~ {MaxOffset:F0})");

        ImGui.Separator();

        // ========== 指示框样式 ==========
        ImGui.Text("指示框样式");

        var heightRatio = configuration.BoxHeightRatio;
        if (ImGui.InputFloat("高度比例", ref heightRatio, 0.01f, 0.05f, "%.2f"))
        {
            heightRatio = Math.Clamp(heightRatio, MinHeightRatio, MaxHeightRatio);
            configuration.BoxHeightRatio = heightRatio;
            configuration.Save();
        }
        ImGui.SameLine();
        ImGui.TextDisabled($"({MinHeightRatio:F1} ~ {MaxHeightRatio:F1})");

        var alpha = configuration.BoxFillAlpha;
        if (ImGui.InputFloat("填充透明度", ref alpha, 0.01f, 0.05f, "%.2f"))
        {
            alpha = Math.Clamp(alpha, MinAlpha, MaxAlpha);
            configuration.BoxFillAlpha = alpha;
            configuration.Save();
        }
        ImGui.SameLine();
        ImGui.TextDisabled($"({MinAlpha:F1} ~ {MaxAlpha:F1})");

        var radius = configuration.BoxCornerRadius;
        if (ImGui.InputFloat("圆角半径 (px)", ref radius, 0.1f, 0.5f, "%.1f"))
        {
            radius = Math.Clamp(radius, MinRadius, MaxRadius);
            configuration.BoxCornerRadius = radius;
            configuration.Save();
        }
        ImGui.SameLine();
        ImGui.TextDisabled($"({MinRadius:F1} ~ {MaxRadius:F1})");

        var border = configuration.BorderThickness;
        if (ImGui.InputFloat("边框粗细 (px)", ref border, 0.1f, 0.5f, "%.1f"))
        {
            border = Math.Clamp(border, MinBorder, MaxBorder);
            configuration.BorderThickness = border;
            configuration.Save();
        }
        ImGui.SameLine();
        ImGui.TextDisabled($"({MinBorder:F1} ~ {MaxBorder:F1})");

        ImGui.Separator();

        // ========== 恢复默认按钮 ==========
        // 居中按钮：先计算按钮宽度，然后设置光标位置
        float buttonWidth = 180f;
        float windowWidth = ImGui.GetWindowWidth();
        ImGui.SetCursorPosX((windowWidth - buttonWidth) * 0.5f);

        if (ImGui.Button("恢复默认设置", new Vector2(buttonWidth, 0)))
        {
            configuration.ResetToDefaults();
        }

        ImGui.SameLine();
        ImGui.TextDisabled("  (将重置所有选项为初始值)");

        ImGui.Separator();
        ImGui.TextDisabled("输入数值后按回车或点击其他位置生效，自动保存。");
    }
}