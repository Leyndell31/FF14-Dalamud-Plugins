using System.Text;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using PlayerNameDIY.Configuration;
using PlayerNameDIY.Core;

namespace PlayerNameDIY.TargetInfo;

/// <summary>
/// 处理目标栏（硬选中 / 软选中 / 焦点目标）里的部队简称。
/// 部队简称不是玩家名，不在全局姓名索引里，因此必须单独处理这几个 addon。
/// 策略与铭牌一致：自己按配置替换，其他玩家隐藏。
/// </summary>
public sealed unsafe class TargetInfoCustomizer : IDisposable
{
    private const string TargetInfoAddon = "_TargetInfo";
    private const string TargetInfoMainTargetAddon = "_TargetInfoMainTarget";
    private const string FocusTargetAddon = "_FocusTargetInfo";

    // 游戏里部队简称显示为 " «FC»"（空格 + «»）；称号用的是 《》。
    private static readonly byte[] OpenQuote = Encoding.UTF8.GetBytes("\u00AB");
    private static readonly byte[] CloseQuote = Encoding.UTF8.GetBytes("\u00BB");
    private static readonly byte[] Space = Encoding.UTF8.GetBytes(" ");

    private readonly IAddonLifecycle addonLifecycle;
    private readonly ITargetManager targetManager;
    private readonly IPlayerState playerState;
    private readonly IPluginLog log;

    private PluginConfiguration config;
    private NameResolutionIndex index;
    private bool enabled;
    private bool disposed;

    public TargetInfoCustomizer(
        IAddonLifecycle addonLifecycle,
        ITargetManager targetManager,
        IPlayerState playerState,
        PluginConfiguration config,
        NameResolutionIndex index,
        IPluginLog log)
    {
        this.addonLifecycle = addonLifecycle;
        this.targetManager = targetManager;
        this.playerState = playerState;
        this.config = config;
        this.index = index ?? NameResolutionIndex.Empty;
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

        addonLifecycle.RegisterListener(AddonEvent.PreUpdate, TargetInfoAddon, OnTargetInfoPreUpdate);
        addonLifecycle.RegisterListener(AddonEvent.PreUpdate, TargetInfoMainTargetAddon, OnTargetInfoMainTargetPreUpdate);
        addonLifecycle.RegisterListener(AddonEvent.PreUpdate, FocusTargetAddon, OnFocusTargetPreUpdate);
        enabled = true;
    }

    public void Disable()
    {
        if (!enabled)
        {
            return;
        }

        enabled = false;
        addonLifecycle.UnregisterListener(AddonEvent.PreUpdate, TargetInfoAddon, OnTargetInfoPreUpdate);
        addonLifecycle.UnregisterListener(AddonEvent.PreUpdate, TargetInfoMainTargetAddon, OnTargetInfoMainTargetPreUpdate);
        addonLifecycle.UnregisterListener(AddonEvent.PreUpdate, FocusTargetAddon, OnFocusTargetPreUpdate);
    }

    public void Update(PluginConfiguration newConfig, NameResolutionIndex newIndex)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        config = newConfig;
        index = newIndex ?? NameResolutionIndex.Empty;
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        try
        {
            Disable();
        }
        catch (Exception exception)
        {
            log.Warning(exception, "释放目标栏部队简称替换失败。");
        }

