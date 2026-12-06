using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Command;
using Dalamud.Game.ClientState.Statuses;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System;
using System.Collections.Generic;
using System.Text;

namespace FocusOnYourBuffs
{
    /// <summary>
    /// 强调显示自身Buff。
    /// 把「状态效果：强化状态」(_StatusCustom0) 中由自己赋予的 Buff 排到最前面，并放大这些 Buff 的图标。
    /// </summary>
    public sealed unsafe class FocusOnYourBuffs : IDalamudPlugin
    {
        public string Name => "FocusOnYourBuffs";

        /// <summary>聊天命令。</summary>
        private const string CommandName = "/foyb";

        /// <summary>目标 addon：状态效果 - 强化状态。</summary>
        private const string TargetAddonName = "_StatusCustom0";

        /// <summary>调试用：状态效果相关的全部 addon。</summary>
        private static readonly string[] AllStatusAddons = ["_StatusCustom0", "_StatusCustom1", "_StatusCustom2", "_StatusCustom3", "_Status"];

        /// <summary>第 i 个显示的图标位于 NodeList[FirstIconNodeIndex - i]。</summary>
        private const int FirstIconNodeIndex = 24;

        /// <summary>该栏最多显示的图标数量。</summary>
        private const int MaxIconSlots = 20;

        /// <summary>访问图标节点所需的最少节点数量。</summary>
        private const int MinNodeListCount = FirstIconNodeIndex + 1;

        /// <summary>角色状态数组的最大长度。</summary>
        private const int MaxStatuses = 64;

        /// <summary>浮点比较容差。</summary>
        private const float CompareEpsilon = 0.5f;

        /// <summary>续时判定：剩余时间比上一次看到的增加超过该秒数，视为续时（而非自然倒计时）。</summary>
        private const float RefreshThresholdSeconds = 1.0f;

        /// <summary>间距未知时的兜底图标尺寸。</summary>
        private const float FallbackPitch = 32f;

        private readonly IAddonLifecycle _addonLifecycle;
        private readonly IObjectTable _objectTable;
        private readonly ICommandManager _commandManager;
        private readonly IChatGui _chatGui;
        private readonly IGameGui _gameGui;
        private readonly IPluginLog _pluginLog;
        private readonly IDalamudPluginInterface _pluginInterface;

        private readonly Configuration _config;
        private readonly ConfigWindow _configWindow;
        private readonly WindowSystem _windowSystem = new("FocusOnYourBuffs");

        // 游戏自身的网格基准坐标，以及上一次写入每个图标节点的坐标
        private readonly float[] _baseX = new float[MaxIconSlots];
        private readonly float[] _baseY = new float[MaxIconSlots];
        private readonly float[] _writtenX = new float[MaxIconSlots];
        private readonly float[] _writtenY = new float[MaxIconSlots];
        private readonly bool[] _writtenValid = new bool[MaxIconSlots];

        // 被我们放大过的节点，用于在不再需要放大时还原
        private readonly HashSet<nint> _scaledNodes = new();

        // 状态分类缓存（StatusId -> 分类/奖励/优先级/是否隐藏/是否多变技能标记）
        private readonly Dictionary<uint, StatusKind> _statusKindCache = new();

        // 「按剩余时间升序」模式下，自身Buff的显示顺序（按 StatusId 持久化，只在出现新 Buff 时重排）
        private readonly List<uint> _selfOrder = new();

        // 上一次看到的剩余时间，用于识别「续时」（同一 StatusId 剩余时间明显变大）
        private readonly Dictionary<uint, float> _lastRemaining = new();

        private bool _baseCaptured;
        private nint _cachedAddon;
        private int _lastFilterMode = -1;
        private bool _lastFilterMatched = true;
        private bool _sortPending;
        private DateTime _sortPendingUntil = DateTime.MinValue;
        private DateTime _lastErrorLogTime = DateTime.MinValue;
        private DateTime _lastFilterWarnTime = DateTime.MinValue;
        private DateTime _lastDiagnosticLogTime = DateTime.MinValue;

        public FocusOnYourBuffs(
            IAddonLifecycle addonLifecycle,
            IObjectTable objectTable,
            ICommandManager commandManager,
            IChatGui chatGui,
            IGameGui gameGui,
            IPluginLog pluginLog,
            IDalamudPluginInterface pluginInterface)
        {
            _addonLifecycle = addonLifecycle;
            _objectTable = objectTable;
            _commandManager = commandManager;
            _chatGui = chatGui;
            _gameGui = gameGui;
            _pluginLog = pluginLog;
            _pluginInterface = pluginInterface;

            _config = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
            _config.Initialize(pluginInterface);

            _configWindow = new ConfigWindow(_config);
            _windowSystem.AddWindow(_configWindow);

            _pluginInterface.UiBuilder.Draw += _windowSystem.Draw;
            _pluginInterface.UiBuilder.OpenConfigUi += OpenConfigUi;

            _commandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
            {
                HelpMessage = "打开设置。子命令：dump 输出调试信息，reset 重置布局缓存，on/off 开关。",
            });

