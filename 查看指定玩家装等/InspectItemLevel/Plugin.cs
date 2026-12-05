using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace InspectItemLevel;

/// <summary>插件入口：在“检视”界面叠加显示目标玩家的平均品级。</summary>
public sealed class Plugin : IDalamudPlugin
{
    internal const string CommandName = "/inspectil";
    internal const string CommandNameCn = "/装等";

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ICommandManager commandManager;
    private readonly IPluginLog log;
    private readonly PluginConfiguration configuration;
    private readonly InspectOverlay overlay;
    private readonly ConfigWindow configWindow;

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        IGameGui gameGui,
        ICommandManager commandManager,
        ITextureProvider textureProvider,
        IPluginLog pluginLog)
    {
        this.pluginInterface = pluginInterface;
        this.commandManager = commandManager;
        this.log = pluginLog;

        this.configuration = pluginInterface.GetPluginConfig() as PluginConfiguration ?? new PluginConfiguration();
        this.overlay = new InspectOverlay(gameGui, pluginLog, this.configuration, pluginInterface, textureProvider);
        this.configWindow = new ConfigWindow(this.configuration, pluginInterface, pluginLog);

        pluginInterface.UiBuilder.Draw += this.OnDraw;
        pluginInterface.UiBuilder.OpenConfigUi += this.OnOpenConfigUi;

        var commandInfo = new CommandInfo(this.OnCommand)
        {
            HelpMessage = "查看指定玩家装等：/inspectil 打开设置；/inspectil dump 输出诊断；/inspectil on|off 开关显示。",
        };

        commandManager.AddHandler(CommandName, commandInfo);
        commandManager.AddHandler(CommandNameCn, commandInfo);

        log.Info($"[InspectItemLevel] 插件已加载（API 15），显示位置=({this.configuration.OffsetX:F0},{this.configuration.OffsetY:F0}) 字号={this.configuration.FontSize:F0}");
    }

    public string Name => "InspectItemLevel";

    public void Dispose()
    {
        try
        {
            this.pluginInterface.UiBuilder.Draw -= this.OnDraw;
            this.pluginInterface.UiBuilder.OpenConfigUi -= this.OnOpenConfigUi;
        }
        catch (Exception exception)
        {
            this.log.Error(exception, "[InspectItemLevel] 取消界面绘制订阅失败。");
        }

        try
        {
            this.commandManager.RemoveHandler(CommandName);
            this.commandManager.RemoveHandler(CommandNameCn);
        }
        catch (Exception exception)
        {
            this.log.Error(exception, "[InspectItemLevel] 移除命令失败。");
        }

        try
        {
            this.overlay.Dispose();
        }
        catch (Exception exception)
        {
            this.log.Error(exception, "[InspectItemLevel] 释放图标/字体失败。");
        }

        this.log.Info("[InspectItemLevel] 插件已卸载。");
    }

    private void OnOpenConfigUi()
    {
        this.configWindow.IsOpen = true;
    }

    private void OnDraw()
    {
        try
        {
            this.overlay.Draw();
            this.configWindow.Draw();
        }
        catch (Exception exception)
        {
            this.log.Error(exception, "[InspectItemLevel] 绘制异常。");
        }
    }

    private void OnCommand(string command, string arguments)
    {
        try
        {
            var trimmed = arguments.Trim();

            if (trimmed.Length == 0)
            {
                this.configWindow.Toggle();
                return;
            }

            if (trimmed.Equals("dump", StringComparison.OrdinalIgnoreCase))
            {
                this.overlay.Dump();
                return;
            }

            if (trimmed.Equals("on", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("off", StringComparison.OrdinalIgnoreCase))
            {
                this.configuration.Enabled = trimmed.Equals("on", StringComparison.OrdinalIgnoreCase);
                this.pluginInterface.SavePluginConfig(this.configuration);
                this.log.Info($"[InspectItemLevel] 显示装等：{(this.configuration.Enabled ? "开" : "关")}");
                return;
            }

            this.log.Info("[InspectItemLevel] 可用命令：/inspectil（设置） | /inspectil dump | /inspectil on | /inspectil off");
        }
        catch (Exception exception)
        {
            this.log.Error(exception, "[InspectItemLevel] 命令执行失败。");
        }
    }
}
