using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System.Numerics;
using System.Text;

namespace PartyListOptimization.Core;

/// <summary>
/// 让跨服小队列表的队员行可以点击。
/// <para>
/// 背景：游戏自己的 _PartyList 只给"自己"那一行挂了鼠标事件，而且会把其它行的
/// RespondToMouse 标志清掉；强行补回来会让游戏自己的处理函数拿到无效队员数据并写坏内存（会崩）。
/// 所以这里完全不碰游戏内存和 ATK 事件，只在每帧读取行的碰撞矩形，
/// 自己判断鼠标点击落在哪一行，再执行对应动作。
/// </para>
/// </summary>
public sealed unsafe class PartyListInteraction
{
    private const string AddonName = "_PartyList";
    private const string CannotSelectMessage = "目标不在附近，无法选中";
    private const uint InvalidEntityId = 0xE000_0000;

    /// <summary>HudPartyMember 的完整大小。</summary>
    private const int HudPartyMemberSize = 0x28;

    private const int MaxRows = 8;

    private static readonly TimeSpan DuplicateClickWindow = TimeSpan.FromMilliseconds(500);

    private readonly IGameGui gameGui;
    private readonly IObjectTable objectTable;
    private readonly ITargetManager targetManager;
    private readonly IPlayerState playerState;
    private readonly IPluginLog log;

    private readonly int[] rowSlots = new int[MaxRows];
    private readonly Vector4[] rowRects = new Vector4[MaxRows];
    private readonly Vector4[] rowRawRects = new Vector4[MaxRows];

    private int lastHandledRow = -1;
    private byte lastHandledButton = byte.MaxValue;
    private long lastHandledTick;
    private long lastStateLogTick;
    private long lastMenuLogTick;
    private bool prevLeftDown;
    private bool prevRightDown;
    private bool ownedLeft;
    private bool ownedRight;
    private bool leftPressPending;
    private bool rightPressPending;
    private bool pointerCanCapture;
    private bool pointerOccluded;
    private string? nativeBlockerName;
    private string? nativeHitDiag;
    private nint pendingTargetAddress;
    private int pendingTargetPhase;
    private int pendingTargetFrames;
    private int reassertCount;

    public PartyListInteraction(
        IGameGui gameGui,
        IObjectTable objectTable,
        ITargetManager targetManager,
        IPlayerState playerState,
        IPluginLog log)
    {
        this.gameGui = gameGui;
        this.objectTable = objectTable;
        this.targetManager = targetManager;
        this.playerState = playerState;
        this.log = log;
    }

    /// <summary>开启后会在小队列表上画出可点击区域的描边，用于校准坐标。</summary>
    public bool Debug { get; set; }

    /// <summary>诊断日志，只有 /plopt debug 打开时才输出，避免平时刷日志。</summary>
    private void DebugLog(string message)
    {
        if (Debug)
        {
            log.Info(message);
        }
    }

    /// <summary>
    /// 坐标校准偏移。游戏节点的 ScreenX/ScreenY 与 ImGui 坐标空间存在一个固定偏移，
    /// 这里用 /plopt offset 手动校准，描边对齐后点击即可命中。
    /// </summary>
    public Vector2 Offset { get; set; } = Vector2.Zero;