            _addonLifecycle.RegisterListener(AddonEvent.PostUpdate, TargetAddonName, OnAddonUpdate);
            _addonLifecycle.RegisterListener(AddonEvent.PostRequestedUpdate, TargetAddonName, OnAddonUpdate);

            _pluginLog.Info($"[{Name}] 插件已加载。");
        }

        public void Dispose()
        {
            _addonLifecycle.UnregisterListener(AddonEvent.PostUpdate, TargetAddonName, OnAddonUpdate);
            _addonLifecycle.UnregisterListener(AddonEvent.PostRequestedUpdate, TargetAddonName, OnAddonUpdate);

            _pluginInterface.UiBuilder.Draw -= _windowSystem.Draw;
            _pluginInterface.UiBuilder.OpenConfigUi -= OpenConfigUi;

            _commandManager.RemoveHandler(CommandName);

            _windowSystem.RemoveAllWindows();

            try
            {
                // 卸载时把图标位置和缩放还原，避免残留到游戏下一次重排之前
                var addon = (AtkUnitBase*)_gameGui.GetAddonByName(TargetAddonName, 1).Address;
                if (addon != null && addon->IsReady && addon->UldManager.NodeList != null)
                {
                    RestoreAllSlots(addon->UldManager.NodeList);
                }
            }
            catch (Exception ex)
            {
                _pluginLog.Warning($"[{Name}] 卸载还原失败: {ex.Message}");
            }

            _pluginLog.Info($"[{Name}] 插件已卸载。");
        }

        private void OpenConfigUi() => _configWindow.IsOpen = true;

        private void OnCommand(string command, string arguments)
        {
            try
            {
                var arg = (arguments ?? string.Empty).Trim().ToLowerInvariant();

                switch (arg)
                {
                    case "":
                        _configWindow.IsOpen = true;
                        break;

                    case "on":
                        _config.Enabled = true;
                        _config.Save();
                        _chatGui.Print($"[{Name}] 已启用。");
                        break;

                    case "off":
                        _config.Enabled = false;
                        _config.Save();
                        _chatGui.Print($"[{Name}] 已禁用。");
                        break;

                    case "reset":
                        ResetCache();
                        _chatGui.Print($"[{Name}] 布局缓存已重置。");
                        break;

                    case "dump":
                        DumpStatus();
                        break;

                    default:
                        _chatGui.PrintError($"[{Name}] 未知参数：{arg}。可用：dump / reset / on / off。");
                        break;
                }
            }
            catch (Exception ex)
            {
                _pluginLog.Error($"[{Name}] 命令处理异常: {ex}");
                _chatGui.PrintError($"[{Name}] 命令处理异常，详见日志。");
            }
        }

        private void ResetCache()
        {
            _baseCaptured = false;
            _cachedAddon = 0;
            _lastFilterMode = -1;
            _selfOrder.Clear();
            _lastRemaining.Clear();
            _sortPending = false;
            Array.Clear(_writtenValid, 0, _writtenValid.Length);
            _scaledNodes.Clear();
        }

        private void OnAddonUpdate(AddonEvent type, AddonArgs args)
        {
            try
            {
                var addon = (AtkUnitBase*)args.Addon.Address;
                if (addon == null)
                {
                    return;
                }

                Apply(addon);
            }
            catch (Exception ex)
            {
                // 每帧都会触发，限制日志频率
                if ((DateTime.Now - _lastErrorLogTime).TotalSeconds > 5)
                {
                    _lastErrorLogTime = DateTime.Now;
                    _pluginLog.Error($"[{Name}] 处理 {TargetAddonName} 时异常: {ex}");
                }
            }
        }

