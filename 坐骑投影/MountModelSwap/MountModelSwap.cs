using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Command;
using Dalamud.Hooking;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Sound;

namespace MountModelSwap;

/// <summary> 把目标坐骑的模型、音效和骑乘姿势投影到本地坐骑上。 </summary>
public sealed unsafe class MountModelSwap : IDalamudPlugin
{
    public string Name => "MountModelSwap";

    private const string CommandName = "/mtrial";

    private readonly ICommandManager _commands;
    private readonly IPluginLog _log;
    private readonly IChatGui _chat;
    private readonly IFramework _framework;
    private readonly IClientState _clientState;
    private readonly ICondition _condition;
    private readonly IObjectTable _objects;
    private readonly IGameInteropProvider _interop;
    private readonly IDataManager _data;
    private readonly IDalamudPluginInterface _pluginInterface;
    private readonly PluginConfiguration _config;
    private readonly MountCatalog _mounts;

    private int _targetMountId;
    private int _appliedMountId;
    private int _realMountId;
    private int _watchedMountId = -1;
    private bool _pendingApply;
    private bool _wasMounted;
    private bool _suppressRebuildSound;
    private bool _rebuildAsSummon;
    private bool _uiOpen;
    private string _search = string.Empty;

    private Hook<PlaySoundDelegate>? _soundHook;
    private Hook<UseActionDelegate>? _actionHook;
    private int _actionLogCount;
    private byte[]? _realWhistleLower;
    private readonly List<byte[]> _realByeMatchers = [];
    private readonly List<byte[]> _switchMatchers = [];
    private bool _switchMode;
    private bool _switchSoundPlayed;
    private IntPtr _targetWhistlePtr;
    private IntPtr _targetByePtr;
    private int _replacedCount;