    /// <summary>
    /// 在游戏处理输入之前调用：先看光标处是否被位于小队列表上方的原生 UI 接管，
    /// 没有时才把落在跨服队员行上的按键标记为"已被 UI 消费"。
    /// </summary>
    public void Update()
    {
        try
        {
            pointerCanCapture = false;
            pointerOccluded = false;
            nativeBlockerName = null;
            nativeHitDiag = null;

            var input = UIInputData.Instance();
            if (input == null)
            {
                ownedLeft = false;
                ownedRight = false;
                leftPressPending = false;
                rightPressPending = false;
                prevLeftDown = false;
                prevRightDown = false;
                return;
            }

            var cursor = input->CursorInputs;
            var held = cursor.MouseButtonHeldFlags;
            var pressed = cursor.MouseButtonPressedFlags;
            var leftDown = (held & MouseButtonFlags.LBUTTON) != 0;
            var rightDown = (held & MouseButtonFlags.RBUTTON) != 0;
            var leftPressed = (pressed & MouseButtonFlags.LBUTTON) != 0 || (leftDown && !prevLeftDown);
            var rightPressed = (pressed & MouseButtonFlags.RBUTTON) != 0 || (rightDown && !prevRightDown);
            prevLeftDown = leftDown;
            prevRightDown = rightDown;

            if (!leftDown)
            {
                ownedLeft = false;
                leftPressPending = false;
            }

            if (!rightDown)
            {
                ownedRight = false;
                rightPressPending = false;
            }

            // 从插件接管的区域开始的按住，整次点击都由插件负责；中途移到原生窗口上也不拆成两半。
            var ownedFilter = MouseButtonFlags.None;
            if (ownedLeft)
            {
                ownedFilter |= MouseButtonFlags.LBUTTON;
            }

            if (ownedRight)
            {
                ownedFilter |= MouseButtonFlags.RBUTTON;
            }

            if (ownedFilter != MouseButtonFlags.None)
            {
                input->FilterUICursorInputs(ownedFilter);
            }

            if (!CrossRealmParty.IsCrossWorldParty() || gameGui.GameUiHidden)
            {
                return;
            }

            if (IsGameContextMenuOpen() || IsHudLayoutMode())
            {
                return;
            }

            var addon = GetPartyListAddon();
            if (addon == null)
            {
                return;
            }

            var rowCount = BuildRows(addon);
            if (rowCount == 0 || IsCursorOverRow(cursor.PositionX, cursor.PositionY, rowCount) < 0)
            {
                return;
            }

            // 只读查询这个坐标真正命中的原生控件，不修改任何原生节点或事件。
            var mousePosition = ImGui.GetIO().MousePos;
            if (IsCoveredByNativeWindow(mousePosition, addon, out var blocker))
            {
                pointerOccluded = true;
                if (Debug && blocker != null)
                {
                    nativeBlockerName = blocker->NameString;
                }

                return;
            }

            if (Debug)
            {
                nativeHitDiag = DescribeNativeHit(mousePosition, addon);
            }

            if (leftPressed)
            {
                ownedLeft = true;
                leftPressPending = true;
            }

            if (rightPressed)
            {
                ownedRight = true;
                rightPressPending = true;
            }

            // 鼠标在别处按住再拖过队友行时，那次按住不属于插件。
            var hasForeignButtonHeld = (leftDown && !ownedLeft) || (rightDown && !ownedRight);
            pointerCanCapture = !hasForeignButtonHeld;

            var filter = MouseButtonFlags.None;
            if (ownedLeft)
            {
                filter |= MouseButtonFlags.LBUTTON;
            }

            if (ownedRight)
            {
                filter |= MouseButtonFlags.RBUTTON;
            }

            if ((held & (MouseButtonFlags.LBUTTON | MouseButtonFlags.RBUTTON)) == MouseButtonFlags.None)
            {
                filter |= MouseButtonFlags.LBUTTON | MouseButtonFlags.RBUTTON;
            }

            if (filter != MouseButtonFlags.None)
            {
                input->FilterUICursorInputs(filter);
            }
        }
        catch (Exception exception)
        {
            log.Error(exception, "[PartyListOptimization] 消费点击失败。");
        }
    }

