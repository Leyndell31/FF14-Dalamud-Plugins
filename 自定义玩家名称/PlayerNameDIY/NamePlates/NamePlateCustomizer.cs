using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.Gui.NamePlate;
using Dalamud.Plugin.Services;
using PlayerNameDIY.Configuration;
using PlayerNameDIY.Core;

namespace PlayerNameDIY.NamePlates;

/// <summary>
/// 通过 Dalamud 公开 API <see cref="INamePlateGui"/> 处理头顶铭牌：
/// 自己的姓名/称号/部队简称覆盖，以及隐藏其他玩家的称号和部队简称。
/// </summary>
public sealed class NamePlateCustomizer : IDisposable
{
    private static readonly TimeSpan WarningInterval = TimeSpan.FromSeconds(10);

    private readonly INamePlateGui namePlateGui;
    private readonly IPlayerState playerState;
    private readonly IPluginLog log;

    private PluginConfiguration config;
    private NameResolutionIndex index;
    private DateTime nextWarningAtUtc;
    private bool enabled;
    private bool disposed;

    public NamePlateCustomizer(
        INamePlateGui namePlateGui,
        IPlayerState playerState,
        PluginConfiguration config,
        NameResolutionIndex index,
        IPluginLog log)
    {
        this.namePlateGui = namePlateGui;
        this.playerState = playerState;
        this.config = config;
        this.index = index;
        this.log = log;
    }

    public bool IsEnabled => enabled;

    public void Enable()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (enabled)
        {
            return;
        }

        enabled = true;
        namePlateGui.OnDataUpdate += OnDataUpdate;
        namePlateGui.RequestRedraw();
    }

    public void Disable()
    {
        if (!enabled)
        {
            return;
        }

        namePlateGui.OnDataUpdate -= OnDataUpdate;
        enabled = false;
        namePlateGui.RequestRedraw();
    }

    public void Update(
        PluginConfiguration newConfig,
        NameResolutionIndex newIndex,
        bool requestRedraw = true)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        config = newConfig;
        index = newIndex;
        if (requestRedraw)
        {
            namePlateGui.RequestRedraw();
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        Disable();
        disposed = true;
    }

    private void OnDataUpdate(
        INamePlateUpdateContext context,
        IReadOnlyList<INamePlateUpdateHandler> handlers)
    {
        if (!enabled)
        {
            return;
        }

        foreach (var handler in handlers)
        {
            try
            {
                Apply(handler);
            }
            catch (Exception exception)
            {
                Warn(exception);
            }
        }
    }

    private void Apply(INamePlateUpdateHandler handler)
    {
        var player = handler.PlayerCharacter;
        if (player is null)
        {
            return;
        }

        var name = player.Name.TextValue;
        var worldId = player.HomeWorld.RowId;
        if (string.IsNullOrWhiteSpace(name) || worldId == 0)
        {
            return;
        }

        var isSelf = IsSelf(player);

        var decision = index.ResolveExact(name, worldId);
        if (decision.Replace)
        {
            handler.NameParts.Text = decision.Value;
        }
        else if (decision.Hide)
        {
            handler.RemoveName();
        }

        if (isSelf)
        {
            if (config.SelfTitleEnabled)
            {
                if (string.IsNullOrWhiteSpace(config.SelfTitle))
                {
                    // 勾选但输入框留空：直接隐藏称号（连两侧的《》一起去掉）。
                    handler.RemoveTitle();
                    handler.DisplayTitle = false;
                }
                else
                {
                    // 与游戏原生一致：称号显示在游戏名上方（前缀）。
                    handler.TitleParts.Text = config.SelfTitle;
                    handler.DisplayTitle = true;
                    handler.IsPrefixTitle = true;
                }
            }

            if (config.SelfFreeCompanyEnabled)
            {
                if (string.IsNullOrWhiteSpace(config.SelfFreeCompany))
                {
                    // 勾选但输入框留空：直接隐藏部队简称（连两侧的括号一起去掉）。
                    handler.RemoveFreeCompanyTag();
                }
                else
                {
                    handler.FreeCompanyTagParts.Text = config.SelfFreeCompany;
                }
            }
        }
        else
        {
            // 只看对应的开关是否打开：开关打开就隐藏称号与部队简称，
            // 即使该玩家的职业读不出来、名字没有真的被替换也一样。
            if (index.IsJobNameReplacementTarget(name, worldId))
            {
                handler.RemoveTitle();
                handler.DisplayTitle = false;
                handler.RemoveFreeCompanyTag();
            }
        }
    }

    private bool IsSelf(IPlayerCharacter player)
    {
        if (playerState.EntityId != 0 && player.EntityId == playerState.EntityId)
        {
            return true;
        }

        return player.HomeWorld.RowId == playerState.HomeWorld.RowId &&
               string.Equals(player.Name.TextValue, playerState.CharacterName, StringComparison.Ordinal);
    }

    private void Warn(Exception exception)
    {
        try
        {
            var now = DateTime.UtcNow;
            if (now < nextWarningAtUtc)
            {
                return;
            }

            nextWarningAtUtc = now + WarningInterval;
            log.Warning(exception, "自定义铭牌失败。");
        }
        catch
        {
            // 日志本身绝不能打断铭牌更新回调。
        }
    }
}