        private void Apply(AtkUnitBase* addon)
        {
            if (!addon->IsReady || !addon->IsVisible)
            {
                return;
            }

            var nodeList = addon->UldManager.NodeList;
            if (nodeList == null || addon->UldManager.NodeListCount < MinNodeListCount)
            {
                return;
            }

            // addon 被重建时清空缓存
            if (_cachedAddon != (nint)addon)
            {
                ResetCache();
                _cachedAddon = (nint)addon;
            }

            var player = _objectTable.LocalPlayer;
            if (player == null)
            {
                return;
            }

            if (!CaptureOrRefreshBase(nodeList))
            {
                return;
            }

            if (!_config.Enabled)
            {
                RestoreAllSlots(nodeList);
                return;
            }

            // 本栏实际显示的图标数量：这是判断「哪些状态会显示在这里」的关键
            int visibleCount = CountVisibleSlots(nodeList);
            if (visibleCount <= 0)
            {
                return;
            }

            var statusList = player.StatusList;
            var selfId = player.EntityId;

            // 注意：StatusList 是稀疏数组（Length 只是数组长度，中间可能大量是 StatusId==0 的空槽），
            // 必须跳过空槽。得到的是「施加顺序」，而游戏的实际显示顺序是按 PartyListPriority 降序排的，
            // 所以下面还要再排一次。
            Span<bool> selfFlags = stackalloc bool[MaxStatuses];
            Span<bool> variantFlags = stackalloc bool[MaxStatuses];
            Span<byte> categories = stackalloc byte[MaxStatuses];
            Span<byte> rewards = stackalloc byte[MaxStatuses];
            Span<byte> priorities = stackalloc byte[MaxStatuses];
            Span<uint> statusIds = stackalloc uint[MaxStatuses];
            Span<float> remainings = stackalloc float[MaxStatuses];

            int total = 0;
            for (int i = 0; i < statusList.Length && total < MaxStatuses; i++)
            {
                var status = statusList[i];
                if (status == null || status.StatusId == 0)
                {
                    continue;
                }

                var kind = GetStatusKind(status);

                // 图标为 0 的状态（例如多变迷宫的 3355/3356）游戏根本不会画在栏里，
                // 把它们算进候选会让「可见图标数」对不上，进而让后面整排槽位映射错位。
                if (kind.Hidden)
                {
                    continue;
                }

                selfFlags[total] = status.SourceId == selfId;
                variantFlags[total] = kind.Variant;
                categories[total] = kind.Category;
                rewards[total] = kind.Rewards;
                priorities[total] = kind.Priority;
                statusIds[total] = status.StatusId;
                remainings[total] = status.RemainingTime;
                total++;
            }

            if (total <= 0)
            {
                return;
            }

            // 挑出真正显示在「强化状态」栏里的状态
            Span<int> displayed = stackalloc int[MaxIconSlots];
            int displayedCount = SelectDisplayedStatuses(visibleCount, total, categories, rewards, displayed);
            if (displayedCount <= 0)
            {
                return;
            }

            if (!_lastFilterMatched)
            {
                LogMismatchDiagnostics(visibleCount);
            }

            // 按 PartyListPriority 降序稳定排序，得到游戏实际的显示顺序
            SortByPriority(displayed, displayedCount, priorities);

            int count = Math.Min(displayedCount, visibleCount);

            Span<bool> isSelf = stackalloc bool[MaxIconSlots];
            bool ignoreVariant = _config.IgnoreVariantSkills;
            for (int slot = 0; slot < count; slot++)
            {
                int index = displayed[slot];
                bool self = selfFlags[index];

                // 多变迷宫的「设置多变XX」只是技能携带标记：开关打开时按「非自身」处理，
                // 既不放大，也会被排到真正的自身 Buff 后面。
                if (self && ignoreVariant && variantFlags[index])
                {
                    self = false;
                }

                isSelf[slot] = self;
            }

            // 按基准 Y 给槽位分行
            Span<int> rowOf = stackalloc int[MaxIconSlots];
            Span<float> rowY = stackalloc float[MaxIconSlots];
            int rowCount = 0;
            for (int slot = 0; slot < count; slot++)
            {
                int row = -1;
                for (int r = 0; r < rowCount; r++)
                {
                    if (Math.Abs(rowY[r] - _baseY[slot]) < CompareEpsilon)
                    {
                        row = r;
                        break;
                    }
                }

                if (row < 0)
                {
                    row = rowCount;
                    rowY[rowCount++] = _baseY[slot];
                }

                rowOf[slot] = row;
            }

            // 每个槽位的水平间距（同排相邻槽的 X 差）
            Span<float> pitch = stackalloc float[MaxIconSlots];
            for (int slot = 0; slot < count; slot++)
            {
                if (slot + 1 < count && rowOf[slot + 1] == rowOf[slot])
                {
                    float p = _baseX[slot + 1] - _baseX[slot];
                    pitch[slot] = p > 0.01f ? p : FallbackPitch;
                }
                else if (slot > 0 && rowOf[slot - 1] == rowOf[slot])
                {
                    pitch[slot] = pitch[slot - 1];
                }
                else
                {
                    pitch[slot] = FallbackPitch;
                }
            }

            // 置换：自身赋予的排在前面，其余保持原生顺序排在后面。
            // perm[position] = 应该出现在该位置的「当前显示槽」
            Span<int> perm = stackalloc int[MaxIconSlots];
            Span<bool> placed = stackalloc bool[MaxIconSlots];
            int permCount = 0;

            if (_config.SortByRemainingTime)
            {
                // 按剩余时间升序维护自身Buff顺序：只在出现新的自身Buff时重排一次
                UpdateSelfOrder(statusIds, remainings, priorities, displayed, isSelf, count);

                for (int o = 0; o < _selfOrder.Count && permCount < count; o++)
                {
                    uint id = _selfOrder[o];
                    for (int slot = 0; slot < count; slot++)
                    {
                        if (!placed[slot] && isSelf[slot] && statusIds[displayed[slot]] == id)
                        {
                            perm[permCount++] = slot;
                            placed[slot] = true;
                            break;
                        }
                    }
                }

                // 防御：没进顺序表的自身Buff补在后面，避免漏槽
                for (int slot = 0; slot < count; slot++)
                {
                    if (!placed[slot] && isSelf[slot])
                    {
                        perm[permCount++] = slot;
                        placed[slot] = true;
                    }
                }
            }
            else
            {
                _selfOrder.Clear();
                _lastRemaining.Clear();
                _sortPending = false;

                for (int slot = 0; slot < count; slot++)
                {
                    if (isSelf[slot])
                    {
                        perm[permCount++] = slot;
                        placed[slot] = true;
                    }
                }
            }

            for (int slot = 0; slot < count; slot++)
            {
                if (!placed[slot])
                {
                    perm[permCount++] = slot;
                    placed[slot] = true;
                }
            }

            float scale = Math.Clamp(_config.Scale, 1.0f, 2.0f);

            int currentRow = -1;
            float offsetX = 0f;
            for (int position = 0; position < permCount; position++)
            {
                int srcSlot = perm[position];
                var node = nodeList[FirstIconNodeIndex - srcSlot];
                if (node == null)
                {
                    continue;
                }

                if (rowOf[position] != currentRow)
                {
                    currentRow = rowOf[position];
                    offsetX = 0f;
                }

                bool enlarge = isSelf[srcSlot];

                float x = _baseX[position] + offsetX;
                float y = _baseY[position];
                if (enlarge)
                {
                    // 图标是正方形，节点高度是整格高度(41)，所以用宽度估算图标尺寸
                    float iconSize = node->Width > 0 ? node->Width : pitch[position];
                    y -= (scale - 1f) * iconSize * 0.5f;
                }

                if (Math.Abs(node->X - x) > 0.01f)
                {
                    node->X = x;
                }

                if (Math.Abs(node->Y - y) > 0.01f)
                {
                    node->Y = y;
                }

                node->DrawFlags |= 1u;

                if (enlarge)
                {
                    node->ScaleX = scale;
                    node->ScaleY = scale;
                    _scaledNodes.Add((nint)node);

                    // 为后续图标让出被放大占用的宽度
                    offsetX += (scale - 1f) * pitch[position];
                }
                else if (_scaledNodes.Remove((nint)node))
                {
                    node->ScaleX = 1f;
                    node->ScaleY = 1f;
                }

                _writtenX[srcSlot] = x;
                _writtenY[srcSlot] = y;
                _writtenValid[srcSlot] = true;
            }

            // 超出当前显示数量的槽位如果被我们放大过，恢复缩放，
            // 避免 Buff 消失后节点残留放大效果、下次被游戏复用时显示异常。
            for (int slot = permCount; slot < MaxIconSlots; slot++)
            {
                var node = nodeList[FirstIconNodeIndex - slot];
                if (node == null || !_scaledNodes.Remove((nint)node))
                {
                    continue;
                }

                node->ScaleX = 1f;
                node->ScaleY = 1f;
                node->DrawFlags |= 1u;
            }
        }

