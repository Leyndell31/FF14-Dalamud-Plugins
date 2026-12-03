using System.Text;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Arrays;
using PlayerNameDIY.Core;
using PlayerNameDIY.GlobalNames;

namespace PlayerNameDIY.PartyList;

/// <summary>
/// 把小队列表（_PartyList）中的名字替换为"职业名+编号"。
/// 槽位到队员的映射使用 PartyListNumberArray 的 DisplayRow / EntityId，
/// 避免小队列表排序与队伍索引不一致时把名字安错人。
/// 只在一个生命周期回调内短暂使用原生指针。
/// </summary>
public sealed unsafe class PartyListCustomizer : IDisposable
{
    private const string AddonName = "_PartyList";
    private const int MaximumPartySlots = 8;
    private const uint InvalidEntityId = 0xE000_0000;

    private static readonly TimeSpan WarningInterval = TimeSpan.FromSeconds(10);

    private readonly IAddonLifecycle addonLifecycle;
    private readonly IGameGui gameGui;
    private readonly IPartyList partyList;
    private readonly IPluginLog log;
    private readonly SlotState[] slotStates = Enumerable
        .Range(0, MaximumPartySlots)
        .Select(static _ => new SlotState())
        .ToArray();

    private NameResolutionIndex index;
    private DateTime nextWarningAtUtc;
    private bool preDrawRegistered;
    private bool postDrawRegistered;
    private bool preFinalizeRegistered;
    private bool enabled;
    private bool disposed;

    public PartyListCustomizer(
        IAddonLifecycle addonLifecycle,
        IGameGui gameGui,
        IPartyList partyList,
        NameResolutionIndex index,
        IPluginLog log)
    {
        this.addonLifecycle = addonLifecycle;
        this.gameGui = gameGui;
        this.partyList = partyList;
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

        RegisterMissingListeners();
        enabled = true;
        RefreshCurrentAddon();
    }

    public void Disable()
    {
        if (!enabled && !HasRegisteredListeners)
        {
            ClearStates();
            return;
        }

        enabled = false;
        UnregisterListeners();
        RestoreCurrentAddon();
        ClearStates();
    }

