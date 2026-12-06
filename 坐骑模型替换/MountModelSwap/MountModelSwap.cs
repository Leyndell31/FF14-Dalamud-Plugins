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

/// <summary> 只替换坐骑的渲染模型与上下坐骑音效，不改变真实的骑乘状态。 </summary>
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

    private int _targetMountId;
    private int _appliedMountId;
    private int _watchedMountId = -1;
    private bool _pendingApply;
    private bool _wasMounted;
    private bool _useSetupOnly;
    private bool _suppressRebuildSound;
    private bool _rebuildAsSummon;
    private bool _uiOpen;
    private string _search = string.Empty;

    private Hook<PlaySoundDelegate>? _soundHook;
    private Hook<UseActionDelegate>? _actionHook;
    private int _actionLogCount;
    private byte[]? _realWhistleLower;
    private readonly List<byte[]> _realByeMatchers = [];
    private IntPtr _targetWhistlePtr;
    private IntPtr _targetByePtr;
    private int _replacedCount;
    private int _diagCount;
    private readonly HashSet<string> _knownMountSounds = [];
    private bool _wasMounting;
    private bool _muteFirstSummon;
    private long _muteUntil;
    private int _muteCount;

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

        _config = _pluginInterface.GetPluginConfig() as PluginConfiguration ?? new PluginConfiguration();

        _commands.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "/mtrial 打开窗口；/mtrial <坐骑ID> 试用；/mtrial off 取消；/mtrial status 状态。",
        });
        _framework.Update += OnFrameworkUpdate;
        _clientState.TerritoryChanged += OnTerritoryChanged;
        _pluginInterface.UiBuilder.Draw += DrawUi;
        _pluginInterface.UiBuilder.OpenMainUi += OpenUi;
        _pluginInterface.UiBuilder.OpenConfigUi += OpenUi;

        if (_config.TargetMountId > 0)
        {
            _targetMountId = _config.TargetMountId;
            _pendingApply = true;
            if (_config.ReplaceMountSound)
                EnsureSoundHook();
            _log.Info($"[MountModelSwap] 恢复上次的目标坐骑 {_targetMountId}。");
        }

        BuildKnownMountSounds();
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
                    Chat("用法：/mtrial 打开窗口；/mtrial <坐骑ID> 试用；/mtrial setup <ID> 只重设模型；/mtrial off 取消；/mtrial status 状态。");
                    return;
                case "off":
                case "reset":
                    ClearTarget();
                    return;
                case "status":
                    LogStatus();
                    return;
                case "sounddebug":
                    Chat("音效替换已内置：试用期间会自动替换真实坐骑的召唤/下马音效。");
                    return;
            }

            var useSetupOnly = false;
            if (arg.StartsWith("setup ", StringComparison.OrdinalIgnoreCase))
            {
                useSetupOnly = true;
                arg = arg[6..].Trim();
            }

            if (!int.TryParse(arg, out var mountId) || mountId <= 0 || mountId > 1000)
            {
                Chat("坐骑 ID 无效，应为 1~1000 的数字。");
                return;
            }

            SetTarget(mountId, useSetupOnly);
        }
        catch (Exception ex)
        {
            _log.Error($"[MountModelSwap] 命令处理异常: {ex}");
            Chat("命令执行出错，详见日志。");
        }
    }

    private void SetTarget(int mountId, bool useSetupOnly = false)
    {
        _targetMountId = mountId;
        _useSetupOnly = useSetupOnly;
        _config.TargetMountId = mountId;
        SaveConfig();

        if (_config.ReplaceMountSound)
            EnsureSoundHook();
        else
            StopSoundHook();

        var info = FindMount(mountId);
        Chat($"目标坐骑 {mountId}{(info is null ? string.Empty : $"（{info.Value.Name}）")}。");
        _pendingApply = !Apply(mountId);
    }

    private void ClearTarget()
    {
        _targetMountId = 0;
        _pendingApply = false;
        _config.TargetMountId = 0;
        SaveConfig();
        StopSoundHook();
        Restore();
        Chat("已取消试用（含音效替换）。");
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
                _pendingApply = !Apply(_targetMountId);
            }

            _wasMounted = mounted;

            // 自己正在上坐骑时，若音效映射还是上一只坐骑的，把这一声静音，避免模型与音效不符。
            var mounting = _condition[ConditionFlag.Mounting];
            if (mounting && !_wasMounting)
                _muteUntil = Environment.TickCount64 + 1500;
            _wasMounting = mounting;
            _muteFirstSummon = _targetMountId > 0 && (mounting || Environment.TickCount64 < _muteUntil);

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
        if (current > 0 && GetWhistleName(current) is not null)
            RefreshSoundPaths(current, _targetMountId);
    }

    private void OnTerritoryChanged(uint territoryId)
    {
        // 换图后坐骑对象会重建，等下一帧重新套用。
        _pendingApply = true;
    }

    /// <summary> 保存真实 MountId，重建坐骑的渲染模型，然后立刻把 MountId 写回。 </summary>
    private bool Apply(int mountId)
    {
        var player = GetPlayer();
        if (player == null)
        {
            Chat("取不到本地玩家。");
            return false;
        }

        if (!player->IsMounted())
        {
            Chat($"当前未骑乘，骑上坐骑后会自动套用 {mountId}。");
            return false;
        }

        var container = &player->Mount;
        var mountObject = container->MountObject;
        if (mountObject == null)
        {
            Chat("坐骑对象为空。");
            return false;
        }

        var realId = container->MountId;
        var beforeChara = mountObject->ModelContainer.ModelCharaId;
        var beforeSkeleton = mountObject->ModelContainer.ModelSkeletonId;

        // 先建立音效映射，重建过程中游戏触发的真实坐骑音效才会被识别并静音。
        RefreshSoundPaths(realId, mountId);

        _rebuildAsSummon = true;
        try
        {
            if (_useSetupOnly)
                container->SetupMount((short)mountId, 0, 0, 0, 0);
            else
                container->CreateAndSetupMount((short)mountId, 0, 0, 0, 0, 0, 0);
        }
        finally
        {
            _rebuildAsSummon = false;
        }

        var afterObject = container->MountObject;
        var afterChara = afterObject != null ? afterObject->ModelContainer.ModelCharaId : -1;
        var afterSkeleton = afterObject != null ? afterObject->ModelContainer.ModelSkeletonId : -1;

        // 关键：把服务端认识的 MountId 写回去，只留下渲染结果。
        container->MountId = realId;
        _appliedMountId = mountId;

        _log.Info(
            $"[MountModelSwap] 应用 {mountId}：真实坐骑 {realId}；模型 {beforeChara}/{beforeSkeleton} -> {afterChara}/{afterSkeleton}；" +
            $"MountId 已恢复为 {container->MountId}。");
        Chat($"已套用 {mountId}（真实坐骑 {realId}，MountId 已恢复）。");
        return true;
    }

    /// <summary> 用真实 MountId 重建一次模型，尽量把外观还原。 </summary>
    private void Restore()
    {
        var player = GetPlayer();
        if (player == null || !player->IsMounted())
            return;

        var container = &player->Mount;
        var realId = container->MountId;
        var visualId = _appliedMountId > 0 ? _appliedMountId : realId;
        _appliedMountId = 0;
        if (visualId == realId)
            return;

        var beforeChara = container->MountObject != null ? container->MountObject->ModelContainer.ModelCharaId : -1;

        // MountId 已是真实值，CreateAndSetupMount 会直接跳过；先改成当前显示的目标 ID 逼它重建，再写回。
        container->MountId = (ushort)visualId;
        _suppressRebuildSound = true;
        try
        {
            if (_useSetupOnly)
                container->SetupMount((short)realId, 0, 0, 0, 0);
            else
                container->CreateAndSetupMount((short)realId, 0, 0, 0, 0, 0, 0);
        }
        finally
        {
            _suppressRebuildSound = false;
        }

        container->MountId = realId;

        var afterChara = container->MountObject != null ? container->MountObject->ModelContainer.ModelCharaId : -1;
        _log.Info($"[MountModelSwap] 还原：模型 {beforeChara} -> {afterChara}（真实坐骑 {realId}）。");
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
        Chat($"骑乘={player->IsMounted()}，MountId={container->MountId}，模型={chara}/{skeleton}，目标={(_targetMountId > 0 ? _targetMountId.ToString() : "无")}");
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
        if (!ImGui.Begin("坐骑模型替换###MountModelSwap", ref open, ImGuiWindowFlags.None))
        {
            ImGui.End();
            _uiOpen = open;
            return;
        }

        _uiOpen = open;

        var current = FindMount(_targetMountId);
        ImGui.Text(current is null ? "当前目标：无" : $"当前目标：{current.Value.Name}（{current.Value.Id}）");

        if (current is not null && ImGui.Button("取消试用", new Vector2(110, 0)))
            ClearTarget();

        ImGui.SameLine(0f);
        var sound = _config.ReplaceMountSound;
        if (ImGui.Checkbox("替换上下坐骑音效", ref sound))
        {
            _config.ReplaceMountSound = sound;
            SaveConfig();
            if (sound && _targetMountId > 0)
                EnsureSoundHook();
            else
                StopSoundHook();
            _pendingApply = _targetMountId > 0;
        }

        ImGui.Separator();
        ImGui.SetNextItemWidth(-1);
        ImGui.InputText("##search", ref _search, 128);
        ImGui.Separator();

        ImGui.BeginChild("##list", new Vector2(0, 380), true, ImGuiWindowFlags.None);
        foreach (var mount in FilteredMounts())
        {
            if (ImGui.Selectable($"{mount.Name}（{mount.Id}）", mount.Id == _targetMountId))
                SetTarget((int)mount.Id);
        }

        ImGui.EndChild();

        ImGui.Text($"共 {MountData.All.Length} 只坐骑；输入名字或 ID 过滤。");
        ImGui.End();
    }

    private IEnumerable<MountInfo> FilteredMounts()
    {
        var search = _search.Trim();
        if (search.Length == 0)
            return MountData.All;

        return MountData.All.Where(m =>
            m.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || m.Id.ToString().Contains(search));
    }

    private static MountInfo? FindMount(int mountId)
    {
        foreach (var mount in MountData.All)
        {
            if (mount.Id == mountId)
                return mount;
        }

        return null;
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
                Chat("音效替换不可用（PlaySound 地址为空），模型试用不受影响。");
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
            Chat("音效替换安装失败，模型试用不受影响。");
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
                    _log.Info($"[MountModelSwap] 召唤动作：mountId={actionId}");
                }

                if (actionId > 0 && actionId <= 1000)
                {
                    _watchedMountId = (int)actionId;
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

        _log.Info($"[MountModelSwap] 音效映射：{realName} -> {targetName}；目标下马音：{targetBye ?? "无"}；" +
                  $"真实下马候选 {_realByeMatchers.Count} 个。");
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

    private static string? GetWhistleName(int mountId)
        => MountWhistles.Paths.TryGetValue(mountId, out var name) ? name : null;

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
                var replacement = ResolveReplacement(path);
                if (replacement != 0)
                {
                    if (_rebuildAsSummon && _targetWhistlePtr != IntPtr.Zero)
                    {
                        var from = Marshal.PtrToStringUTF8(path);
                        _log.Info($"[MountModelSwap] 试用音效：{from} -> {Marshal.PtrToStringUTF8(_targetWhistlePtr)}");
                        return _soundHook is null
                            ? 0
                            : _soundHook.Original(manager, _targetWhistlePtr, volume, a3, a4, a5, a6, a7, a8, a9, a10, a11, a12, a13, a14,
                                a15, a16, a17);
                    }

                    if (_suppressRebuildSound)
                    {
                        _log.Info("[MountModelSwap] 抑制重建触发的坐骑音效。");
                        return _soundHook is null
                            ? 0
                            : _soundHook.Original(manager, path, 0f, a3, a4, a5, a6, a7, a8, a9, a10, a11, a12, a13, a14, a15, a16,
                                a17);
                    }

                    if (_replacedCount < 20)
                    {
                        ++_replacedCount;
                        _log.Info(
                            $"[MountModelSwap] 音效替换：{Marshal.PtrToStringUTF8(path)} -> {Marshal.PtrToStringUTF8(replacement)}");
                    }

                    path = replacement;
                }
                else if (_muteFirstSummon && IsKnownMountSound(path))
                {
                    // 映射还没更新到新坐骑的第一次召唤音：直接换成目标坐骑的召唤音。
                    if (_targetWhistlePtr != IntPtr.Zero)
                    {
                        if (_muteCount < 5)
                        {
                            ++_muteCount;
                            _log.Info($"[MountModelSwap] 首次召唤音替换：{Marshal.PtrToStringUTF8(path)} -> " +
                                      $"{Marshal.PtrToStringUTF8(_targetWhistlePtr)}");
                        }

                        return _soundHook is null
                            ? 0
                            : _soundHook.Original(manager, _targetWhistlePtr, volume, a3, a4, a5, a6, a7, a8, a9, a10, a11, a12, a13,
                                a14, a15, a16, a17);
                    }

                    // 没有目标音可换时兜底静音，避免模型与音效不符。
                    if (_muteCount < 5)
                    {
                        ++_muteCount;
                        _log.Info($"[MountModelSwap] 静音首次召唤音：{Marshal.PtrToStringUTF8(path)}");
                    }

                    return _soundHook is null
                        ? 0
                        : _soundHook.Original(manager, path, 0f, a3, a4, a5, a6, a7, a8, a9, a10, a11, a12, a13, a14, a15, a16, a17);
                }
                else if (_diagCount < 20 && LooksLikeMountSound(path))
                {
                    // 记录没被识别到的坐骑音效，便于补充命名规则。
                    ++_diagCount;
                    _log.Info($"[MountModelSwap][Sound] 未识别：{Marshal.PtrToStringUTF8(path)}");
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

    /// <summary> 索引所有坐骑的召唤/下马音效路径，用于判断「这是不是某个坐骑的音效」。 </summary>
    private void BuildKnownMountSounds()
    {
        foreach (var whistle in MountWhistles.Paths.Values)
        {
            _knownMountSounds.Add(BuildCallFile(whistle).ToLowerInvariant());
            foreach (var candidate in ByeCandidates(whistle))
                _knownMountSounds.Add(candidate.ToLowerInvariant());
        }

        _log.Info($"[MountModelSwap] 已索引 {_knownMountSounds.Count} 个坐骑音效路径。");
    }

    private bool IsKnownMountSound(nint path)
    {
        var text = Marshal.PtrToStringUTF8(path);
        return text is not null && _knownMountSounds.Contains(text.ToLowerInvariant());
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

    /// <summary> 只匹配 sound/battle/etc/ 下、名字像坐骑召唤音的文件，避免刷日志。 </summary>
    private static bool LooksLikeMountSound(nint path)
    {
        var text = Marshal.PtrToStringUTF8(path);
        return text is not null
            && text.StartsWith("sound/battle/etc/", StringComparison.OrdinalIgnoreCase)
            && text.EndsWith(".scd", StringComparison.OrdinalIgnoreCase);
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
        => _chat.Print($"[坐骑替换] {message}");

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
