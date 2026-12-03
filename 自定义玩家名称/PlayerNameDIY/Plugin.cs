using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using PlayerNameDIY.Configuration;
using PlayerNameDIY.Core;
using PlayerNameDIY.GlobalNames;
using PlayerNameDIY.NamePlates;
using PlayerNameDIY.PartyList;
using PlayerNameDIY.TargetInfo;
using PlayerNameDIY.Windows;

namespace PlayerNameDIY;

/// <summary>
/// 插件入口：负责配置、玩家快照/索引刷新以及各显示组件的生命周期。
/// </summary>
public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/pndiy";

    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMilliseconds(500);

    private readonly IFramework framework;
    private readonly IObjectTable objectTable;
    private readonly IPartyList partyList;
    private readonly IPlayerState playerState;
    private readonly IDataManager dataManager;
    private readonly ICommandManager commandManager;
    private readonly IDalamudPluginInterface pluginInterface;
    private readonly IPluginLog log;

    private readonly PluginConfiguration config;
    private readonly WindowSystem windowSystem = new("PlayerNameDIY");
    private readonly ConfigWindow configWindow;
    private readonly Dictionary<uint, string> jobNameCache = new();
    private readonly AnonymousNameAllocator anonymousNames = new();

    private readonly NamePlateCustomizer namePlateCustomizer;
    private readonly ChatNameRewriter chatNameRewriter;
    private readonly PartyListCustomizer partyListCustomizer;
    private readonly TargetInfoCustomizer targetInfoCustomizer;
    private readonly NativeTextHook? nativeTextHook;

    private readonly System.Action openConfigAction;

    private NameResolutionIndex index = NameResolutionIndex.Empty;
    private string lastSnapshotSignature = string.Empty;
    private bool configDirty = true;
    private bool componentsEnabled;
    private DateTime lastRefresh = DateTime.MinValue;
    private bool disposed;

    public Plugin(
        INamePlateGui namePlateGui,
        IChatGui chatGui,
        IGameInteropProvider gameInteropProvider,
        IAddonLifecycle addonLifecycle,
        IGameGui gameGui,
        IFramework framework,
        IObjectTable objectTable,
        IPartyList partyList,
        IPlayerState playerState,
        ITargetManager targetManager,
        IDataManager dataManager,
        ICommandManager commandManager,
        IDalamudPluginInterface pluginInterface,
        IPluginLog pluginLog)
    {
        this.framework = framework;
        this.objectTable = objectTable;
        this.partyList = partyList;
        this.playerState = playerState;
        this.dataManager = dataManager;
        this.commandManager = commandManager;
        this.pluginInterface = pluginInterface;
        log = pluginLog;

        config = pluginInterface.GetPluginConfig() as PluginConfiguration ?? new PluginConfiguration();
        if (config.Normalize())
        {
            pluginInterface.SavePluginConfig(config);
        }

        namePlateCustomizer = new NamePlateCustomizer(
            namePlateGui,
            playerState,
            config,
            index,
            pluginLog);
        chatNameRewriter = new ChatNameRewriter(chatGui, index, anonymousNames, pluginLog);
        partyListCustomizer = new PartyListCustomizer(
            addonLifecycle,
            gameGui,
            partyList,
            index,
            pluginLog);
        targetInfoCustomizer = new TargetInfoCustomizer(
            addonLifecycle,
            targetManager,
            playerState,
            config,
            index,
            pluginLog);

        try
        {
            nativeTextHook = new NativeTextHook(gameInteropProvider, index, pluginLog);
        }
        catch (Exception exception)
        {
            log.Error(exception, "初始化全局原生玩家名替换失败；铭牌、聊天与小队列表仍可独立工作。");
            nativeTextHook = null;
        }

        configWindow = new ConfigWindow(config, SaveAndRebuild);
        windowSystem.AddWindow(configWindow);

        openConfigAction = ToggleConfigWindow;
        pluginInterface.UiBuilder.Draw += windowSystem.Draw;
        pluginInterface.UiBuilder.OpenConfigUi += openConfigAction;
        pluginInterface.UiBuilder.OpenMainUi += openConfigAction;

        commandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "打开“自定义玩家名称”设置。",
        });

        framework.Update += OnFrameworkUpdate;

        log.Info("[PlayerNameDIY] 插件已加载（API 15）。");
    }

    public string Name => "PlayerNameDIY";

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;

        framework.Update -= OnFrameworkUpdate;
        commandManager.RemoveHandler(CommandName);
        pluginInterface.UiBuilder.Draw -= windowSystem.Draw;
        pluginInterface.UiBuilder.OpenConfigUi -= openConfigAction;
        pluginInterface.UiBuilder.OpenMainUi -= openConfigAction;
        windowSystem.RemoveAllWindows();

        try
        {
            chatNameRewriter.Dispose();
        }
        catch (Exception exception)
        {
            log.Error(exception, "释放聊天名替换失败。");
        }

        try
        {
            nativeTextHook?.Dispose();
        }
        catch (Exception exception)
        {
            log.Error(exception, "释放原生文本 Hook 失败。");
        }

        try
        {
            partyListCustomizer.Dispose();
        }
        catch (Exception exception)
        {
            log.Error(exception, "释放小队列表替换失败。");
        }

        try
        {
            targetInfoCustomizer.Dispose();
        }
        catch (Exception exception)
        {
            log.Error(exception, "释放目标栏部队简称替换失败。");
        }

        try
        {
            namePlateCustomizer.Dispose();
        }
        catch (Exception exception)
        {
            log.Error(exception, "释放铭牌替换失败。");
        }

        pluginInterface.SavePluginConfig(config);
        log.Info("[PlayerNameDIY] 插件已卸载。");
    }

    private void OnCommand(string command, string arguments) => ToggleConfigWindow();

    private void ToggleConfigWindow() => configWindow.Toggle();

    private void SaveAndRebuild()
    {
        config.Normalize();
        pluginInterface.SavePluginConfig(config);
        configDirty = true;
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        try
        {
            if (disposed)
            {
                return;
            }

            var now = DateTime.UtcNow;
            if (!configDirty && now - lastRefresh < RefreshInterval)
            {
                return;
            }

            lastRefresh = now;
            RebuildIfNeeded();
        }
        catch (Exception exception)
        {
            log.Error(exception, "[PlayerNameDIY] 更新异常。");
        }
    }

    private void RebuildIfNeeded()
    {
        var snapshot = PlayerSnapshot.Build(playerState, objectTable, partyList);
        if (!configDirty && snapshot.Signature == lastSnapshotSignature)
        {
            ApplyEnabledState();
            return;
        }

        index = NameResolutionIndex.Build(config, snapshot, ResolveJobName, anonymousNames);
        lastSnapshotSignature = snapshot.Signature;
        configDirty = false;

        namePlateCustomizer.Update(config, index);
        chatNameRewriter.Update(
            index,
            config.AnonymizeDistantChatEnabled,
            config.DebugChatDiagnostics,
            playerState.CharacterName);
        partyListCustomizer.Update(index);
        targetInfoCustomizer.Update(config, index);
        nativeTextHook?.UpdateIndex(index);
        nativeTextHook?.UpdateDiagnostics(config.DebugChatDiagnostics, playerState.CharacterName);

        if (config.DebugChatDiagnostics)
        {
            LogIndexDiagnostics(snapshot);
        }

        ApplyEnabledState();
    }

    /// <summary>诊断：输出当前索引里自己和所有候选项的决定，用于排查“名字没有被替换”。</summary>
    private void LogIndexDiagnostics(PlayerSnapshot snapshot)
    {
        try
        {
            var selfName = playerState.CharacterName;
            var selfWorld = playerState.HomeWorld.RowId;
            var selfDecision = index.ResolveExact(selfName, selfWorld);
            log.Info(
                $"[PlayerNameDIY][诊断] 索引: 快照玩家={snapshot.Entries.Count}, 精确映射={index.Count}, " +
                $"自己=\"{selfName}\"@{selfWorld}, 已知={index.IsKnown(selfName, selfWorld)}, " +
                $"决定={NameResolutionIndex.Describe(selfDecision)}, 候选项=[{index.DescribeCandidates()}]");
        }
        catch (Exception exception)
        {
            log.Debug(exception, "输出索引诊断失败。");
        }
    }

    private void ApplyEnabledState()
    {
        var shouldEnable = config.Enabled;
        if (shouldEnable == componentsEnabled)
        {
            return;
        }

        componentsEnabled = shouldEnable;
        if (shouldEnable)
        {
            // 全局兜底 Hook 优先启用，避免其它组件初始化异常时被连带跳过。
            TryComponentAction(() => nativeTextHook?.Enable(), "启用全局原生玩家名替换失败。");
            TryComponentAction(namePlateCustomizer.Enable, "启用铭牌替换失败。");
            TryComponentAction(chatNameRewriter.Enable, "启用聊天名替换失败。");
            TryComponentAction(partyListCustomizer.Enable, "启用小队列表替换失败。");
            TryComponentAction(targetInfoCustomizer.Enable, "启用目标栏部队简称替换失败。");
        }
        else
        {
            TryComponentAction(chatNameRewriter.Disable, "停用聊天名替换失败。");
            TryComponentAction(() => nativeTextHook?.Disable(), "停用全局原生玩家名替换失败。");
            TryComponentAction(targetInfoCustomizer.Disable, "停用目标栏部队简称替换失败。");
            TryComponentAction(partyListCustomizer.Disable, "停用小队列表替换失败。");
            TryComponentAction(namePlateCustomizer.Disable, "停用铭牌替换失败。");
        }
    }

    private void TryComponentAction(System.Action action, string message)
    {
        try
        {
            action();
        }
        catch (Exception exception)
        {
            log.Error(exception, message);
        }
    }

    private string ResolveJobName(uint jobId)
    {
        if (jobId == 0)
        {
            return string.Empty;
        }

        if (jobNameCache.TryGetValue(jobId, out var cached))
        {
            return cached;
        }

        string name;
        try
        {
            var sheet = dataManager.GetExcelSheet<ClassJob>();
            var job = sheet.GetRowOrDefault(jobId);
            name = job is { } value ? value.Name.ExtractText() : string.Empty;
        }
        catch (Exception exception)
        {
            log.Debug(exception, "读取职业名称失败。");
            name = string.Empty;
        }

        if (!string.IsNullOrWhiteSpace(name))
        {
            jobNameCache[jobId] = name;
        }

        return name;
    }
}
