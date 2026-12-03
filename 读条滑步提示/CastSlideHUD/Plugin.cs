using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

using FFXIVClientStructs.FFXIV.Client.UI;
using Bounds = FFXIVClientStructs.FFXIV.Common.Math.Bounds;

namespace CastSlideHUD;

/// <summary>
/// Displays the slidecast point for the local player's current cast.
/// </summary>
public sealed unsafe class Plugin : IDalamudPlugin
{
    private const string CastBarAddonName = "_CastBar";
    private const float BoxBorderAlpha = 0.95f;

    private static readonly Vector4 NotReadyColor = new(1f, 0.12f, 0.12f, 1f);
    private static readonly Vector4 ReadyColor = new(0.12f, 0.9f, 0.24f, 1f);
    private static readonly Vector4 BorderColor = new(1f, 1f, 1f, BoxBorderAlpha);

    [PluginService]
    internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;

    [PluginService]
    internal static IGameGui GameGui { get; private set; } = null!;

    [PluginService]
    internal static IObjectTable ObjectTable { get; private set; } = null!;

    [PluginService]
    internal static IPluginLog Log { get; private set; } = null!;

    public string Name => "读条滑步提示";
    private Configuration Configuration { get; }
    private WindowSystem WindowSystem { get; } = new("CastSlideHUD");
    private ConfigWindow ConfigWindow { get; }

    public Plugin()
    {
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Configuration.Initialize(PluginInterface);

        ConfigWindow = new ConfigWindow(Configuration);
        WindowSystem.AddWindow(ConfigWindow);

        PluginInterface.UiBuilder.Draw += DrawOverlay;
        PluginInterface.UiBuilder.Draw += WindowSystem.Draw;
        PluginInterface.UiBuilder.OpenConfigUi += OpenConfigWindow;
        PluginInterface.UiBuilder.OpenMainUi += OpenConfigWindow;
        Log.Information("读条滑步提示已加载");
    }

    public void Dispose()
    {
        PluginInterface.UiBuilder.Draw -= DrawOverlay;
        PluginInterface.UiBuilder.Draw -= WindowSystem.Draw;
        PluginInterface.UiBuilder.OpenConfigUi -= OpenConfigWindow;
        PluginInterface.UiBuilder.OpenMainUi -= OpenConfigWindow;
        WindowSystem.RemoveAllWindows();
    }

    private void OpenConfigWindow()
    {
        ConfigWindow.IsOpen = true;
    }

    private void DrawOverlay()
    {
        var localPlayer = ObjectTable.LocalPlayer;
        if (localPlayer is null || !localPlayer.IsCasting)
            return;

        var totalCastTime = localPlayer.TotalCastTime;
        if (totalCastTime <= 0f)
            return;

        var castBar = GameGui.GetAddonByName<AddonCastBar>(CastBarAddonName);
        if (castBar == null || !castBar->IsReady || !castBar->IsVisible || castBar->RootNode == null)
            return;

        // 获取整个咏唱栏控件的边界（包含边框和背景）
        Bounds barBounds;
        castBar->GetRootBounds(&barBounds);

        // ====== 使用配置中的偏移量 ======
        var barLeft = (float)barBounds.Pos1.X + Configuration.OffsetLeft;
        var barTop = (float)barBounds.Pos1.Y + Configuration.OffsetTop;
        var barWidth = (float)barBounds.Width - Configuration.OffsetLeft - Configuration.OffsetRight;
        var barHeight = (float)barBounds.Height - Configuration.OffsetTop - Configuration.OffsetBottom;
        if (barWidth <= 0f || barHeight <= 0f)
            return;

        var currentCastTime = Math.Clamp(localPlayer.CurrentCastTime, 0f, totalCastTime);
        var currentProgress = Math.Clamp(currentCastTime / totalCastTime, 0f, 1f);

        var slidePointProgress = totalCastTime <= Configuration.SlidecastWindowSeconds
            ? 0f
            : 1f - Configuration.SlidecastWindowSeconds / totalCastTime;
        slidePointProgress = Math.Clamp(slidePointProgress, 0f, 1f);

        var canSlide = currentProgress >= slidePointProgress;

        // 框的左边缘对齐滑步点，右边缘对齐条尾
        var slideX = barLeft + barWidth * slidePointProgress;
        var rightX = barLeft + barWidth;
        var boxWidth = rightX - slideX;
        if (boxWidth <= 0f)
            return;

        var boxHeight = MathF.Min(barHeight, barHeight * Configuration.BoxHeightRatio);
        var boxX = slideX;
        var boxY = barTop + (barHeight - boxHeight) / 2f;

        // 绘图
        var drawList = ImGui.GetForegroundDrawList();
        var baseFillColor = canSlide ? ReadyColor : NotReadyColor;
        var fillColor = ImGui.ColorConvertFloat4ToU32(new Vector4(
            baseFillColor.X,
            baseFillColor.Y,
            baseFillColor.Z,
            Configuration.BoxFillAlpha));
        var borderColor = ImGui.ColorConvertFloat4ToU32(BorderColor);
        var min = new Vector2(boxX, boxY);
        var max = new Vector2(boxX + boxWidth, boxY + boxHeight);

        drawList.AddRectFilled(min, max, fillColor, Configuration.BoxCornerRadius);
        drawList.AddRect(min, max, borderColor, Configuration.BoxCornerRadius, ImDrawFlags.None, Configuration.BorderThickness);
    }
}