    /// <summary> SoundManager.PlaySound 的签名。bool 参数用 byte 表示，保持与原生一致的 1 字节。 </summary>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint PlaySoundDelegate(nint manager, nint path, float volume, uint a3, float a4, float a5, float a6, float a7,
        int a8, uint a9, byte a10, int a11, byte a12, int a13, byte a14, byte a15, byte a16, byte a17);

    /// <summary> ActionManager.UseAction 的签名，ActionType 与 UseActionMode 都是 int 枚举。 </summary>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte UseActionDelegate(nint manager, int actionType, uint actionId, ulong targetId, uint extraParam, int mode,
        uint comboRouteId, nint outOptAreaTargeted);

    public MountModelSwap(ICommandManager commands, IPluginLog log, IChatGui chat, IFramework framework, IClientState clientState,
        ICondition condition, IObjectTable objects, IGameInteropProvider interop, IDataManager data,
        IDalamudPluginInterface pluginInterface)
    {
        _commands = commands;
        _log = log;
        _chat = chat;
        _framework = framework;
        _clientState = clientState;
        _condition = condition;
        _objects = objects;
        _interop = interop;
        _data = data;
        _pluginInterface = pluginInterface;
        _mounts = new MountCatalog(data, log);

        _config = _pluginInterface.GetPluginConfig() as PluginConfiguration ?? new PluginConfiguration();

        _commands.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "/mtrial 打开窗口；/mtrial <坐骑ID> 投影；/mtrial off 解除投影；/mtrial status 状态。",
        });
        _framework.Update += OnFrameworkUpdate;
        _clientState.TerritoryChanged += OnTerritoryChanged;
        _pluginInterface.UiBuilder.Draw += DrawUi;
        _pluginInterface.UiBuilder.OpenMainUi += OpenUi;
        _pluginInterface.UiBuilder.OpenConfigUi += OpenUi;

        if (_config.TargetMountId > 0)
        {
            _targetMountId = _config.TargetMountId;
            _realMountId = _config.RealMountId;
            _appliedMountId = _config.TargetMountId;
            _pendingApply = true;
            EnsureSoundHook();
            _log.Info($"[MountModelSwap] 恢复上次的投影目标 {_targetMountId}。");
        }

        _log.Info("[MountModelSwap] 已加载。");
    }

    private void OnCommand(string command, string args)
    {
        try
        {
            var arg = args.Trim();
            switch (arg)
            {
                case "":
                case "ui":
                    _uiOpen = !_uiOpen;
                    return;
                case "help":
                    Chat("用法：/mtrial 打开窗口；/mtrial <坐骑ID> 投影；/mtrial off 解除投影；/mtrial status 状态。");
                    return;
                case "off":
                case "reset":
                    ClearTarget();
                    return;
                case "status":
                    LogStatus();
                    return;
            }

            if (!int.TryParse(arg, out var mountId) || mountId <= 0 || mountId > 1000)
            {
                Chat("坐骑 ID 无效，应为 1~1000 的数字。");
                return;
            }

            SetTarget(mountId);
        }
        catch (Exception ex)
        {
            _log.Error($"[MountModelSwap] 命令处理异常: {ex}");
            Chat("命令执行出错，详见日志。");
        }
    }

    private void SetTarget(int mountId)
    {
        _targetMountId = mountId;
        _config.TargetMountId = mountId;
        SaveConfig();

        EnsureSoundHook();

        _pendingApply = !Apply(mountId, true);
    }

    private void ClearTarget()
    {
        _targetMountId = 0;
        _pendingApply = false;
        _config.TargetMountId = 0;
        _config.RealMountId = 0;
        SaveConfig();
        StopSoundHook();
        Restore();
        Chat("已解除投影。");
    }

    private void SaveConfig()
        => _pluginInterface.SavePluginConfig(_config);

    private void OnFrameworkUpdate(IFramework framework)
    {
        try
        {
            var mounted = _condition[ConditionFlag.Mounted];
            if (mounted && !_wasMounted)
                _pendingApply = true;
            if (mounted && _pendingApply && _targetMountId > 0)
            {
                _pendingApply = !Apply(_targetMountId, false);
            }

            if (!mounted && _wasMounted)
            {
                _appliedMountId = 0;
                _realMountId = 0;
                if (_config.RealMountId != 0)
                {
                    _config.RealMountId = 0;
                    SaveConfig();
                }
            }

            _wasMounted = mounted;

            // 召唤新坐骑时 MountId 会先变化，尽量在哨声播放前把音效映射刷新到新坐骑。
            WatchMountId();
        }
        catch (Exception ex)
        {
            _log.Error($"[MountModelSwap] 更新异常: {ex}");
        }
    }

    private void WatchMountId()
    {
        if (_targetMountId <= 0)
            return;

        var player = GetPlayer();
        if (player == null)
            return;

        var current = player->Mount.MountId;
        if (current == _watchedMountId)
            return;

        _watchedMountId = current;
        if (current > 0 && current != _targetMountId && GetWhistleName(current) is not null)
            RefreshSoundPaths(current, _targetMountId);
    }

    private void OnTerritoryChanged(uint territoryId)
    {
        // 换图后客户端会按本地 MountId 重建坐骑，这里在下一帧确认并重新投影。
        _pendingApply = true;
    }

    /// <summary> 记录真实 MountId，重建目标坐骑的模型，并把本地 MountId 指向目标。 </summary>
    private bool Apply(int mountId, bool announce)
    {
        var player = GetPlayer();
        if (player == null)
        {
            return false;
        }

        if (!player->IsMounted())
        {
            if (announce)
                Chat($"当前未骑乘，骑上坐骑后会自动投影 {mountId}。");
            return false;
        }

        var container = &player->Mount;
        var mountObject = container->MountObject;
        if (mountObject == null)
        {
            return false;
        }

        var currentId = container->MountId;
        // 当前 ID 还是上一次投影的目标时，真实坐骑要用已记录的值，不能拿当前值顶替。
        var realId = currentId == _appliedMountId && _realMountId > 0 ? _realMountId : currentId;

        // 已经投影过、且当前 ID 就是目标：换图重建时不必重复处理。
        if (_appliedMountId == mountId && currentId == mountId)
        {
            if (announce)
                Chat($"已投影 {_mounts.Label(mountId)}。");
            return true;
        }

        var beforeChara = mountObject->ModelContainer.ModelCharaId;
        var beforeSkeleton = mountObject->ModelContainer.ModelSkeletonId;

        // 从投影 A 切到 B 时，游戏拆掉旧坐骑 A 会播放 A 的下马音；把这声换成 B 的召唤音。
        var previousDisplay = currentId == _appliedMountId && _appliedMountId > 0 ? currentId : 0;

        // 先建立音效映射，重建过程中游戏触发的真实坐骑音效才会被识别并静音。
        RefreshSoundPaths(realId, mountId);
        _switchMatchers.Clear();
        _switchSoundPlayed = false;
        _switchMode = previousDisplay > 0 && previousDisplay != mountId && PrepareSwitchSound(previousDisplay);

        _rebuildAsSummon = true;
        try
        {
            container->CreateAndSetupMount((short)mountId, 0, 0, 0, 0, 0, 0);
        }
        finally
        {
            _rebuildAsSummon = false;
        }

        var afterObject = container->MountObject;
        var afterChara = afterObject != null ? afterObject->ModelContainer.ModelCharaId : -1;
        var afterSkeleton = afterObject != null ? afterObject->ModelContainer.ModelSkeletonId : -1;

        // 投影：本地 MountId 指向目标坐骑，让模型、姿势、座位都跟随目标；服务端记录不受影响。
        container->MountId = (ushort)mountId;
        _realMountId = realId;
        _appliedMountId = mountId;
        if (_config.RealMountId != realId)
        {
            _config.RealMountId = realId;
            SaveConfig();
        }

        _log.Info(
            $"[MountModelSwap] 投影 {mountId}：真实坐骑 {realId}；模型 {beforeChara}/{beforeSkeleton} -> {afterChara}/{afterSkeleton}；" +
            $"本地 MountId 保持为 {container->MountId}。");
        if (announce)
            Chat($"已投影 {_mounts.Label(mountId)}。");
        return true;
    }

    /// <summary> 用真实 MountId 重建一次模型，尽量把外观还原。 </summary>
    private void Restore()
    {
        var player = GetPlayer();
        if (player == null || !player->IsMounted())
            return;

        var container = &player->Mount;
        var currentId = container->MountId;
        var visualId = _appliedMountId > 0 ? _appliedMountId : currentId;
        var realId = currentId == visualId && _realMountId > 0 ? _realMountId : currentId;
        _appliedMountId = 0;
        _realMountId = 0;
        if (visualId == realId)
            return;

        var beforeChara = container->MountObject != null ? container->MountObject->ModelContainer.ModelCharaId : -1;

        // MountId 已是真实值，CreateAndSetupMount 会直接跳过；先改成当前显示的目标 ID 逼它重建，再写回。
        container->MountId = (ushort)visualId;
        _suppressRebuildSound = true;
        try
        {
            container->CreateAndSetupMount((short)realId, 0, 0, 0, 0, 0, 0);
        }
        finally
        {
            _suppressRebuildSound = false;
        }

        container->MountId = (ushort)realId;

        var afterChara = container->MountObject != null ? container->MountObject->ModelContainer.ModelCharaId : -1;
        _log.Info($"[MountModelSwap] 还原：模型 {beforeChara} -> {afterChara}（真实坐骑 {realId}）。");

        if (_config.RealMountId != 0)
        {
            _config.RealMountId = 0;
            SaveConfig();
        }
    }

    private void LogStatus()
    {
        var player = GetPlayer();
        if (player == null)
        {
            Chat("未登录。");
            return;
        }

        var container = &player->Mount;
        var mountObject = container->MountObject;
        var chara = mountObject != null ? mountObject->ModelContainer.ModelCharaId : -1;
        var skeleton = mountObject != null ? mountObject->ModelContainer.ModelSkeletonId : -1;
        Chat($"骑乘={player->IsMounted()}，MountId={container->MountId}，模型={chara}/{skeleton}，" +
             $"投影={(_targetMountId > 0 ? _targetMountId.ToString() : "无")}");
    }

    private void DrawUi()
    {
        if (!_uiOpen)
            return;

        try
        {
            DrawUiInternal();
        }
        catch (Exception ex)
        {
            _log.Error($"[MountModelSwap] 界面绘制异常: {ex}");
        }
    }

    private void DrawUiInternal()
    {
        ImGui.SetNextWindowSize(new Vector2(460, 560), ImGuiCond.FirstUseEver);
        var open = _uiOpen;
        if (!ImGui.Begin("坐骑投影###MountModelSwap", ref open, ImGuiWindowFlags.None))
        {
            ImGui.End();
            _uiOpen = open;
            return;
        }

        _uiOpen = open;

        var current = _mounts.Find(_targetMountId);
        ImGui.Text(current is null ? "当前投影：无" : $"当前投影：{current.Value.Name}（{current.Value.Id}）");

        if (current is not null && ImGui.Button("解除投影", new Vector2(110, 0)))
            ClearTarget();

        ImGui.Separator();
        ImGui.SetNextItemWidth(-1);
        ImGui.InputText("##search", ref _search, 128);
        ImGui.Separator();

        ImGui.BeginChild("##list", new Vector2(0, 420), true, ImGuiWindowFlags.None);
        foreach (var mount in FilteredMounts())
        {
            if (ImGui.Selectable($"{mount.Name}（{mount.Id}）", mount.Id == _targetMountId))
                SetTarget((int)mount.Id);
        }

        ImGui.EndChild();

        ImGui.Text($"共 {_mounts.All.Count} 只坐骑；输入名字或 ID 过滤。");
        ImGui.End();
    }

    private IEnumerable<MountInfo> FilteredMounts()
    {
        var search = _search.Trim();
        if (search.Length == 0)
            return _mounts.All;

        return _mounts.All.Where(m =>
            m.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || m.Id.ToString().Contains(search));
    }

    /// <summary> 装上 PlaySound 钩子，用于替换上下坐骑音效。 </summary>
    private void EnsureSoundHook()
    {
        if (_soundHook != null)
            return;

        try
        {
            var address = SoundManager.Addresses.PlaySound.Value;
            if (address == IntPtr.Zero)
            {
                Chat("音效替换不可用（PlaySound 地址为空），投影不受影响。");
                return;
            }

            _soundHook = _interop.HookFromAddress(address, new PlaySoundDelegate(PlaySoundDetour));
            _soundHook.Enable();
            _log.Info($"[MountModelSwap] 音效替换已启用（PlaySound @ 0x{address.ToInt64():X}）。");
            EnsureActionHook();
        }
        catch (Exception ex)
        {
            _soundHook?.Dispose();
            _soundHook = null;
            _log.Error($"[MountModelSwap] 音效钩子安装失败: {ex}");
            Chat("音效替换安装失败，投影不受影响。");
        }
    }

    private void StopSoundHook()
    {
        _soundHook?.Dispose();
        _soundHook = null;
        _actionHook?.Dispose();
        _actionHook = null;
        _realWhistleLower = null;
        _realByeMatchers.Clear();
        _switchMatchers.Clear();
        _switchMode = false;
        _switchSoundPlayed = false;
        FreeTargetBuffers();
    }

    /// <summary> 挂 ActionManager.UseAction：召唤坐骑动作执行前先刷新音效映射，让动作内的哨声直接是目标坐骑的。 </summary>
    private void EnsureActionHook()
    {
        if (_actionHook != null)
            return;

        try
        {
            var address = ActionManager.Addresses.UseAction.Value;
            if (address == IntPtr.Zero)
            {
                _log.Warning("[MountModelSwap] UseAction 地址为空，跳过召唤音提前替换。");
                return;
            }

            _actionHook = _interop.HookFromAddress(address, new UseActionDelegate(UseActionDetour));
            _actionHook.Enable();
            _log.Info($"[MountModelSwap] 召唤动作钩子已启用（UseAction @ 0x{address.ToInt64():X}）。");
        }
        catch (Exception ex)
        {
            _actionHook?.Dispose();
            _actionHook = null;
            _log.Error($"[MountModelSwap] 召唤动作钩子安装失败: {ex}");
        }
    }

    private byte UseActionDetour(nint manager, int actionType, uint actionId, ulong targetId, uint extraParam, int mode, uint comboRouteId,
        nint outOptAreaTargeted)
    {
        try
        {
            if (actionType == (int)ActionType.Mount && _targetMountId > 0)
            {
                if (_actionLogCount < 15)
                {
                    ++_actionLogCount;
                    _log.Debug($"[MountModelSwap] 召唤动作：mountId={actionId}");
                }

                if (actionId > 0 && actionId <= 1000)
                {
                    _watchedMountId = (int)actionId;
                    _realMountId = (int)actionId;
                    RefreshSoundPaths((int)actionId, _targetMountId);
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error($"[MountModelSwap] 召唤动作处理异常: {ex}");
        }

        return _actionHook is null
            ? (byte)0
            : _actionHook.Original(manager, actionType, actionId, targetId, extraParam, mode, comboRouteId, outOptAreaTargeted);
    }

    /// <summary> 根据真实坐骑和目标坐骑刷新音效路径。 </summary>
    private void RefreshSoundPaths(int realId, int targetId)
    {
        _realWhistleLower = null;
        _realByeMatchers.Clear();

        var realName = GetWhistleName(realId);
        var targetName = GetWhistleName(targetId);
        if (realName is null || targetName is null)
        {
            FreeTargetBuffers();
            _log.Warning($"[MountModelSwap] 音效路径缺失：真实 {realId}={realName ?? "null"}，目标 {targetId}={targetName ?? "null"}。");
            return;
        }

        var targetWhistle = BuildCallFile(targetName);
        var targetBye = FindExistingFile(targetName);

        var newWhistle = Marshal.StringToCoTaskMemUTF8(targetWhistle);
        var newBye = targetBye is null ? IntPtr.Zero : Marshal.StringToCoTaskMemUTF8(targetBye);

        var oldWhistle = _targetWhistlePtr;
        var oldBye = _targetByePtr;
        _targetWhistlePtr = newWhistle;
        _targetByePtr = newBye;

        _realWhistleLower = LowerBytes(BuildCallFile(realName));
        foreach (var candidate in ByeCandidates(realName))
            _realByeMatchers.Add(LowerBytes(candidate));

        if (oldWhistle != IntPtr.Zero)
            Marshal.FreeCoTaskMem(oldWhistle);
        if (oldBye != IntPtr.Zero)
            Marshal.FreeCoTaskMem(oldBye);

        _log.Debug($"[MountModelSwap] 音效映射：{realName} -> {targetName}；目标下马音：{targetBye ?? "无"}；" +
                  $"真实下马候选 {_realByeMatchers.Count} 个。");
    }

    /// <summary> 切换投影时，把旧坐骑 A 的召唤/下马音路径放进临时匹配表，命中后换成新坐骑的召唤音。 </summary>
    private bool PrepareSwitchSound(int previousId)
    {
        var name = GetWhistleName(previousId);
        if (name is null)
        {
            _log.Debug($"[MountModelSwap] 旧投影 {previousId} 没有音效名，切换音保持原样。");
            return false;
        }

        _switchMatchers.Add(LowerBytes(BuildCallFile(name)));
        foreach (var candidate in ByeCandidates(name))
            _switchMatchers.Add(LowerBytes(candidate));

        _log.Debug($"[MountModelSwap] 切换音候选：{previousId} 共 {_switchMatchers.Count} 条路径。");
        return true;
    }

    private string? FindExistingFile(string whistleName)
    {
        foreach (var candidate in ByeCandidates(whistleName))
        {
            if (_data.FileExists(candidate))
                return candidate;
        }

        return null;
    }

    private void FreeTargetBuffers()
    {
        if (_targetWhistlePtr != IntPtr.Zero)
        {
            Marshal.FreeCoTaskMem(_targetWhistlePtr);
            _targetWhistlePtr = IntPtr.Zero;
        }

        if (_targetByePtr != IntPtr.Zero)
        {
            Marshal.FreeCoTaskMem(_targetByePtr);
            _targetByePtr = IntPtr.Zero;
        }
    }

    private string? GetWhistleName(int mountId)
        => _mounts.GetWhistle(mountId);

    /// <summary> 召唤音文件：名字直接加 .scd。 </summary>
    private static string BuildCallFile(string whistleName)
        => $"sound/battle/etc/{whistleName}.scd";

    /// <summary> 下马音有两大类命名：Whistle→Bye 和 _call→_bye。 </summary>
    private static IEnumerable<string> ByeCandidates(string whistleName)
    {
        if (whistleName.EndsWith("Whistle", StringComparison.OrdinalIgnoreCase))
        {
            var stem = whistleName[..^"Whistle".Length];
            yield return $"sound/battle/etc/{stem}Bye.scd";
            yield return $"sound/battle/etc/{stem}bye.scd";
        }

        if (whistleName.EndsWith("_call", StringComparison.OrdinalIgnoreCase))
        {
            var stem = whistleName[..^"_call".Length];
            yield return $"sound/battle/etc/{stem}_bye.scd";
            yield return $"sound/battle/etc/{stem}Bye.scd";
        }

        yield return $"sound/battle/etc/{whistleName}_bye.scd";
    }

    private static byte[] LowerBytes(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        for (var i = 0; i < bytes.Length; ++i)
        {
            if (bytes[i] is >= (byte)'A' and <= (byte)'Z')
                bytes[i] += 32;
        }

        return bytes;
    }

    private nint PlaySoundDetour(nint manager, nint path, float volume, uint a3, float a4, float a5, float a6, float a7, int a8, uint a9,
        byte a10, int a11, byte a12, int a13, byte a14, byte a15, byte a16, byte a17)
    {
        try
        {
            if (path != 0)
            {
                // 切换投影：拆旧坐骑时播放的是旧坐骑的下马音，这里换成新坐骑的召唤音，且一次切换只响一次。
                if (_rebuildAsSummon && _switchMode && _targetWhistlePtr != IntPtr.Zero && MatchesAny(path, _switchMatchers))
                {
                    if (_switchSoundPlayed)
                    {
                        return _soundHook is null
                            ? 0
                            : _soundHook.Original(manager, path, 0f, a3, a4, a5, a6, a7, a8, a9, a10, a11, a12, a13, a14, a15, a16,
                                a17);
                    }

                    _switchSoundPlayed = true;
                    _log.Info($"[MountModelSwap] 切换音替换：{Marshal.PtrToStringUTF8(path)} -> 新坐骑召唤音");
                    return _soundHook is null
                        ? 0
                        : _soundHook.Original(manager, _targetWhistlePtr, volume, a3, a4, a5, a6, a7, a8, a9, a10, a11, a12, a13, a14,
                            a15, a16, a17);
                }

                var replacement = ResolveReplacement(path);
                if (replacement != 0)
                {
                    if (_rebuildAsSummon && _targetWhistlePtr != IntPtr.Zero)
                    {
                        // 同一次切换里已经响过新坐骑的召唤音，后面的旧坐骑音静音，避免叠音。
                        if (_switchMode && _switchSoundPlayed)
                        {
                            return _soundHook is null
                                ? 0
                                : _soundHook.Original(manager, path, 0f, a3, a4, a5, a6, a7, a8, a9, a10, a11, a12, a13, a14, a15,
                                    a16, a17);
                        }

                        if (_switchMode)
                            _switchSoundPlayed = true;

                        _log.Debug($"[MountModelSwap] 投影音效：{Marshal.PtrToStringUTF8(path)} -> {Marshal.PtrToStringUTF8(_targetWhistlePtr)}");
                        return _soundHook is null
                            ? 0
                            : _soundHook.Original(manager, _targetWhistlePtr, volume, a3, a4, a5, a6, a7, a8, a9, a10, a11, a12, a13, a14,
                                a15, a16, a17);
                    }

                    if (_suppressRebuildSound)
                    {
                        return _soundHook is null
                            ? 0
                            : _soundHook.Original(manager, path, 0f, a3, a4, a5, a6, a7, a8, a9, a10, a11, a12, a13, a14, a15, a16,
                                a17);
                    }

                    if (_replacedCount < 20)
                    {
                        ++_replacedCount;
                        _log.Debug(
                            $"[MountModelSwap] 音效替换：{Marshal.PtrToStringUTF8(path)} -> {Marshal.PtrToStringUTF8(replacement)}");
                    }

                    path = replacement;
                }
            }
        }
        catch (Exception ex)
        {
            _log.Error($"[MountModelSwap][Sound] 替换异常: {ex.Message}");
        }

        return _soundHook is null
            ? 0
            : _soundHook.Original(manager, path, volume, a3, a4, a5, a6, a7, a8, a9, a10, a11, a12, a13, a14, a15, a16, a17);
    }

    private nint ResolveReplacement(nint path)
    {
        var whistle = _realWhistleLower;
        if (whistle is not null && PathEqualsIgnoreCase(path, whistle))
            return _targetWhistlePtr;

        foreach (var bye in _realByeMatchers)
        {
            if (PathEqualsIgnoreCase(path, bye))
                return _targetByePtr;
        }

        return 0;
    }

    private static bool MatchesAny(nint path, List<byte[]> matchers)
    {
        foreach (var matcher in matchers)
        {
            if (PathEqualsIgnoreCase(path, matcher))
                return true;
        }

        return false;
    }

    private static bool PathEqualsIgnoreCase(nint path, byte[] expectedLower)
    {
        var pointer = (byte*)path;
        for (var i = 0; i < expectedLower.Length; ++i)
        {
            var c = pointer[i];
            if (c is >= (byte)'A' and <= (byte)'Z')
                c += 32;

            if (c != expectedLower[i])
                return false;
        }

        return pointer[expectedLower.Length] == 0;
    }

    private Character* GetPlayer()
    {
        var local = _objects.LocalPlayer;
        return local == null ? null : (Character*)local.Address;
    }

    private void Chat(string message)
        => _chat.Print($"[坐骑投影] {message}");

    private void OpenUi()
        => _uiOpen = true;

    public void Dispose()
    {
        Restore();
        StopSoundHook();
        _framework.Update -= OnFrameworkUpdate;
        _clientState.TerritoryChanged -= OnTerritoryChanged;
        _pluginInterface.UiBuilder.Draw -= DrawUi;
        _pluginInterface.UiBuilder.OpenMainUi -= OpenUi;
        _pluginInterface.UiBuilder.OpenConfigUi -= OpenUi;
        _commands.RemoveHandler(CommandName);
        _log.Info("[MountModelSwap] 已卸载。");
    }
}