        /// <summary>
        /// 按 PartyListPriority 降序稳定排序（同优先级保持原有顺序），得到游戏实际的图标显示顺序。
        /// </summary>
        private static void SortByPriority(Span<int> displayed, int count, Span<byte> priorities)
        {
            for (int i = 1; i < count; i++)
            {
                int key = displayed[i];
                byte keyPriority = priorities[key];
                int j = i - 1;
                while (j >= 0 && priorities[displayed[j]] < keyPriority)
                {
                    displayed[j + 1] = displayed[j];
                    j--;
                }

                displayed[j + 1] = key;
            }
        }

        /// <summary>
        /// 维护「按剩余时间升序」模式下自身Buff的显示顺序。
        /// 只在出现新的自身Buff时重排一次：所有状态的剩余时间同速递减，相对次序不会自己变化，
        /// 所以重排一次就长期有效；状态消失只需从顺序表里剔除。
        /// 0 秒状态先按「无倒计时」排最后，并在 0.5 秒后再确认一次（刚施加的 buff 计时器可能还没初始化）。
        /// </summary>
        private void UpdateSelfOrder(Span<uint> statusIds, Span<float> remainings, Span<byte> priorities, Span<int> displayed, Span<bool> isSelf, int count)
        {
            bool needSort = _selfOrder.Count == 0;

            if (!needSort)
            {
                for (int slot = 0; slot < count; slot++)
                {
                    if (!isSelf[slot])
                    {
                        continue;
                    }

                    int index = displayed[slot];
                    uint id = statusIds[index];

                    if (!_selfOrder.Contains(id))
                    {
                        // 出现新的自身Buff
                        needSort = true;
                        break;
                    }

                    // 已有Buff续时（剩余时间明显变大，例如战场风暴 30→60 秒）：也重排一次
                    if (_lastRemaining.TryGetValue(id, out float lastRemaining) &&
                        remainings[index] > lastRemaining + RefreshThresholdSeconds)
                    {
                        needSort = true;
                        break;
                    }
                }
            }

            if (!needSort && _sortPending && DateTime.Now >= _sortPendingUntil)
            {
                needSort = true;
            }

            if (!needSort)
            {
                PruneSelfOrder(statusIds, displayed, isSelf, count);
                RememberRemaining(statusIds, remainings, displayed, isSelf, count);
                return;
            }

            Span<int> order = stackalloc int[MaxIconSlots];
            int n = 0;
            for (int slot = 0; slot < count; slot++)
            {
                if (isSelf[slot])
                {
                    order[n++] = slot;
                }
            }

            for (int i = 1; i < n; i++)
            {
                int key = order[i];
                int j = i - 1;
                while (j >= 0 && CompareByRemainingTime(key, order[j], statusIds, remainings, priorities, displayed) < 0)
                {
                    order[j + 1] = order[j];
                    j--;
                }

                order[j + 1] = key;
            }

            // 新增当帧计时器可能还没初始化，此时 0 秒会被当成「无倒计时」排到最后；
            // 若本次新增里出现了 0 秒状态，0.5 秒后再确认一次（只确认一次，不会反复重排）。
            bool newZero = false;
            for (int slot = 0; slot < count; slot++)
            {
                if (!isSelf[slot])
                {
                    continue;
                }

                int index = displayed[slot];
                bool isNew = _selfOrder.Count == 0 || !_selfOrder.Contains(statusIds[index]);
                if (isNew && remainings[index] <= 0f)
                {
                    newZero = true;
                }
            }

            _selfOrder.Clear();
            for (int i = 0; i < n; i++)
            {
                _selfOrder.Add(statusIds[displayed[order[i]]]);
            }

            _sortPending = newZero;
            _sortPendingUntil = newZero ? DateTime.Now.AddMilliseconds(500) : DateTime.MinValue;

            // 重排后重建「上次看到的剩余时间」，供下一帧识别续时
            _lastRemaining.Clear();
            RememberRemaining(statusIds, remainings, displayed, isSelf, count);
        }

