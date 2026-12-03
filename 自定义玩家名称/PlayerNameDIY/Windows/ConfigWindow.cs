using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using PlayerNameDIY.Configuration;

namespace PlayerNameDIY.Windows;

/// <summary>
/// 插件设置窗口。
/// </summary>
public sealed class ConfigWindow : Window
{
    private const int TextBufferLength = 256;

    private readonly PluginConfiguration config;
    private readonly Action saveAndRebuild;

    public ConfigWindow(PluginConfiguration config, Action saveAndRebuild)
        : base("自定义玩家名称 设置###PlayerNameDIYConfig")
    {
        this.config = config;
        this.saveAndRebuild = saveAndRebuild;

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(520, 420),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    public override void Draw()
    {
        var enabled = config.Enabled;
        if (ImGui.Checkbox("启用插件", ref enabled))
        {
            config.Enabled = enabled;
            saveAndRebuild();
        }

        ImGui.Separator();
        ImGui.Text("自定义自己的显示（勾选后生效）");

        DrawTextOption(
            "SelfName",
            "游戏名",
            () => config.SelfNameEnabled,
            value => config.SelfNameEnabled = value,
            () => config.SelfName,
            value => config.SelfName = value);

        DrawTextOption(
            "SelfTitle",
            "称号",
            () => config.SelfTitleEnabled,
            value => config.SelfTitleEnabled = value,
            () => config.SelfTitle,
            value => config.SelfTitle = value);

        DrawTextOption(
            "SelfFreeCompany",
            "部队简称",
            () => config.SelfFreeCompanyEnabled,
            value => config.SelfFreeCompanyEnabled = value,
            () => config.SelfFreeCompany,
            value => config.SelfFreeCompany = value);

        ImGui.Separator();
        ImGui.Text("其他玩家");

        DrawToggle(
            "将小队和团队成员的游戏名改为职业名（同职业按顺序编号）",
            () => config.PartyJobNameEnabled,
            value => config.PartyJobNameEnabled = value);

        DrawToggle(
            "将其他玩家（非小队/团队）的游戏名改为职业名",
            () => config.OtherJobNameEnabled,
            value => config.OtherJobNameEnabled = value);

        DrawToggle(
            "使无法获知职业的远距离玩家显示为“匿名玩家N”",
            () => config.AnonymizeDistantChatEnabled,
            value => config.AnonymizeDistantChatEnabled = value);

        DrawToggle(
            "允许名字后面紧跟汉字时也被替换（中文系统消息需要）",
            () => config.AllowCjkAdjacentNames,
            value => config.AllowCjkAdjacentNames = value);

        ImGui.Separator();
        ImGui.Text("调试");

        DrawToggle(
            "输出诊断日志（排查名字没有被替换的消息时使用）",
            () => config.DebugChatDiagnostics,
            value => config.DebugChatDiagnostics = value);

        ImGui.Separator();
        ImGui.TextDisabled("说明：");
        ImGui.TextWrapped("· 只改变本机显示，不影响他人，也不影响组队、密语、玩家链接等交互。");
        ImGui.TextWrapped("· 聊天只对新收到的消息生效，无法追溯历史消息。");
        ImGui.TextWrapped("· 处于上面两个「改为职业名」范围内、但距离太远读不到职业的玩家，勾选匿名后名字会显示为“匿名玩家N”（铭牌、目标栏、小队列表、聊天框一致）。");
        ImGui.TextWrapped("· 自定义自己的游戏名/称号/部队简称时，输入框留空表示：游戏名改为职业名，称号与部队简称直接隐藏。");
        ImGui.TextWrapped("· 开启上面两个「改为职业名」开关后，对应玩家的头顶铭牌与目标栏的称号、部队简称会被一并隐藏（即使其职业读不出来）；两个开关都关闭时全部保持游戏原样。");
        ImGui.TextWrapped("· 自定义游戏名可超过原生 6 个中文字符的限制。");
    }

    private void DrawTextOption(
        string id,
        string label,
        Func<bool> getEnabled,
        Action<bool> setEnabled,
        Func<string> getValue,
        Action<string> setValue)
    {
        var enabled = getEnabled();
        if (ImGui.Checkbox(label + "###" + id + "Enabled", ref enabled))
        {
            setEnabled(enabled);
            saveAndRebuild();
        }

        ImGui.SameLine();
        ImGui.SetNextItemWidth(320);
        var value = getValue();
        if (ImGui.InputText("##" + id + "Value", ref value, TextBufferLength))
        {
            setValue(value);
            saveAndRebuild();
        }
    }

    private void DrawToggle(string label, Func<bool> getValue, Action<bool> setValue)
    {
        var value = getValue();
        if (ImGui.Checkbox(label, ref value))
        {
            setValue(value);
            saveAndRebuild();
        }
    }
}
