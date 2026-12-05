using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace InspectItemLevel;

/// <summary>设置窗口：开关显示、微调位置和字号。</summary>
public sealed class ConfigWindow
{
    private readonly PluginConfiguration configuration;
    private readonly IDalamudPluginInterface pluginInterface;
    private readonly IPluginLog log;
    private bool open;

    public ConfigWindow(PluginConfiguration configuration, IDalamudPluginInterface pluginInterface, IPluginLog log)
    {
        this.configuration = configuration;
        this.pluginInterface = pluginInterface;
        this.log = log;
    }

    /// <summary>是否正在显示。</summary>
    public bool IsOpen
    {
        get => this.open;
        set => this.open = value;
    }

    public void Toggle() => this.open = !this.open;

    public void Draw()
    {
        if (!this.open)
        {
            return;
        }

        try
        {
            if (!ImGui.Begin(
                    "查看指定玩家装等 - 设置",
                    ref this.open,
                    ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.AlwaysAutoResize))
            {
                ImGui.End();
                return;
            }

            var enabled = this.configuration.Enabled;
            var showIcon = this.configuration.ShowIcon;
            var debugBox = this.configuration.DebugBox;
            var offsetX = this.configuration.OffsetX;
            var offsetY = this.configuration.OffsetY;
            var fontSize = this.configuration.FontSize;

            var changed = false;
            changed |= ImGui.Checkbox("在检视界面显示装等", ref enabled);
            changed |= ImGui.Checkbox("显示五瓣花图标", ref showIcon);
            changed |= ImGui.Checkbox("显示窗口描边（调试）", ref debugBox);

            ImGui.Separator();
            ImGui.Text("位置与字号（打开检视窗口后一边拖一边看）");

            changed |= ImGui.SliderFloat("横向偏移", ref offsetX, -100f, 500f, "%.0f");
            changed |= ImGui.SliderFloat("纵向偏移", ref offsetY, -100f, 550f, "%.0f");
            changed |= ImGui.SliderFloat("字号", ref fontSize, 8f, 40f, "%.0f");

            ImGui.Separator();
            if (ImGui.Button("重置位置"))
            {
                offsetX = 180f;
                offsetY = 192f;
                fontSize = 21.5f;
                showIcon = true;
                changed = true;
            }

            ImGui.SameLine();
            if (ImGui.Button("关闭"))
            {
                this.open = false;
            }

            if (changed)
            {
                this.configuration.Enabled = enabled;
                this.configuration.ShowIcon = showIcon;
                this.configuration.DebugBox = debugBox;
                this.configuration.OffsetX = offsetX;
                this.configuration.OffsetY = offsetY;
                this.configuration.FontSize = fontSize;
                this.pluginInterface.SavePluginConfig(this.configuration);
            }

            ImGui.End();
        }
        catch (Exception exception)
        {
            this.log.Error(exception, "[InspectItemLevel] 设置窗口绘制失败。");
        }
    }
}