        /// <summary>
        /// 记录本帧各自身Buff的剩余时间，下一帧用来判断是否发生续时。
        /// </summary>
        private void RememberRemaining(Span<uint> statusIds, Span<float> remainings, Span<int> displayed, Span<bool> isSelf, int count)
        {
            for (int slot = 0; slot < count; slot++)
            {
                if (!isSelf[slot])
                {
                    continue;
                }

                int index = displayed[slot];
                _lastRemaining[statusIds[index]] = remainings[index];
            }
        }

        /// <summary>
        /// 按剩余时间升序比较两个显示槽：无倒计时（0 秒）视为无限长排最后；
        /// 时间相同按 PartyListPriority 降序，再按状态列表顺序，保证结果稳定。
        /// </summary>
        private static int CompareByRemainingTime(
            int slotA,
            int slotB,
            Span<uint> statusIds,
            Span<float> remainings,
            Span<byte> priorities,
            Span<int> displayed)
        {
            int a = displayed[slotA];
            int b = displayed[slotB];

            float timeA = remainings[a];
            float timeB = remainings[b];
            bool permanentA = timeA <= 0f;
            bool permanentB = timeB <= 0f;

            if (permanentA != permanentB)
            {
                return permanentA ? 1 : -1;
            }

            if (!permanentA)
            {
                int timeCompare = timeA.CompareTo(timeB);
                if (timeCompare != 0)
                {
                    return timeCompare;
                }
            }

            int priorityCompare = priorities[b].CompareTo(priorities[a]);
            if (priorityCompare != 0)
            {
                return priorityCompare;
            }

            return a.CompareTo(b);
        }

        /// <summary>
        /// 把已经消失的自身Buff从顺序表里剔除（其余相对顺序不变）。
        /// </summary>
        private void PruneSelfOrder(Span<uint> statusIds, Span<int> displayed, Span<bool> isSelf, int count)
        {
            for (int i = _selfOrder.Count - 1; i >= 0; i--)
            {
                uint id = _selfOrder[i];
                bool found = false;

                for (int slot = 0; slot < count; slot++)
                {
                    if (isSelf[slot] && statusIds[displayed[slot]] == id)
                    {
                        found = true;
                        break;
                    }
                }

                if (!found)
                {
                    _selfOrder.RemoveAt(i);
                    _lastRemaining.Remove(id);
                }
            }
        }

        /// <summary>
        /// 统计该栏当前可见的图标数量。
        /// </summary>
        private static int CountVisibleSlots(AtkResNode** nodeList)
        {
            int count = 0;
            for (int slot = 0; slot < MaxIconSlots; slot++)
            {
                var node = nodeList[FirstIconNodeIndex - slot];
                if (node != null && node->IsVisible())
                {
                    count++;
                }
            }

            return count;
        }

