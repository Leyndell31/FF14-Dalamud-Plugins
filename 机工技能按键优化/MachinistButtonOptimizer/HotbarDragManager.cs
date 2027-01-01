using Dalamud.Bindings.ImGui;
using Dalamud.Game.Config;
using Dalamud.Hooking;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System.Numerics;

namespace MachinistButtonOptimizer
{
    /// <summary>
    /// 在设置窗口提供一个可拖到技能栏的真实“热弹”(HotShot 2872) 图标。
    /// 拖动由 ImGui 绘制，落点由技能栏的拖放滚过事件追踪，最后直接写入技能栏格子并保存。
    /// 这条路径与 Wrath Combo 1.0.4.29 的 #8004 图标拖放相同，绕过满级技能列表不能放热弹的限制。
    /// </summary>
    internal sealed unsafe class HotbarDragManager : IDisposable
    {
        private const string LogTag = "MachinistButtonOptimizer";
        private const uint HotShotIconId = 3003;
        private const string ReceiveEventSignature =
            "48 89 5C 24 ?? 48 89 6C 24 ?? 48 89 74 24 ?? 48 89 7C 24 ?? 41 56 48 83 EC 20 48 8B 7C 24 ?? 48 8B D9";

        private readonly ISigScanner _sigScanner;
        private readonly IGameInteropProvider _interop;
        private readonly IGameConfig _gameConfig;
        private readonly IObjectTable _objects;
        private readonly IClientState _clientState;
        private readonly ITextureProvider _textures;
        private readonly IPluginLog _pluginLog;

        private Hook<AddonActionBarBase.Delegates.ReceiveEvent>? _receiveEventHook;
        private ISharedImmediateTexture? _hotShotTexture;
        private (int Hotbar, int Slot)? _hoveredSlot;
        private uint _savedHotbarEmptyVisible;
        private bool _savedHotbarSetting;
        private bool _dragging;

        public HotbarDragManager(
            ISigScanner sigScanner,
            IGameInteropProvider interop,
            IGameConfig gameConfig,
            IObjectTable objects,
            IClientState clientState,
            ITextureProvider textures,
            IPluginLog pluginLog)
        {
            _sigScanner = sigScanner;
            _interop = interop;
            _gameConfig = gameConfig;
            _objects = objects;
            _clientState = clientState;
            _textures = textures;
            _pluginLog = pluginLog;

            try
            {
                _hotShotTexture = _textures.GetFromGameIcon(new GameIconLookup
                {
                    IconId = HotShotIconId,
                    HiRes = true,
                });
            }
            catch (Exception ex)
            {
                _pluginLog.Warning($"[{LogTag}] 读取热弹图标失败: {ex.Message}");
            }

            try
            {
                nint address = _sigScanner.ScanText(ReceiveEventSignature);
                if (address == IntPtr.Zero)
                {
                    _pluginLog.Warning($"[{LogTag}] 未找到技能栏拖放事件地址，热弹图标拖放不可用。");
                }
                else
                {
                    _receiveEventHook = _interop.HookFromAddress<AddonActionBarBase.Delegates.ReceiveEvent>(
                        address,
                        ReceiveEventDetour);
                    _receiveEventHook.Enable();
                }
            }
            catch (Exception ex)
            {
                _receiveEventHook?.Dispose();
                _receiveEventHook = null;
                _pluginLog.Error($"[{LogTag}] 安装技能栏拖放追踪钩子失败: {ex}");
            }
        }

        public void Dispose()
        {
            CancelDrag();

            if (_receiveEventHook is not null)
            {
                _receiveEventHook.Disable();
                _receiveEventHook.Dispose();
                _receiveEventHook = null;
            }
        }

        /// <summary>在设置窗口中绘制可按住拖动的热弹图标。</summary>
        public void DrawSource()
        {
            IDalamudTextureWrap? texture;
            try
            {
                texture = _hotShotTexture?.GetWrapOrDefault();
            }
            catch
            {
                texture = null;
            }

            if (texture is null)
            {
                ImGui.TextDisabled("热弹图标尚未加载，稍后重新打开设置窗口。");
                return;
            }

            ImGui.Image(texture.Handle, new Vector2(46f, 46f));
            if (ImGui.IsItemHovered())
            {
                if (!_dragging && _clientState.IsLoggedIn && _objects.LocalPlayer is not null &&
                    ImGui.IsMouseDown(ImGuiMouseButton.Left))
                {
                    BeginDrag();
                }

                ImGui.BeginTooltip();
                ImGui.TextUnformatted("热弹（大威力技能专用入口）");
                ImGui.TextUnformatted("按住鼠标左键，拖到技能栏格子上松开。");
                ImGui.EndTooltip();
            }

            ImGui.SameLine();
            ImGui.BeginGroup();
            ImGui.TextUnformatted("按住这个热弹图标，拖到技能栏");
            ImGui.TextDisabled("拖动时会临时显示空技能栏格；放到已有技能的格子上会覆盖它。");
            ImGui.EndGroup();
        }