    public void Update(NameResolutionIndex newIndex)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        index = newIndex ?? NameResolutionIndex.Empty;
        if (enabled)
        {
            RefreshCurrentAddon();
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

    private void OnLifecycle(AddonEvent eventType, AddonArgs args)
    {
        if (eventType == AddonEvent.PreFinalize)
        {
            ClearStates();
            return;
        }

        if (args.Addon.IsNull || !args.Addon.IsReady)
        {
            if (eventType == AddonEvent.PostDraw)
            {
                ClearStates();
            }

            return;
        }

        try
        {
            var addon = (AddonPartyList*)args.Addon.Address;
            if (eventType == AddonEvent.PostDraw)
            {
                RestoreOwnedSlots(addon);
            }
            else if (enabled)
            {
                Apply(addon);
            }
        }
        catch (Exception exception)
        {
            Warn(exception);
        }
    }

    private void Apply(AddonPartyList* addon)
    {
        if (addon == null || !addon->AtkUnitBase.IsReady)
        {
            return;
        }

        var members = addon->PartyMembers;
        var numberArray = PartyListNumberArray.Instance();
        var slotCount = Math.Min(MaximumPartySlots, members.Length);
        for (var slot = 0; slot < slotCount; slot++)
        {
            RestoreOwnedSlot(addon, slot);

            var node = members[slot].Name;
            if (node == null)
            {
                continue;
            }

            var original = node->NodeText.AsSpan();
            if (original.IsEmpty || original.Length > NativeTextBuffer.MaximumEncodedByteCount)
            {
                continue;
            }

            var dataIndex = ResolveDataIndex(slot, members[slot].DisplayRow, numberArray);
            var entityId = TryGetEntityId(numberArray, dataIndex);

            var replacement = ResolveReplacement(entityId, original);
            if (replacement is null || replacement.Length == 0)
            {
                continue;
            }

            var state = slotStates[slot];
            state.Original = original.ToArray();
            state.LastApplied = replacement;
            state.HasValue = true;

            NativeTextHook.SetTextWithoutRewrite(node, replacement);
            if (!node->NodeText.AsSpan().SequenceEqual(replacement))
            {
                state.Clear();
            }
        }
    }

    /// <summary>
    /// 优先用 EntityId 精确定位队员；跨服队员不在同一区域时
    /// <see cref="PartyListNumberArray"/> 里没有他们的数据，此时退回到按节点文本内容解析。
    /// 小队列表的文本节点只在队伍变化时被游戏写入一次，所以这条兜底路径必须每帧重试。
    /// </summary>
    private byte[]? ResolveReplacement(uint entityId, ReadOnlySpan<byte> original)
    {
        if (TryResolveIdentity(entityId, out var name, out var worldId))
        {
            var decision = index.ResolveExact(name, worldId);
            return decision.Replace ? Encoding.UTF8.GetBytes(decision.Value) : null;
        }

        return TryRewriteNodeText(original);
    }

    /// <summary>按节点当前文本内容做无上下文替换（支持纯文本与玩家链接）。</summary>
    private byte[]? TryRewriteNodeText(ReadOnlySpan<byte> original)
    {
        try
        {
            var parsed = SeString.Parse(original);
            return SeStringRewriter.TryRewrite(parsed, index, index.ResolveExact, out var rewritten)
                ? rewritten.Encode()
                : null;
        }
        catch (Exception exception)
        {
            Warn(exception);
            return null;
        }
    }

    /// <summary>用 EntityId 在 IPartyList 里精确定位队员。</summary>
    private bool TryResolveIdentity(uint entityId, out string name, out uint worldId)
    {
        name = string.Empty;
        worldId = 0;
        if (!IsUsableEntityId(entityId))
        {
            return false;
        }

        foreach (var member in partyList)
        {
            if (member.EntityId != entityId)
            {
                continue;
            }

            var memberName = member.Name.TextValue;
            var memberWorld = member.World.RowId;
            if (string.IsNullOrWhiteSpace(memberName) || memberWorld == 0)
            {
                return false;
            }

            name = memberName;
            worldId = memberWorld;
            return true;
        }

        return false;
    }

    /// <summary>
    /// 把 addon 槽位映射到 PartyListNumberArray 的数据下标（小队列表可能被重新排序）。
    /// </summary>
    private static int ResolveDataIndex(int nodeIndex, byte displayRow, PartyListNumberArray* numberArray)
    {
        if (numberArray == null)
        {
            return -1;
        }

        var numberMembers = numberArray->PartyMembers;
        var activeCount = Math.Clamp(
            numberArray->PartyListCount,
            0,
            Math.Min(MaximumPartySlots, numberMembers.Length));

        if (nodeIndex < activeCount &&
            unchecked((byte)numberMembers[nodeIndex].DisplayRow) == displayRow)
        {
            return nodeIndex;
        }

        var matchedIndex = -1;
        for (var index = 0; index < activeCount; index++)
        {
            if (unchecked((byte)numberMembers[index].DisplayRow) != displayRow)
            {
                continue;
            }

            if (matchedIndex >= 0)
            {
                return -1;
            }

            matchedIndex = index;
        }

        return matchedIndex;
    }

    private static uint TryGetEntityId(PartyListNumberArray* numberArray, int dataIndex)
    {
        if (numberArray == null || dataIndex < 0)
        {
            return 0;
        }

        var members = numberArray->PartyMembers;
        return (uint)dataIndex < (uint)members.Length
            ? members[dataIndex].EntityId
            : 0;
    }

    private static bool IsUsableEntityId(uint entityId) => entityId != 0 && entityId != InvalidEntityId;

    private void RestoreCurrentAddon()
    {
        var addon = gameGui.GetAddonByName<AddonPartyList>(AddonName);
        if (addon != null && addon->AtkUnitBase.IsReady)
        {
            RestoreOwnedSlots(addon);
        }
    }

    private void RefreshCurrentAddon()
    {
        var addon = gameGui.GetAddonByName<AddonPartyList>(AddonName);
        if (addon != null && addon->AtkUnitBase.IsReady)
        {
            Apply(addon);
        }
    }

    private void RestoreOwnedSlots(AddonPartyList* addon)
    {
        if (addon == null || !addon->AtkUnitBase.IsReady)
        {
            return;
        }

        for (var slot = 0; slot < MaximumPartySlots; slot++)
        {
            RestoreOwnedSlot(addon, slot);
        }
    }

    private void RestoreOwnedSlot(AddonPartyList* addon, int slot)
    {
        var state = slotStates[slot];
        if (!state.HasValue)
        {
            return;
        }

        try
        {
            var members = addon->PartyMembers;
            if ((uint)slot >= (uint)members.Length)
            {
                return;
            }

            var node = members[slot].Name;
            if (node != null && node->NodeText.AsSpan().SequenceEqual(state.LastApplied))
            {
                NativeTextHook.SetTextWithoutRewrite(node, state.Original);
            }
        }
        finally
        {
            state.Clear();
        }
    }

    private bool HasRegisteredListeners =>
        preDrawRegistered || postDrawRegistered || preFinalizeRegistered;

    private void RegisterMissingListeners()
    {
        if (!preDrawRegistered)
        {
            addonLifecycle.RegisterListener(AddonEvent.PreDraw, AddonName, OnLifecycle);
            preDrawRegistered = true;
        }

        if (!postDrawRegistered)
        {
            addonLifecycle.RegisterListener(AddonEvent.PostDraw, AddonName, OnLifecycle);
            postDrawRegistered = true;
        }

        if (!preFinalizeRegistered)
        {
            addonLifecycle.RegisterListener(AddonEvent.PreFinalize, AddonName, OnLifecycle);
            preFinalizeRegistered = true;
        }
    }

    private void UnregisterListeners()
    {
        if (preFinalizeRegistered)
        {
            addonLifecycle.UnregisterListener(AddonEvent.PreFinalize, AddonName, OnLifecycle);
            preFinalizeRegistered = false;
        }

        if (postDrawRegistered)
        {
            addonLifecycle.UnregisterListener(AddonEvent.PostDraw, AddonName, OnLifecycle);
            postDrawRegistered = false;
        }

        if (preDrawRegistered)
        {
            addonLifecycle.UnregisterListener(AddonEvent.PreDraw, AddonName, OnLifecycle);
            preDrawRegistered = false;
        }
    }

    private void ClearStates()
    {
        foreach (var state in slotStates)
        {
            state.Clear();
        }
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
            log.Warning(exception, "自定义小队列表失败。");
        }
        catch
        {
            // 日志本身绝不能打断 Addon 回调。
        }
    }

    private sealed class SlotState
    {
        public byte[] Original { get; set; } = [];

        public byte[] LastApplied { get; set; } = [];

        public bool HasValue { get; set; }

        public void Clear()
        {
            Original = [];
            LastApplied = [];
            HasValue = false;
        }
    }
}