        /// <summary>
        /// 从角色状态列表里挑出会显示在「强化状态」栏中的状态。
        /// 角色状态列表包含全部状态（食物、部队特效、有条件强化、弱化等），
        /// 而本栏只显示其中一部分，所以要用「可见图标数量」来反推是哪一类筛选规则。
        /// </summary>
        private int SelectDisplayedStatuses(int visibleCount, int total, Span<byte> categories, Span<byte> rewards, Span<int> displayed)
        {
            int mode = -1;
            for (int candidate = 0; candidate < FilterModeCount; candidate++)
            {
                if (CountMatching(candidate, total, categories, rewards) == visibleCount)
                {
                    mode = candidate;
                    break;
                }
            }

            if (mode < 0)
            {
                // 没有规则能对上（可能是状态列表与图标数量短暂不同步），沿用上一次的规则避免闪烁
                mode = _lastFilterMode >= 0 ? _lastFilterMode : 0;

                if ((DateTime.Now - _lastFilterWarnTime).TotalSeconds > 5)
                {
                    _lastFilterWarnTime = DateTime.Now;
                    _pluginLog.Warning(
                        $"[{Name}] 找不到与可见图标数({visibleCount})匹配的筛选规则，暂用「{DescribeFilterMode(mode)}」，请用 /foyb dump 反馈。");
                }
            }
            else if (_lastFilterMode != mode)
            {
                _pluginLog.Debug($"[{Name}] 采用筛选规则「{DescribeFilterMode(mode)}」（可见图标 {visibleCount} 个）。");
            }

            _lastFilterMatched = mode >= 0;
            _lastFilterMode = mode;

            int count = 0;
            for (int i = 0; i < total && count < MaxIconSlots; i++)
            {
                if (MatchesFilter(mode, categories[i], rewards[i]))
                {
                    displayed[count++] = i;
                }
            }

            return count;
        }

        private static int FilterModeCount => 6;

        private static int CountMatching(int mode, int total, Span<byte> categories, Span<byte> rewards)
        {
            int count = 0;
            for (int i = 0; i < total && count < MaxIconSlots; i++)
            {
                if (MatchesFilter(mode, categories[i], rewards[i]))
                {
                    count++;
                }
            }

            return count;
        }

        /// <summary>
        /// 候选筛选规则。StatusCategory：1=强化 2=弱化；CanIncreaseRewards：1=食物/部队特效 2=有条件强化。
        /// </summary>
        private static bool MatchesFilter(int mode, byte category, byte reward)
        {
            return mode switch
            {
                0 => category == 1 && reward == 0,
                1 => category == 1 && reward != 1,
                2 => category == 1,
                3 => category != 2 && reward == 0,
                4 => reward == 0,
                5 => category != 2,
                _ => true,
            };
        }

        private static string DescribeFilterMode(int mode)
        {
            return mode switch
            {
                0 => "强化且非食物/非有条件",
                1 => "强化且非食物",
                2 => "强化",
                3 => "非弱化且非食物/非有条件",
                4 => "非食物/非有条件",
                5 => "非弱化",
                -1 => "未确定",
                _ => "全部状态",
            };
        }

        /// <summary>
        /// 首次进入时记录游戏自身的网格坐标；之后如果发现游戏重新排布过（坐标与我们写入的不同），就刷新基准值。
        /// </summary>
        private bool CaptureOrRefreshBase(AtkResNode** nodeList)
        {
            if (!_baseCaptured)
            {
                for (int slot = 0; slot < MaxIconSlots; slot++)
                {
                    var node = nodeList[FirstIconNodeIndex - slot];
                    if (node == null)
                    {
                        return false;
                    }

                    _baseX[slot] = node->X;
                    _baseY[slot] = node->Y;
                    _writtenValid[slot] = false;
                }

                // 前两个槽完全重合说明布局还没算出来，等下一帧
                if (Math.Abs(_baseX[0] - _baseX[1]) < 0.01f && Math.Abs(_baseY[0] - _baseY[1]) < 0.01f)
                {
                    return false;
                }

                _baseCaptured = true;
                return true;
            }

            for (int slot = 0; slot < MaxIconSlots; slot++)
            {
                if (!_writtenValid[slot])
                {
                    continue;
                }

                var node = nodeList[FirstIconNodeIndex - slot];
                if (node == null)
                {
                    continue;
                }

                if (Math.Abs(node->X - _writtenX[slot]) > CompareEpsilon ||
                    Math.Abs(node->Y - _writtenY[slot]) > CompareEpsilon)
                {
                    // 游戏重排过，读到的就是它自己的布局坐标
                    _baseX[slot] = node->X;
                    _baseY[slot] = node->Y;
                }

                _writtenValid[slot] = false;
            }

            return true;
        }

        private void RestoreAllSlots(AtkResNode** nodeList)
        {
            if (!_baseCaptured)
            {
                return;
            }

            for (int slot = 0; slot < MaxIconSlots; slot++)
            {
                var node = nodeList[FirstIconNodeIndex - slot];
                if (node == null)
                {
                    continue;
                }

                node->X = _baseX[slot];
                node->Y = _baseY[slot];

                if (_scaledNodes.Remove((nint)node))
                {
                    node->ScaleX = 1f;
                    node->ScaleY = 1f;
                }

                node->DrawFlags |= 1u;

                _writtenX[slot] = _baseX[slot];
                _writtenY[slot] = _baseY[slot];
                _writtenValid[slot] = true;
            }
        }