        /// <summary>每帧在所有插件窗口之后调用，画拖动中的图标并处理松开鼠标。</summary>
        public void DrawOverlay()
        {
            if (!_dragging)
            {
                return;
            }

            if (!_clientState.IsLoggedIn || _objects.LocalPlayer is null)
            {
                CancelDrag();
                return;
            }

            IDalamudTextureWrap? texture;
            try
            {
                texture = _hotShotTexture?.GetWrapOrDefault();
            }
            catch
            {
                texture = null;
            }

            if (texture is null)
            {
                CancelDrag();
                return;
            }

            Vector2 mousePosition = ImGui.GetMousePos();
            mousePosition.X -= 5f;
            mousePosition.Y -= 5f;
            ImGui.SetNextWindowPos(mousePosition);
            ImGui.SetNextWindowBgAlpha(0.5f);
            ImGui.Begin(
                "###MachinistButtonOptimizerHotShotDrag",
                ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.AlwaysAutoResize);
            ImGui.Image(texture.Handle, new Vector2(50f, 50f));
            ImGui.End();

            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left) || ImGui.IsMouseReleased(ImGuiMouseButton.Left))
            {
                FinishDrag(true);
            }
        }

        private void BeginDrag()
        {
            if (_dragging)
            {
                return;
            }

            try
            {
                if (_gameConfig.TryGet(UiControlOption.HotbarEmptyVisible, out uint saved))
                {
                    _savedHotbarEmptyVisible = saved;
                    _savedHotbarSetting = true;
                    _gameConfig.Set(UiControlOption.HotbarEmptyVisible, 1u);
                }
            }
            catch (Exception ex)
            {
                _pluginLog.Warning($"[{LogTag}] 临时显示空技能栏格失败: {ex.Message}");
            }

            _hoveredSlot = null;
            _dragging = true;
        }

        private void FinishDrag(bool allowDrop)
        {
            if (!_dragging)
            {
                return;
            }

            (int Hotbar, int Slot)? target = allowDrop ? _hoveredSlot : null;
            try
            {
                if (target is { } value)
                {
                    PlaceHotShot(value.Hotbar, value.Slot);
                }
            }
            catch (Exception ex)
            {
                _pluginLog.Error($"[{LogTag}] 把热弹放入技能栏失败: {ex}");
            }
            finally
            {
                _dragging = false;
                _hoveredSlot = null;
                RestoreHotbarSetting();
            }
        }

        private void CancelDrag() => FinishDrag(false);

        private void RestoreHotbarSetting()
        {
            if (!_savedHotbarSetting)
            {
                return;
            }

            try
            {
                _gameConfig.Set(UiControlOption.HotbarEmptyVisible, _savedHotbarEmptyVisible);
            }
            catch (Exception ex)
            {
                _pluginLog.Warning($"[{LogTag}] 恢复技能栏空格显示设置失败: {ex.Message}");
            }
            finally
            {
                _savedHotbarSetting = false;
            }
        }

        private void PlaceHotShot(int hotbar, int slot)
        {
            var player = _objects.LocalPlayer;
            var hotbarModule = RaptureHotbarModule.Instance();
            if (player is null || hotbarModule is null)
            {
                return;
            }

            // 先改当前显示的技能栏格子，再复制出来写进保存数据。
            // 不能先复制、只对副本 Set：那样只会保存一个看不见的副本，界面上的格子仍是空的。
            hotbarModule->Hotbars[hotbar].Slots[slot].Set(
                RaptureHotbarModule.HotbarSlotType.Action,
                DecisionLogic.HotShot);
            var actualSlot = hotbarModule->Hotbars[hotbar].Slots[slot];
            hotbarModule->WriteSavedSlot(
                (uint)player.ClassJob.RowId,
                (uint)hotbar,
                (uint)slot,
                &actualSlot,
                ignoreSharedHotbars: false,
                isPvpSlot: _clientState.IsPvP);

            _pluginLog.Info(
                $"[{LogTag}] 已将专用热弹入口(2872)放到技能栏 {hotbar}/{slot}，现场格子 CommandId={hotbarModule->Hotbars[hotbar].Slots[slot].CommandId}。");
        }

        private void ReceiveEventDetour(
            AddonActionBarBase* thisPtr,
            AtkEventType eventType,
            int eventParam,
            AtkEvent* atkEvent,
            AtkEventData* atkEventData)
        {
            try
            {
                if (_dragging)
                {
                    if (eventType == AtkEventType.DragDropRollOver)
                    {
                        _hoveredSlot = (thisPtr->RaptureHotbarId, eventParam);
                    }
                    else if (eventType == AtkEventType.DragDropRollOut)
                    {
                        _hoveredSlot = null;
                    }
                }
            }
            catch (Exception ex)
            {
                _pluginLog.Warning($"[{LogTag}] 读取技能栏拖放落点失败: {ex.Message}");
            }

            _receiveEventHook?.Original(thisPtr, eventType, eventParam, atkEvent, atkEventData);
        }
    }
}
