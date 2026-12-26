using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using PartyListOptimization.Core;
using System.Numerics;

namespace PartyListOptimization;

/// <summary>
/// 插件入口：让跨服小队列表的队员行可以点击。
/// </summary>
public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/plopt";

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly IFramework framework;
    private readonly ICommandManager commandManager;
    private readonly IGameGui gameGui;
    private readonly IPlayerState playerState;
    private readonly IPluginLog log;
    private readonly PluginConfiguration configuration;
    private readonly PartyListInteraction interaction;

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        IFramework framework,
        IGameGui gameGui,
        IObjectTable objectTable,
        ITargetManager targetManager,
        IPlayerState playerState,
        ICommandManager commandManager,
        IPluginLog pluginLog)
    {
        this.pluginInterface = pluginInterface;
        this.framework = framework;
        this.commandManager = commandManager;
        this.gameGui = gameGui;
        this.playerState = playerState;
        log = pluginLog;

        configuration = pluginInterface.GetPluginConfig() as PluginConfiguration ?? new PluginConfiguration();

        interaction = new PartyListInteraction(
            gameGui,
            objectTable,
            targetManager,
            playerState,
            pluginLog)
        {
            Offset = new Vector2(configuration.OffsetX, configuration.OffsetY),
        };

        pluginInterface.UiBuilder.Draw += interaction.DrawOverlay;
        framework.Update += OnFrameworkUpdate;

        commandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "跨服小队列表优化：/plopt dump 诊断，/plopt debug 描边，/plopt offset <x> <y> 校准，/plopt probe 原生命中探测。",
        });

        log.Info(
            $"[PartyListOptimization] 插件已加载（API 15）。坐标偏移=({configuration.OffsetX:F0},{configuration.OffsetY:F0})");
    }

    public string Name => "PartyListOptimization";

    public void Dispose()
    {
        try
        {
            framework.Update -= OnFrameworkUpdate;
        }
        catch (Exception exception)
        {
            log.Error(exception, "[PartyListOptimization] 取消 Framework 订阅失败。");
        }

        try
        {
            pluginInterface.UiBuilder.Draw -= interaction.DrawOverlay;
        }
        catch (Exception exception)
        {
            log.Error(exception, "[PartyListOptimization] 取消绘制订阅失败。");
        }

        try
        {
            commandManager.RemoveHandler(CommandName);
        }
        catch (Exception exception)
        {
            log.Error(exception, "[PartyListOptimization] 移除命令失败。");
        }

        log.Info("[PartyListOptimization] 插件已卸载。");
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        try
        {
            interaction.Update();
        }
        catch (Exception exception)
        {
            log.Error(exception, "[PartyListOptimization] 更新异常。");
        }
    }

    private void OnCommand(string command, string arguments)
    {
        try
        {
            var trimmed = arguments.Trim();
            if (trimmed.Equals("dump", StringComparison.OrdinalIgnoreCase))
            {
                PartyListDiagnostics.Dump(gameGui, playerState, log);
                return;
            }

            if (trimmed.Equals("debug", StringComparison.OrdinalIgnoreCase))
            {
                interaction.Debug = !interaction.Debug;
                log.Info($"[PartyListOptimization] 可点击区域描边：{(interaction.Debug ? "开" : "关")}");
                return;
            }

            if (trimmed.StartsWith("offset", StringComparison.OrdinalIgnoreCase))
            {
                HandleOffsetCommand(trimmed.Substring("offset".Length).Trim());
                return;
            }

            if (trimmed.StartsWith("click", StringComparison.OrdinalIgnoreCase))
            {
                HandleClickCommand(trimmed.Substring("click".Length).Trim());
                return;
            }

            if (trimmed.Equals("probe", StringComparison.OrdinalIgnoreCase))
            {
                interaction.ProbeNativeHit(string.Empty);
                return;
            }

            if (trimmed.StartsWith("probe", StringComparison.OrdinalIgnoreCase))
            {
                interaction.ProbeNativeHit(trimmed.Substring("probe".Length).Trim());
                return;
            }

            log.Info(
                "[PartyListOptimization] 可用命令：/plopt dump | /plopt debug | /plopt offset <x> <y> | /plopt click <行> <按键> | /plopt probe");
        }
        catch (Exception exception)
        {
            log.Error(exception, "[PartyListOptimization] 命令执行失败。");
        }
    }

    private void HandleOffsetCommand(string arguments)
    {
        if (arguments.Length == 0)
        {
            log.Info(
                $"[PartyListOptimization] 当前坐标偏移 = ({interaction.Offset.X:F0}, {interaction.Offset.Y:F0})。" +
                "用法：/plopt offset <x> <y>");
            return;
        }

        var parts = arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 ||
            !float.TryParse(parts[0], out var x) ||
            !float.TryParse(parts[1], out var y))
        {
            log.Info("[PartyListOptimization] 用法：/plopt offset <x> <y>（例如 /plopt offset 12 10）");
            return;
        }

        interaction.Offset = new Vector2(x, y);
        configuration.OffsetX = x;
        configuration.OffsetY = y;
        pluginInterface.SavePluginConfig(configuration);
        log.Info($"[PartyListOptimization] 坐标偏移已设为 ({x:F0}, {y:F0}) 并保存。");
    }

    /// <summary>/plopt click &lt;行&gt; &lt;按键&gt;：手动触发一次动作，用来区分"点击检测坏了"还是"动作逻辑坏了"。</summary>
    private void HandleClickCommand(string arguments)
    {
        var parts = arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 ||
            !int.TryParse(parts[0], out var slot) ||
            !byte.TryParse(parts[1], out var button))
        {
            log.Info("[PartyListOptimization] 用法：/plopt click <行> <按键>（按键 0=左键 1=右键，例如 /plopt click 1 0）");
            return;
        }

        interaction.TriggerAction(slot, button);
    }
}