        /// <summary>
        /// 状态在数据表里的关键属性，缓存起来避免每帧读 Excel。
        /// </summary>
        private readonly record struct StatusKind(byte Category, byte Rewards, byte Priority, bool Hidden, bool Variant);

        private StatusKind GetStatusKind(IStatus status)
        {
            if (_statusKindCache.TryGetValue(status.StatusId, out var cached))
            {
                return cached;
            }

            byte category = 1;
            byte rewards = 0;
            byte priority = 0;
            bool hidden = false;
            bool variant = false;

            try
            {
                var data = status.GameData;
                if (data.IsValid && data.ValueNullable is { } row)
                {
                    category = row.StatusCategory;
                    rewards = row.CanIncreaseRewards;
                    priority = row.PartyListPriority;

                    // 图标为 0 的状态游戏不会画在状态栏里（多变迷宫的 3355/3356 就是这种）
                    hidden = row.Icon == 0;

                    // 多变迷宫的「设置多变XX」：技能携带标记，不是战斗增益
                    variant = IsVariantSettingStatus(row);
                }
            }
            catch (Exception ex)
            {
                _pluginLog.Warning($"[{Name}] 读取状态 {status.StatusId} 数据失败: {ex.Message}");
            }

            var result = new StatusKind(category, rewards, priority, hidden, variant);
            _statusKindCache[status.StatusId] = result;
            return result;
        }

        /// <summary>
        /// 判断是否为多变迷宫的「设置多变XX」标记状态（优先级 1~6，会常驻强化状态栏）。
        /// 名称前缀覆盖以后新增的多变技能；ID 兜底用于名称被改动的情况。
        /// </summary>
        private static bool IsVariantSettingStatus(Lumina.Excel.Sheets.Status row)
        {
            if (row.Name.ToString().StartsWith("设置多变", StringComparison.Ordinal))
            {
                return true;
            }

            return row.RowId is >= 3565 and <= 3569 or 4892;
        }

        /// <summary>
        /// 筛选规则和可见图标数对不上时，把完整状态列表写进日志，
        /// 之后看 dalamud.log 就能定位，不需要用户手动执行 /foyb dump。
        /// </summary>
        private void LogMismatchDiagnostics(int visibleCount)
        {
            if ((DateTime.Now - _lastDiagnosticLogTime).TotalSeconds < 30)
            {
                return;
            }

            _lastDiagnosticLogTime = DateTime.Now;

            var player = _objectTable.LocalPlayer;
            if (player == null)
            {
                return;
            }

            var sb = new StringBuilder();
            sb.AppendLine(
                $"[{Name}] 可见图标数({visibleCount})与状态列表对不上，暂用「{DescribeFilterMode(_lastFilterMode)}」。状态明细：");

            var selfId = player.EntityId;
            int index = 0;
            for (int i = 0; i < player.StatusList.Length; i++)
            {
                var status = player.StatusList[i];
                if (status == null || status.StatusId == 0)
                {
                    continue;
                }

                var kind = GetStatusKind(status);
                var name = "?";

                try
                {
                    var data = status.GameData;
                    if (data.IsValid && data.ValueNullable is { } row)
                    {
                        name = row.Name.ToString();
                    }
                }
                catch
                {
                    // 名称读不到就忽略
                }

                sb.AppendLine(
                    $"  #{index:D2} id={status.StatusId} {name} cat={kind.Category} rew={kind.Rewards} prio={kind.Priority} " +
                    $"iconHidden={kind.Hidden} variant={kind.Variant} src={status.SourceId:X8} 自身={(status.SourceId == selfId ? "是" : "否")}");
                index++;
            }

            _pluginLog.Info(sb.ToString());
        }