    /// <summary>每帧由 UiBuilder.Draw 调用：只读取行矩形并判断点击，不写任何游戏内存。</summary>
    public void DrawOverlay()
    {
        try
        {
            if (!CrossRealmParty.IsCrossWorldParty() || gameGui.GameUiHidden)
            {
                return;
            }

            var addon = GetPartyListAddon();
            if (addon == null)
            {
                return;
            }

            var rowCount = BuildRows(addon);
            if (rowCount == 0)
            {
                return;
            }

            if (Debug)
            {
                var drawList = ImGui.GetForegroundDrawList();
                for (var i = 0; i < rowCount; i++)
                {
                    var rect = rowRects[i];
                    var min = new Vector2(rect.X, rect.Y);
                    var max = new Vector2(rect.X + rect.Z, rect.Y + rect.W);
                    drawList.AddRect(min, max, 0xFFFFFF00u, 0f, ImDrawFlags.None, 2f);
                }
            }

            var io = ImGui.GetIO();

            UpdatePendingTarget();

            // 游戏右键菜单开着时不要接管点击，否则点菜单项会同时触发我们的动作（点击穿透）。
            // HUD 布局模式下也要放行，否则玩家拖不动小队列表。
            if (IsGameContextMenuOpen() || IsHudLayoutMode())
            {
                var nowMenu = Environment.TickCount64;
                if (nowMenu - lastMenuLogTick >= 2000)
                {
                    lastMenuLogTick = nowMenu;
                    DebugLog("[PartyListOptimization][调试] 游戏弹窗/布局模式打开，本次不接管点击。");
                }

                return;
            }

            // 跨服小队列表这块区域在游戏里是"可穿透"的：点它会落到世界里的对象上，
            // 游戏因此会选中/清空目标，把我们刚设的选中顶掉。
            // 这里用 ImGui 在这几行上盖一个不可见窗口，把游戏的鼠标输入挡在外面。
            var minX = float.MaxValue;
            var minY = float.MaxValue;
            var maxX = float.MinValue;
            var maxY = float.MinValue;
            for (var i = 0; i < rowCount; i++)
            {
                var rect = rowRects[i];
                minX = Math.Min(minX, rect.X);
                minY = Math.Min(minY, rect.Y);
                maxX = Math.Max(maxX, rect.X + rect.Z);
                maxY = Math.Max(maxY, rect.Y + rect.W);
            }

            var blockWidth = maxX - minX;
            var blockHeight = maxY - minY;

            var blockedLeft = false;
            var blockedRight = false;
            if (pointerCanCapture && blockWidth > 0 && blockHeight > 0)
            {
                ImGui.SetNextWindowPos(new Vector2(minX, minY));
                ImGui.SetNextWindowSize(new Vector2(blockWidth, blockHeight));
                ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
                ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);

                const ImGuiWindowFlags BlockFlags = ImGuiWindowFlags.NoDecoration
                                                    | ImGuiWindowFlags.NoBackground
                                                    | ImGuiWindowFlags.NoSavedSettings
                                                    | ImGuiWindowFlags.NoMove
                                                    | ImGuiWindowFlags.NoResize
                                                    | ImGuiWindowFlags.NoCollapse
                                                    | ImGuiWindowFlags.NoNav
                                                    | ImGuiWindowFlags.NoScrollbar
                                                    | ImGuiWindowFlags.NoScrollWithMouse
                                                    | ImGuiWindowFlags.NoBringToFrontOnFocus
                                                    | ImGuiWindowFlags.NoFocusOnAppearing;

                if (ImGui.Begin("##plopt_blocker", BlockFlags))
                {
                    ImGui.InvisibleButton("##plopt_hit", new Vector2(blockWidth, blockHeight));
                    blockedLeft = ImGui.IsItemClicked(ImGuiMouseButton.Left);
                    blockedRight = ImGui.IsItemClicked(ImGuiMouseButton.Right);
                }

                ImGui.End();
                ImGui.PopStyleVar(2);
            }

            var leftPressRequested = leftPressPending;
            var rightPressRequested = rightPressPending;
            leftPressPending = false;
            rightPressPending = false;

            var input = UIInputData.Instance();
            var cursorX = 0;
            var cursorY = 0;
            if (input != null)
            {
                var cursor = input->CursorInputs;
                cursorX = cursor.PositionX;
                cursorY = cursor.PositionY;

                var filteredButtons = MouseButtonFlags.None;
                if (blockedLeft)
                {
                    ownedLeft = true;
                    filteredButtons |= MouseButtonFlags.LBUTTON;
                }

                if (blockedRight)
                {
                    ownedRight = true;
                    filteredButtons |= MouseButtonFlags.RBUTTON;
                }

                if (filteredButtons != MouseButtonFlags.None)
                {
                    input->FilterUICursorInputs(filteredButtons);
                }
            }

            var gameLeft = leftPressRequested;
            var gameRight = rightPressRequested;
            var leftClicked = blockedLeft || gameLeft;
            var rightClicked = blockedRight || gameRight;

            if (Debug)
            {
                var now = Environment.TickCount64;
                if (now - lastStateLogTick >= ((leftClicked || rightClicked) ? 100 : 2000))
                {
                    lastStateLogTick = now;
                    log.Info(
                        $"[PartyListOptimization][调试] 游戏光标=({cursorX},{cursorY}) " +
                        $"ImGui点击=({blockedLeft},{blockedRight}) 游戏按下=({gameLeft},{gameRight}) " +
                        $"ImGui鼠标=({io.MousePos.X:F0},{io.MousePos.Y:F0}) 行数={rowCount} " +
                        $"原生遮挡={(pointerOccluded ? (nativeBlockerName ?? "未知") : "无")} " +
                        $"命中诊断={(nativeHitDiag ?? "无")} " +
                        $"偏移=({Offset.X:F0},{Offset.Y:F0})");
                }
            }

            if (!leftClicked && !rightClicked)
            {
                return;
            }

            if (Debug)
            {
                log.Info(
                    $"[PartyListOptimization][调试] 点击 游戏光标=({cursorX},{cursorY}) 偏移=({Offset.X:F0},{Offset.Y:F0})");
                for (var i = 0; i < rowCount; i++)
                {
                    var raw = rowRawRects[i];
                    log.Info(
                        $"[PartyListOptimization][调试]   行 slot={rowSlots[i]} 原始=({raw.X:F0},{raw.Y:F0},{raw.Z:F0}x{raw.W:F0}) " +
                        $"偏移后=({rowRects[i].X:F0},{rowRects[i].Y:F0})");
                }
            }

            var hitIndex = IsCursorOverRow(cursorX, cursorY, rowCount);
            if (hitIndex < 0)
            {
                return;
            }

            var hitRect = rowRects[hitIndex];
            DebugLog(
                $"[PartyListOptimization] 覆盖层点击 slot={rowSlots[hitIndex]} " +
                $"光标=({cursorX},{cursorY}) 行=({hitRect.X:F0},{hitRect.Y:F0},{hitRect.Z:F0}x{hitRect.W:F0})");

            PerformAction(rowSlots[hitIndex], leftClicked ? (byte)0 : (byte)1, "覆盖层");
        }
        catch (Exception exception)
        {
            log.Error(exception, "[PartyListOptimization] 覆盖层处理失败。");
        }
    }

    /// <summary>
    /// 选中后的维护：
    /// 游戏会在点击后的一小段时间里把我们设的目标清掉，所以先持续重设把它"顶住"，
    /// 然后再停止重设观察一小段时间——扛得住说明选中成功，扛不住说明这个距离游戏不允许选中，
    /// 就按"目标不在附近"给提示。
    /// </summary>
    private void UpdatePendingTarget()
    {
        if (pendingTargetPhase == 0)
        {
            return;
        }

        pendingTargetFrames--;
        var current = targetManager.Target;
        var currentAddress = current?.Address ?? 0;

        if (pendingTargetPhase == 1)
        {
            if (currentAddress != pendingTargetAddress)
            {
                reassertCount++;
                var target = objectTable.CreateObjectReference(pendingTargetAddress);
                if (target != null)
                {
                    targetManager.Target = target;
                }
            }

            if (pendingTargetFrames <= 0)
            {
                pendingTargetPhase = 2;
                pendingTargetFrames = 10;
                DebugLog($"[PartyListOptimization][调试] 顶住阶段结束，重设次数={reassertCount}");
            }

            return;
        }

        // 验证阶段：不再重设，看目标能不能自己站住。
        if (currentAddress == 0)
        {
            pendingTargetPhase = 0;
            DebugLog($"[PartyListOptimization][调试] 验证失败（重设次数={reassertCount}）→ 按无法选中处理。");
            ShowCannotSelect();
            return;
        }

        if (currentAddress != pendingTargetAddress)
        {
            pendingTargetPhase = 0;
            DebugLog($"[PartyListOptimization][调试] 目标已换成其它对象（{currentAddress:X}），不再跟踪。");
            return;
        }

        if (pendingTargetFrames <= 0)
        {
            pendingTargetPhase = 0;
            DebugLog($"[PartyListOptimization][调试] 验证成功，选中保持稳定（重设次数={reassertCount}）。");
        }
    }

    /// <summary>游戏的原生右键菜单是否正开着。</summary>
    private bool IsGameContextMenuOpen()
    {
        var addon = gameGui.GetAddonByName<AtkUnitBase>("_ContextMenu", 1);
        if (addon != null && addon->IsVisible)
        {
            return true;
        }

        addon = gameGui.GetAddonByName<AtkUnitBase>("ContextMenu", 1);
        return addon != null && addon->IsVisible;
    }

    /// <summary>HUD 布局模式是否开着（此时要放行，让玩家能拖动小队列表）。</summary>
    private bool IsHudLayoutMode()
    {
        var addon = gameGui.GetAddonByName<AtkUnitBase>("_HudLayoutScreen", 1);
        if (addon != null && addon->IsVisible)
        {
            return true;
        }

        addon = gameGui.GetAddonByName<AtkUnitBase>("_HudLayoutWindow", 1);
        return addon != null && addon->IsVisible;
    }

    /// <summary>
    /// 只读查询当前坐标最上层、真正会接收鼠标的原生控件。
    /// 直接调用基类命中函数，避免结果被其他标准 ImGui 窗口的碰撞抑制开关置空。
    /// </summary>
    private static AtkUnitBase* GetTopmostNativeCollision(Vector2 position)
    {
        var manager = RaptureAtkUnitManager.Instance();
        if (manager == null)
        {
            return null;
        }

        var collision = default(AddonCollision);
        var getAddonCollision = AtkUnitManager.StaticVirtualTablePointer->GetAddonCollision;
        getAddonCollision((AtkUnitManager*)manager, &collision, (short)position.X, (short)position.Y);
        return collision.UnitBase;
    }

    private static string DescribeNativeHit(Vector2 position, AddonPartyList* partyList)
    {
        var partyListBase = &partyList->AtkUnitBase;
        var direct = GetTopmostNativeCollision(position);
        var manager = RaptureAtkUnitManager.Instance();
        var instance = default(AtkUnitBase*);
        if (manager != null)
        {
            var collision = default(AddonCollision);
            manager->AtkUnitManager.GetAddonCollision(&collision, (short)position.X, (short)position.Y);
            instance = collision.UnitBase;
        }

        return $"列表[层{partyListBase->DepthLayer}/序{partyListBase->DrawOrderIndex}] " +
               $"基类命中={DescribeNativeAddon(direct)} 实例命中={DescribeNativeAddon(instance)}";
    }

    private static string DescribeNativeAddon(AtkUnitBase* addon)
    {
        if (addon == null)
        {
            return "null";
        }

        var description =
            $"{addon->NameString}[id={addon->Id},宿主={addon->ParentId},层{addon->DepthLayer}/序{addon->DrawOrderIndex},可见={addon->IsVisible}]";
        var current = addon;
        for (var depth = 0; depth < 4; depth++)
        {
            var parentId = current->ParentId;
            if (parentId == 0 || parentId == current->Id)
            {
                break;
            }

            var parent = FindNativeAddonById(parentId);
            if (parent == null || parent == current)
            {
                break;
            }

            description +=
                $" -> {parent->NameString}[id={parent->Id},层{parent->DepthLayer}/序{parent->DrawOrderIndex},可见={parent->IsVisible}]";
            current = parent;
        }

        return description;
    }

    private static AtkUnitBase* FindNativeAddonById(ushort id)
    {
        var manager = RaptureAtkUnitManager.Instance();
        return manager == null ? null : manager->AtkUnitManager.GetAddonById(id);
    }

    /// <summary>
    /// 光标处是否被位于 _PartyList 上方的原生控件接管。
    /// 同时看子控件的宿主窗口，避免把由父窗口带出来的可点击子节点误判成在列表下方。
    /// </summary>
    private static bool IsCoveredByNativeWindow(Vector2 position, AddonPartyList* partyList, out AtkUnitBase* blocker)
    {
        blocker = null;
        var partyListBase = &partyList->AtkUnitBase;
        var candidate = GetTopmostNativeCollision(position);
        for (var depth = 0; candidate != null && depth < 8; depth++)
        {
            if (candidate == partyListBase)
            {
                return false;
            }

            if (candidate->IsVisible && IsAbove(candidate, partyListBase))
            {
                blocker = candidate;
                return true;
            }

            var parentId = candidate->ParentId;
            if (parentId == 0 || parentId == candidate->Id)
            {
                return false;
            }

            var parent = FindNativeAddonById(parentId);
            if (parent == null || parent == candidate)
            {
                return false;
            }

            candidate = parent;
        }

        return false;
    }

    /// <summary>
    /// 原生窗口绘制顺序：先比层级（数值大的在上面）；同一层内绘制序号小的在上面。
    /// 同层方向由实测背包窗口确认：它覆盖小队列表时是 InventoryGrid0E 序155、_PartyList 序182。
    /// </summary>
    private static bool IsAbove(AtkUnitBase* candidate, AtkUnitBase* partyList) =>
        candidate->DepthLayer > partyList->DepthLayer ||
        (candidate->DepthLayer == partyList->DepthLayer && candidate->DrawOrderIndex < partyList->DrawOrderIndex);

    private AddonPartyList* GetPartyListAddon()
    {
        var addon = gameGui.GetAddonByName<AddonPartyList>(AddonName, 1);
        if (addon == null || !addon->AtkUnitBase.IsReady || !addon->AtkUnitBase.IsVisible)
        {
            return null;
        }

        return addon;
    }

    /// <summary>把"跨服队员所在的行"填进行数组，返回行数。</summary>
    private int BuildRows(AddonPartyList* addon)
    {
        var localEntityId = playerState.EntityId;
        var localContentId = playerState.ContentId;
        var groupIndex = CrossRealmParty.FindLocalGroupIndex(localEntityId);
        if (groupIndex < 0)
        {
            groupIndex = 0;
        }

        var rowCount = 0;
        var members = addon->PartyMembers;
        var count = Math.Min(addon->MemberCount, Math.Min(members.Length, MaxRows));
        for (var slot = 0; slot < count; slot++)
        {
            var collision = members[slot].Collision;
            if (collision == null)
            {
                continue;
            }

            if (!CrossRealmParty.TryGetMemberIdentity(groupIndex, slot, out var entityId, out var contentId))
            {
                continue;
            }

            if (entityId == localEntityId || (contentId != 0 && contentId == localContentId))
            {
                continue; // 自己那行交给游戏原生处理
            }

            rowSlots[rowCount] = slot;
            rowRawRects[rowCount] = new Vector4(
                collision->ScreenX,
                collision->ScreenY,
                collision->Width,
                collision->Height);
            rowRects[rowCount] = new Vector4(
                collision->ScreenX + Offset.X,
                collision->ScreenY + Offset.Y,
                collision->Width,
                collision->Height);
            rowCount++;
        }

        return rowCount;
    }

    /// <summary>返回光标所在的行下标；不在任何行上返回 -1。</summary>
    private int IsCursorOverRow(int cursorX, int cursorY, int rowCount)
    {
        for (var i = 0; i < rowCount; i++)
        {
            var rect = rowRects[i];
            if (cursorX >= rect.X && cursorX <= rect.X + rect.Z &&
                cursorY >= rect.Y && cursorY <= rect.Y + rect.W)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>手动触发一次动作，用于验证动作逻辑本身（与点击检测无关）。</summary>
    public void TriggerAction(int slot, byte buttonId) => PerformAction(slot, buttonId, "手动");

    /// <summary>手动探测每一行中心点的原生命中结果，用于校准遮挡判定。</summary>
    public void ProbeNativeHit(string arguments)
    {
        try
        {
            if (!CrossRealmParty.IsCrossWorldParty())
            {
                log.Info("[PartyListOptimization][探测] 当前不是跨服小队。");
                return;
            }

            var addon = GetPartyListAddon();
            if (addon == null)
            {
                log.Info("[PartyListOptimization][探测] _PartyList 不可用。");
                return;
            }

            var rowCount = BuildRows(addon);
            if (rowCount == 0)
            {
                log.Info("[PartyListOptimization][探测] 没有可交互的队友行。");
                return;
            }

            var parts = arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && int.TryParse(parts[0], out var probeX) && int.TryParse(parts[1], out var probeY))
            {
                var point = new Vector2(probeX, probeY);
                var covered = IsCoveredByNativeWindow(point, addon, out var blocker);
                log.Info(
                    $"[PartyListOptimization][探测] 指定点=({probeX},{probeY}) " +
                    $"判定遮挡={(covered ? "是" : "否")} 判定窗口={(covered && blocker != null ? blocker->NameString : "无")} " +
                    DescribeNativeHit(point, addon));
                return;
            }

            for (var i = 0; i < rowCount; i++)
            {
                var rect = rowRects[i];
                var center = new Vector2(rect.X + (rect.Z / 2f), rect.Y + (rect.W / 2f));
                var covered = IsCoveredByNativeWindow(center, addon, out var blocker);
                log.Info(
                    $"[PartyListOptimization][探测] 行 slot={rowSlots[i]} 中心=({center.X:F0},{center.Y:F0}) " +
                    $"判定遮挡={(covered ? "是" : "否")} 判定窗口={(covered && blocker != null ? blocker->NameString : "无")} " +
                    DescribeNativeHit(center, addon));
            }
        }
        catch (Exception exception)
        {
            log.Error(exception, "[PartyListOptimization] 原生命中探测失败。");
        }
    }

    private void PerformAction(int slot, byte buttonId, string source)
    {
        if (!CrossRealmParty.IsCrossWorldParty())
        {
            return;
        }

        var isLeftClick = buttonId == 0;
        var isRightClick = buttonId == 1;
        if (!isLeftClick && !isRightClick)
        {
            return;
        }

        var localEntityId = playerState.EntityId;
        var groupIndex = CrossRealmParty.FindLocalGroupIndex(localEntityId);
        if (groupIndex < 0)
        {
            groupIndex = 0;
        }

        if (!CrossRealmParty.TryGetMember(groupIndex, slot, out var member))
        {
            DebugLog($"[PartyListOptimization] 行 {slot} 没有对应的跨服队员（group={groupIndex}）。");
            return;
        }

        var isSelf = IsSelf(member, localEntityId);
        DebugLog(
            $"[PartyListOptimization] 点击({source}) row={slot} button={buttonId} self={isSelf} 成员={member.Describe()}");

        if (isSelf)
        {
            return;
        }

        if (IsDuplicateClick(slot, buttonId))
        {
            return;
        }

        if (isRightClick)
        {
            OpenContextMenu(member);
            return;
        }

        SelectMember(slot, member);
    }

    private bool IsSelf(in CrossRealmMemberSnapshot member, uint localEntityId) =>
        member.EntityId == localEntityId ||
        (member.ContentId != 0 && member.ContentId == playerState.ContentId);

    private bool IsDuplicateClick(int row, byte button)
    {
        var now = Environment.TickCount64;
        if (row == lastHandledRow &&
            button == lastHandledButton &&
            now - lastHandledTick < (long)DuplicateClickWindow.TotalMilliseconds)
        {
            return true;
        }

        lastHandledRow = row;
        lastHandledButton = button;
        lastHandledTick = now;
        return false;
    }

    private void SelectMember(int slot, in CrossRealmMemberSnapshot member)
    {
        var target = FindMemberObject(slot, member);
        if (target == null)
        {
            ShowCannotSelect();
            return;
        }

        try
        {
            targetManager.Target = target;
            pendingTargetAddress = target.Address;
            pendingTargetPhase = 1;
            pendingTargetFrames = 12;
            reassertCount = 0;
            DebugLog(
                $"[PartyListOptimization][调试] 已选中 \"{target.Name.TextValue}\"({target.GameObjectId:X}) " +
                $"可选中={target.IsTargetable} 距离={target.CurrentDistance}");
        }
        catch (Exception exception)
        {
            log.Error(exception, "[PartyListOptimization] 选中跨服队员失败。");
        }
    }

    /// <summary>找出该跨服队员在当前区域里的对象；人不在附近时返回 null。</summary>
    private IGameObject? FindMemberObject(int slot, in CrossRealmMemberSnapshot member)
    {
        var hud = AgentHUD.Instance();
        if (hud != null)
        {
            var hudMembers = hud->PartyMembers;
            if ((uint)slot < (uint)hudMembers.Length)
            {
                var hudMember = hudMembers[slot];
                var battleChara = hudMember.Object;
                if (battleChara != null && MatchesMember(hudMember.ContentId, hudMember.EntityId, member))
                {
                    var reference = objectTable.CreateObjectReference((nint)battleChara);
                    if (reference != null)
                    {
                        return reference;
                    }
                }
            }
        }

        if (IsUsableEntityId(member.EntityId))
        {
            var byEntityId = objectTable.SearchByEntityId(member.EntityId);
            if (byEntityId != null)
            {
                return byEntityId;
            }
        }

        if (!string.IsNullOrEmpty(member.Name))
        {
            foreach (var gameObject in objectTable)
            {
                if (gameObject is IPlayerCharacter player &&
                    string.Equals(player.Name.TextValue, member.Name, StringComparison.Ordinal))
                {
                    return gameObject;
                }
            }
        }

        return null;
    }

    private static bool MatchesMember(ulong contentId, uint entityId, in CrossRealmMemberSnapshot member)
    {
        if (contentId != 0 && member.ContentId != 0)
        {
            return contentId == member.ContentId;
        }

        if (entityId != 0 && member.EntityId != 0)
        {
            return entityId == member.EntityId;
        }

        return false;
    }

    private void ShowCannotSelect()
    {
        try
        {
            var uiModule = UIModule.Instance();
            if (uiModule == null)
            {
                return;
            }

            uiModule->ShowErrorText(CannotSelectMessage, true);
        }
        catch (Exception exception)
        {
            log.Error(exception, "[PartyListOptimization] 显示提示失败。");
        }
    }

    /// <summary>
    /// 打开原生队员菜单。
    /// 游戏自带的 OpenContextMenuFromPartyAddon 是从 AgentHUD.PartyMembers 里按槽位取
    /// 队员的 Name/ContentId 的，而跨服队员根本不在这张表里，所以先把自己那条（模板，
    /// 含合法的成员类型字段）复制到一个空槽位、写入目标队员的数据，调用后再还原。
    /// </summary>
    private void OpenContextMenu(in CrossRealmMemberSnapshot member)
    {
        if (member.ContentId == 0)
        {
            log.Info("[PartyListOptimization] 队员没有 ContentId，无法打开菜单。");
            return;
        }

        var addon = gameGui.GetAddonByName<AddonPartyList>(AddonName, 1);
        var hud = AgentHUD.Instance();
        if (addon == null || hud == null)
        {
            return;
        }

        var nameBytes = Encoding.UTF8.GetBytes(member.Name + "\0");
        var slot = -1;

        fixed (byte* namePointer = nameBytes)
        fixed (HudPartyMember* members = hud->PartyMembers)
        {
            var count = hud->PartyMembers.Length;

            for (var i = count - 1; i >= 1; i--)
            {
                if (*(int*)((byte*)&members[i] + 0x1C) == 0)
                {
                    slot = i;
                    break;
                }
            }

            if (slot < 0)
            {
                log.Info("[PartyListOptimization] AgentHUD 没有空闲槽位，无法打开菜单。");
                return;
            }

            var backup = stackalloc byte[HudPartyMemberSize];
            Buffer.MemoryCopy(&members[slot], backup, HudPartyMemberSize, HudPartyMemberSize);

            try
            {
                Buffer.MemoryCopy(&members[0], &members[slot], HudPartyMemberSize, HudPartyMemberSize);

                var entry = &members[slot];
                entry->Object = null;
                entry->Name.Value = namePointer;
                entry->ContentId = member.ContentId;
                entry->EntityId = member.EntityId;
                entry->Index = (byte)slot;

                hud->OpenContextMenuFromPartyAddon(addon->AtkUnitBase.Id, slot);
                DebugLog(
                    $"[PartyListOptimization] 已请求队员菜单 slot={slot} addonId={addon->AtkUnitBase.Id} " +
                    $"成员={member.Describe()}");
            }
            finally
            {
                Buffer.MemoryCopy(backup, &members[slot], HudPartyMemberSize, HudPartyMemberSize);
            }
        }
    }

    private static bool IsUsableEntityId(uint entityId) => entityId != 0 && entityId != InvalidEntityId;
}