        disposed = true;
    }

    private void OnTargetInfoPreUpdate(AddonEvent eventType, AddonArgs args) =>
        Handle(args, useFocusTarget: false);

    private void OnTargetInfoMainTargetPreUpdate(AddonEvent eventType, AddonArgs args) =>
        Handle(args, useFocusTarget: false);

    private void OnFocusTargetPreUpdate(AddonEvent eventType, AddonArgs args) =>
        Handle(args, useFocusTarget: true);

    private void Handle(AddonArgs args, bool useFocusTarget)
    {
        if (!enabled)
        {
            return;
        }

        try
        {
            if (args.Addon.IsNull || !args.Addon.IsReady)
            {
                return;
            }

            var addon = (AtkUnitBase*)args.Addon.Address;
            if (addon == null || !addon->IsVisible)
            {
                return;
            }

            // 软选中（手柄/鼠标悬停）时显示的是软目标，而不是硬目标；
            // 目标栏 addon 是同一个，所以这里把三种候选目标都考虑进来，
            // 用"节点里是否真的出现该简称"来决定谁生效。
            var targets = new List<FcTarget>(3);
            if (useFocusTarget)
            {
                AddTarget(targets, targetManager.FocusTarget);
            }
            else
            {
                AddTarget(targets, targetManager.Target);
                AddTarget(targets, targetManager.SoftTarget);
                AddTarget(targets, targetManager.MouseOverTarget);
            }

            if (targets.Count == 0)
            {
                return;
            }

            RewriteAddon(addon, targets);
        }
        catch (Exception exception)
        {
            log.Warning(exception, "自定义目标栏部队简称失败。");
        }
    }

    private void AddTarget(List<FcTarget> targets, IGameObject? gameObject)
    {
        if (gameObject is not IPlayerCharacter player)
        {
            return;
        }

        var realFc = player.CompanyTag?.TextValue;
        if (string.IsNullOrWhiteSpace(realFc))
        {
            return;
        }

        string newFc;
        if (IsSelf(player))
        {
            if (!config.SelfFreeCompanyEnabled)
            {
                return;
            }

            newFc = config.SelfFreeCompany ?? string.Empty;
        }
        else
        {
            // 与铭牌一致：只看对应的开关是否打开（即使名字没有真的被替换也隐藏）。
            if (!index.IsJobNameReplacementTarget(player.Name.TextValue, player.HomeWorld.RowId))
            {
                return;
            }

            newFc = string.Empty;
        }

        if (string.Equals(newFc, realFc, StringComparison.Ordinal))
        {
            return;
        }

        var realFcBytes = Encoding.UTF8.GetBytes(realFc);
        foreach (var existing in targets)
        {
            if (existing.RealFc.AsSpan().SequenceEqual(realFcBytes))
            {
                return;
            }
        }

        targets.Add(new FcTarget(realFcBytes, Encoding.UTF8.GetBytes(newFc)));
    }

    private static void RewriteAddon(AtkUnitBase* addon, List<FcTarget> targets)
    {
        var uldManager = &addon->UldManager;
        var nodeList = uldManager->NodeList;
        var count = uldManager->NodeListCount;
        if (nodeList == null || count == 0)
        {
            return;
        }

        for (var i = 0; i < count; i++)
        {
            var node = nodeList[i];
            if (node == null || node->Type != NodeType.Text)
            {
                continue;
            }

            var textNode = node->GetAsAtkTextNode();
            if (textNode == null)
            {
                continue;
            }

            // 先做一次零分配的字节预筛，只有确实含部队简称的节点才会被改写。
            var text = textNode->GetText().AsSpan();
            if (text.IsEmpty)
            {
                continue;
            }

            foreach (var target in targets)
            {
                if (text.IndexOf(target.RealFc) < 0)
                {
                    continue;
                }

                if (!TryBuildReplacement(text, target.RealFc, target.NewFc, out var replaced))
                {
                    continue;
                }

                SetNodeText(textNode, replaced);
                break;
            }
        }
    }

    /// <summary>
    /// 直接写入节点文本，不使用全局 Hook 的抑制标志，避免与全局替换互相干扰。
    /// </summary>
    private static void SetNodeText(AtkTextNode* node, ReadOnlySpan<byte> encoded)
    {
        if (node == null ||
            !NativeTextBuffer.TryCreateNullTerminatedBuffer(encoded, out var nullTerminated))
        {
            return;
        }

        fixed (byte* text = nullTerminated)
        {
            node->SetText(text);
            node->OriginalTextPointer = node->NodeText.StringPtr;
        }
    }

    private static bool TryBuildReplacement(
        ReadOnlySpan<byte> text,
        byte[] realFc,
        byte[] newFc,
        out byte[] result)
    {
        var bracketed = BuildBracketed(realFc);

        if (newFc.Length == 0)
        {
            // 隐藏：优先把"空格 + «FC»"整体去掉，避免留下多余空格或空括号。
            return ReplaceFirst(text, BuildSpaced(bracketed), [], out result) ||
                   ReplaceFirst(text, bracketed, [], out result) ||
                   ReplaceFirst(text, realFc, [], out result);
        }

        var newBracketed = BuildBracketed(newFc);
        return ReplaceFirst(text, bracketed, newBracketed, out result) ||
               ReplaceFirst(text, realFc, newFc, out result);
    }

    private static byte[] BuildBracketed(byte[] fc)
    {
        var result = new byte[OpenQuote.Length + fc.Length + CloseQuote.Length];
        OpenQuote.CopyTo(result, 0);
        fc.CopyTo(result, OpenQuote.Length);
        CloseQuote.CopyTo(result, OpenQuote.Length + fc.Length);
        return result;
    }

    private static byte[] BuildSpaced(byte[] value)
    {
        var result = new byte[Space.Length + value.Length];
        Space.CopyTo(result, 0);
        value.CopyTo(result, Space.Length);
        return result;
    }

    private static bool ReplaceFirst(
        ReadOnlySpan<byte> source,
        ReadOnlySpan<byte> search,
        ReadOnlySpan<byte> replacement,
        out byte[] result)
    {
        result = [];
        if (search.IsEmpty)
        {
            return false;
        }

        var index = source.IndexOf(search);
        if (index < 0)
        {
            return false;
        }

        var buffer = new byte[source.Length - search.Length + replacement.Length];
        source[..index].CopyTo(buffer);
        replacement.CopyTo(buffer.AsSpan(index));
        source[(index + search.Length)..].CopyTo(buffer.AsSpan(index + replacement.Length));
        result = buffer;
        return true;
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

    private readonly record struct FcTarget(byte[] RealFc, byte[] NewFc);
}