        private void DumpStatus()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"[{Name}] ===== 调试信息 =====");

            var player = _objectTable.LocalPlayer;
            if (player == null)
            {
                sb.AppendLine("未获取到本地玩家。");
            }
            else
            {
                sb.AppendLine($"玩家 EntityId={player.EntityId:X8}，StatusList.Length={player.StatusList.Length}（含空槽）");

                var entries = new List<(uint StatusId, string Name, byte Category, byte Rewards, byte Priority, bool IsSelf, bool Hidden, bool Variant, float Remaining)>();

                for (int i = 0; i < player.StatusList.Length; i++)
                {
                    var status = player.StatusList[i];
                    if (status == null || status.StatusId == 0)
                    {
                        continue;
                    }

                    var kind = GetStatusKind(status);
                    var name = "?";
                    try
                    {
                        var data = status.GameData;
                        if (data.IsValid && data.ValueNullable is { } row)
                        {
                            name = row.Name.ToString();
                        }
                    }
                    catch
                    {
                        // 名称读不到就忽略
                    }

                    bool isSelf = status.SourceId == player.EntityId;
                    entries.Add((status.StatusId, name, kind.Category, kind.Rewards, kind.Priority, isSelf, kind.Hidden, kind.Variant, status.RemainingTime));

                    sb.AppendLine(
                        $"状态[{i:D2}]: StatusId={status.StatusId} {name} cat={kind.Category} rewards={kind.Rewards} prio={kind.Priority} " +
                        $"iconHidden={kind.Hidden} variant={kind.Variant} " +
                        $"SourceId={status.SourceId:X8} 自身={(isSelf ? "是" : "否")} 剩余={status.RemainingTime:F1}");
                }

                sb.AppendLine(
                    $"有效状态数量={entries.Count}，当前筛选规则=「{DescribeFilterMode(_lastFilterMode)}」，" +
                    $"忽略多变技能状态={(_config.IgnoreVariantSkills ? "是" : "否")}");

                // 预测「强化状态」栏的显示顺序（去掉不显示的状态 + 按 PartyListPriority 降序）
                var ordered = new List<(uint StatusId, string Name, byte Priority, bool IsSelf, bool Variant)>();
                foreach (var entry in entries)
                {
                    if (entry.Hidden)
                    {
                        continue;
                    }

                    if (MatchesFilter(_lastFilterMode < 0 ? 1 : _lastFilterMode, entry.Category, entry.Rewards))
                    {
                        ordered.Add((entry.StatusId, entry.Name, entry.Priority, entry.IsSelf, entry.Variant));
                    }
                }

                ordered.Sort((a, b) => b.Priority.CompareTo(a.Priority));

                sb.AppendLine("预测「强化状态」栏显示顺序（游戏顺序，左→右）：");
                for (int i = 0; i < ordered.Count && i < MaxIconSlots; i++)
                {
                    var item = ordered[i];
                    bool ignore = _config.IgnoreVariantSkills && item.Variant && item.IsSelf;
                    sb.AppendLine(
                        $"  {i:D2}: {item.Name} (StatusId={item.StatusId} prio={item.Priority} 自身={(item.IsSelf ? "是" : "否")}" +
                        $"{(ignore ? " 插件忽略=是" : string.Empty)})");
                }

                sb.AppendLine($"排序模式={(_config.SortByRemainingTime ? "剩余时间升序" : "原生优先级")}");

                if (_config.SortByRemainingTime)
                {
                    sb.AppendLine("插件保持的自身Buff顺序（左→右）：");
                    if (_selfOrder.Count == 0)
                    {
                        sb.AppendLine("  （尚未建立，等下一帧）");
                    }
                    else
                    {
                        for (int i = 0; i < _selfOrder.Count; i++)
                        {
                            uint id = _selfOrder[i];
                            var entry = entries.Find(e => e.StatusId == id);
                            sb.AppendLine(
                                $"  {i:D2}: {entry.Name} (StatusId={id} 剩余={entry.Remaining:F1}" +
                                $"{(entry.Remaining <= 0f ? " 无倒计时" : string.Empty)})");
                        }
                    }
                }
            }

            foreach (var addonName in AllStatusAddons)
            {
                sb.AppendLine($"--- addon {addonName} ---");

                var addon = (AtkUnitBase*)_gameGui.GetAddonByName(addonName, 1).Address;
                if (addon == null)
                {
                    sb.AppendLine("  不存在");
                    continue;
                }

                var nodeList = addon->UldManager.NodeList;
                sb.AppendLine($"  就绪={addon->IsReady} 可见={addon->IsVisible} 节点数={addon->UldManager.NodeListCount}");

                if (nodeList == null)
                {
                    continue;
                }

                if (addonName == TargetAddonName)
                {
                    sb.AppendLine($"  可见图标槽={CountVisibleSlots(nodeList)}");
                }

                int limit = Math.Min((int)addon->UldManager.NodeListCount, 30);
                for (int i = 0; i < limit; i++)
                {
                    var node = nodeList[i];
                    if (node == null)
                    {
                        sb.AppendLine($"  node#{i:D2}: 空");
                        continue;
                    }

                    string extra = string.Empty;
                    if (i >= FirstIconNodeIndex - MaxIconSlots + 1 && i <= FirstIconNodeIndex)
                    {
                        int slot = FirstIconNodeIndex - i;
                        extra = $" [槽{slot:D2}]";
                    }

                    sb.AppendLine(
                        $"  node#{i:D2}{extra}: NodeId={node->NodeId} 类型={node->Type} X={node->X:F1} Y={node->Y:F1} " +
                        $"宽={node->Width} 高={node->Height} 缩放={node->ScaleX:F2} 可见={node->IsVisible()}");
                }
            }

            var text = sb.ToString();
            _pluginLog.Info(text);
            _chatGui.Print($"[{Name}] 调试信息已输出到日志（/xllog 查看）。");
        }
    }
}
