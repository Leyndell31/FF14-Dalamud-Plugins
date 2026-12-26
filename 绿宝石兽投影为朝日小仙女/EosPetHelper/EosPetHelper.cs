using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using Penumbra.Api.Enums;
using Penumbra.Api.IpcSubscribers;
using CSVector3 = FFXIVClientStructs.FFXIV.Common.Math.Vector3;

namespace EosPetHelper;

public sealed unsafe class EosPetHelper : IDalamudPlugin
{
    private const string ManagedModDirectoryName = "CarbuncleToEos";
    private const string EmbeddedModResource = "EosPetHelper.CarbuncleToEos.pmp";
    private const int EmeraldCarbuncleModelChara = 409;
    // Native Eos reports NameplateOffsetTarget.Y = 2.0927 at Scale=1;
    // the Carbuncle actor with the Eos assets reports 0.8927 (exactly 1.2 lower).
    private const float NativeEosNameplateY = 2.0927f;
    // Native Eos renders 1.2 yalms above the Carbuncle actor root. DrawOffset
    // shifts the whole rendering root, so it raises the skinned model and the
    // independent summon pop together; skeletal exit VFX follow the bones.
    private const float EosRenderOffsetY = 1.2f;
    private const string AddonTag = "CarbuncleEosHelper_Files";

    private readonly IFramework _framework;
    private readonly IObjectTable _objects;
    private readonly IPluginLog _log;
    private readonly IChatGui _chat;
    private readonly INotificationManager _notifications;
    private readonly CreateTemporaryCollection _createCollection;
    private readonly AssignTemporaryCollection _assignCollection;
    private readonly DeleteTemporaryCollection _deleteCollection;
    private readonly AddTemporaryMod _addTemporaryMod;
    private readonly RedrawObject _redrawObject;
    private readonly GetCollectionForObject _getCollectionForObject;
    private readonly GetModDirectory _getModDirectory;
    private readonly GetModList _getModList;
    private readonly AddMod _addMod;
    private readonly ReloadMod _reloadMod;
    private readonly string _noticeMarkerPath;

    private sealed class PetState
    {
        public required PetTarget Target;
        public required Guid CollectionId;
        public bool FollowUpRedraw;
        public bool SavedNameplate;
        public bool ApplyLogged;
        public CSVector3 SavedTarget;
        public CSVector3 SavedOffset;
        public float SavedMultiplier;
        public bool SavedDrawOffset;
        public CSVector3 SavedDrawOffsetValue;
    }

    private readonly Dictionary<uint, PetState> _active = new();
    private readonly HashSet<Guid> _ourCollections = new();
    private Dictionary<string, string>? _files;
    private string? _modDirectory;
    private string _embeddedVersion = string.Empty;
    private long _loadedAt;
    private long _nextInitTry;
    private bool _missingPenumbraWarned;
    private bool _otherInitWarning;
    private long _retryAt;
    private string _lastCoverage = string.Empty;
    private int _nextStateId;

    public EosPetHelper(
        IFramework framework,
        IObjectTable objects,
        IPluginLog log,
        IChatGui chat,
        INotificationManager notifications,
        IDalamudPluginInterface pluginInterface)
    {
        _framework = framework;
        _objects = objects;
        _log = log;
        _chat = chat;
        _notifications = notifications;
        _createCollection = new CreateTemporaryCollection(pluginInterface);
        _assignCollection = new AssignTemporaryCollection(pluginInterface);
        _deleteCollection = new DeleteTemporaryCollection(pluginInterface);
        _addTemporaryMod = new AddTemporaryMod(pluginInterface);
        _redrawObject = new RedrawObject(pluginInterface);
        _getCollectionForObject = new GetCollectionForObject(pluginInterface);
        _getModDirectory = new GetModDirectory(pluginInterface);
        _getModList = new GetModList(pluginInterface);
        _addMod = new AddMod(pluginInterface);
        _reloadMod = new ReloadMod(pluginInterface);
        _noticeMarkerPath = Path.Combine(pluginInterface.ConfigDirectory.FullName, "ready-notified.txt");
        _loadedAt = Environment.TickCount64;
        framework.Update += OnUpdate;
        _log.Info("[EosPetHelper] 绿宝石兽投影为朝日小仙女 v2.0 loaded: embedded mod, waiting for Penumbra.");
    }

    private void Notify(string content, NotificationType type)
    {
        try
        {
            _notifications.AddNotification(new Notification
            {
                Title = "绿宝石兽投影为朝日小仙女",
                Content = content,
                Type = type,
                InitialDuration = TimeSpan.FromSeconds(type == NotificationType.Error ? 12 : 7),
            });
        }
        catch (Exception ex)
        {
            _log.Warning($"[EosPetHelper] notification could not be shown: {ex.Message}");
        }
    }

    public string Name => "绿宝石兽 → 朝日小仙女助手";

    private readonly record struct PetTarget(int ObjectIndex, uint EntityId, int ModelCharaId, int ModelCharaId2, string Name)
    {
        public bool IsGreen => ModelCharaId == EmeraldCarbuncleModelChara || ModelCharaId2 == EmeraldCarbuncleModelChara;
    }

    private List<PetTarget> FindOwnedPets()
    {
        var result = new List<PetTarget>();
        var player = _objects.LocalPlayer;
        if (player == null) return result;
        var owner = player.EntityId;
        foreach (var obj in _objects)
        {
            if (obj == null || obj.ObjectKind != ObjectKind.BattleNpc || obj.OwnerId != owner || obj.Address == IntPtr.Zero) continue;
            var bc = (BattleChara*)obj.Address;
            var mc = bc->ModelContainer.ModelCharaId;
            var mc2 = bc->ModelContainer.ModelCharaId_2;
            var name = obj.Name.ToString();
            if (mc is < 407 or > 414)
            {
                // Other owned BattleNpcs are not Carbuncles and are never touched.
                continue;
            }
            result.Add(new PetTarget(obj.ObjectIndex, obj.EntityId, mc, mc2, name));
        }
        return result;
    }

    private bool TryInitializePenumbra()
    {
        var now = Environment.TickCount64;
        _nextInitTry = now + 500;
        string? root = null;
        try
        {
            root = _getModDirectory.Invoke();
        }
        catch (Exception ex)
        {
            _log.Debug($"[EosPetHelper] Penumbra IPC is not available yet: {ex.Message}");
        }

        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            if (!_missingPenumbraWarned && now - _loadedAt >= 2500)
            {
                _missingPenumbraWarned = true;
                _log.Warning("[EosPetHelper] Penumbra was not detected. The plugin stays idle until Penumbra is installed and enabled.");
                _chat.PrintError("【绿宝石兽投影为朝日小仙女】需要安装并启用 Penumbra 才能正常工作。插件现在保持空闲，不会修改游戏。");
                Notify("需要安装并启用 Penumbra 才能正常工作。插件现在保持空闲，不会修改游戏。", NotificationType.Error);
            }
            return false;
        }

        try
        {
            var directory = Path.GetFullPath(Path.Combine(root, ManagedModDirectoryName));
            var expected = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!directory.StartsWith(expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Penumbra returned an unexpected mod directory root.");

            (_embeddedVersion, var modWasWritten) = SyncEmbeddedMod(directory);
            var mods = _getModList.Invoke();
            var known = mods != null && mods.Keys.Any(k => string.Equals(k, ManagedModDirectoryName, StringComparison.OrdinalIgnoreCase));
            PenumbraApiEc ec;
            if (known)
            {
                ec = _reloadMod.Invoke(ManagedModDirectoryName, string.Empty);
                if (ec == PenumbraApiEc.ModMissing)
                {
                    ec = _addMod.Invoke(directory);
                    _log.Info($"[EosPetHelper] Penumbra did not know the existing directory; AddMod returned {ec}.");
                }
            }
            else
            {
                ec = _addMod.Invoke(directory);
                _log.Info($"[EosPetHelper] embedded mod extracted and AddMod returned {ec}.");
            }

            if (ec != PenumbraApiEc.Success && ec != PenumbraApiEc.NothingChanged)
                throw new InvalidOperationException($"Penumbra did not register the embedded mod: {ec}.");

            _modDirectory = directory;
            _log.Info($"[EosPetHelper] Penumbra ready at '{root}'; managed mod '{directory}' v{_embeddedVersion}.");
            var pluginVersion = typeof(EosPetHelper).Assembly.GetName().Version?.ToString() ?? "?";
            var readyStamp = pluginVersion + "|" + _embeddedVersion;
            var alreadyNotified = false;
            try { alreadyNotified = File.Exists(_noticeMarkerPath) && File.ReadAllText(_noticeMarkerPath).Trim() == readyStamp; } catch { }
            if (modWasWritten || !alreadyNotified)
            {
                _chat.Print($"【绿宝石兽投影为朝日小仙女】已连接 Penumbra，内置模组 v{_embeddedVersion} 已就绪。");
                Notify($"已连接 Penumbra，内置模组 v{_embeddedVersion} 已自动就绪。", NotificationType.Success);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(_noticeMarkerPath)!);
                    File.WriteAllText(_noticeMarkerPath, readyStamp);
                }
                catch (Exception markerError)
                {
                    _log.Warning($"[EosPetHelper] could not save success-notification marker: {markerError.Message}");
                }
            }
            else
            {
                _log.Info($"[EosPetHelper] ready notification for {readyStamp} was already shown earlier; startup is silent.");
            }
            return true;
        }
        catch (Exception ex)
        {
            _log.Error($"[EosPetHelper] Penumbra was detected, but embedded mod setup failed: {ex}");
            if (!_otherInitWarning)
            {
                _otherInitWarning = true;
                _chat.PrintError("【绿宝石兽投影为朝日小仙女】检测到 Penumbra，但内置模组初始化失败；查看卫月日志 [EosPetHelper]。");
                Notify("检测到 Penumbra，但内置模组初始化失败；请查看卫月日志 [EosPetHelper]。", NotificationType.Error);
            }
            _nextInitTry = now + 2000;
            return false;
        }
    }

    private (string Version, bool Changed) SyncEmbeddedMod(string directory)
    {
        using var stream = typeof(EosPetHelper).Assembly.GetManifestResourceStream(EmbeddedModResource)
            ?? throw new FileNotFoundException($"Embedded mod resource '{EmbeddedModResource}' is missing.");
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, false);
        var metaEntry = archive.GetEntry("meta.json") ?? throw new InvalidDataException("Embedded mod has no meta.json.");
        using var metaReader = new StreamReader(metaEntry.Open());
        var metaText = metaReader.ReadToEnd();
        string version;
        using (var meta = JsonDocument.Parse(metaText)) version = meta.RootElement.GetProperty("Version").GetString() ?? string.Empty;

        var existingMeta = Path.Combine(directory, "meta.json");
        var same = false;
        if (File.Exists(existingMeta))
        {
            try
            {
                using var existingDoc = JsonDocument.Parse(File.ReadAllText(existingMeta));
                same = existingDoc.RootElement.TryGetProperty("Version", out var v) && v.GetString() == version
                    && existingDoc.RootElement.TryGetProperty("Identifier", out var id) && id.GetString() == "c93dbe17-8a00-49ab-b521-f2817ac6e15e";
            }
            catch (Exception ex)
            {
                _log.Warning($"[EosPetHelper] existing mod meta.json could not be read, it will be replaced by the embedded copy: {ex.Message}");
            }
        }

        if (same)
        {
            _log.Info($"[EosPetHelper] embedded mod already synced at '{directory}' v{version}; files left untouched.");
            return (version, false);
        }

        Directory.CreateDirectory(directory);
        var rootPrefix = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var entry in archive.Entries)
        {
            var destination = Path.GetFullPath(Path.Combine(directory, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
            if (!destination.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Unsafe path in embedded mod: {entry.FullName}");
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(destination);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination, true);
        }
        _log.Info($"[EosPetHelper] embedded mod v{version} extracted to '{directory}'.");
        return (version, true);
    }

    private void OnUpdate(IFramework framework)
    {
        var now = Environment.TickCount64;
        if (_modDirectory == null)
        {
            if (now < _nextInitTry) return;
            if (!TryInitializePenumbra()) return;
        }
        if (Environment.TickCount64 < _retryAt) return;
        try
        {
            var pets = FindOwnedPets();
            var green = pets.Where(p => p.IsGreen).ToDictionary(p => p.EntityId);

            // Keep every overlapping green instance alive, including one that is already fading out.
            foreach (var state in _active.Values.ToList())
            {
                if (green.TryGetValue(state.Target.EntityId, out var current) && current.ObjectIndex == state.Target.ObjectIndex)
                {
                    ApplyNameplate(state, current);
                    if (state.FollowUpRedraw)
                    {
                        state.FollowUpRedraw = false;
                        _redrawObject.Invoke(state.Target.ObjectIndex, RedrawType.Redraw);
                    }
                }
                else
                {
                    ReleaseState(state, green.ContainsKey(state.Target.EntityId) ? "object index changed" : "no longer green or gone");
                }
            }

            foreach (var current in green.Values)
            {
                if (_active.ContainsKey(current.EntityId)) continue;
                if (Environment.TickCount64 < _retryAt) break;
                if (!Activate(current)) break;
            }

            LogCoverage(pets);
        }
        catch (Exception ex)
        {
            _log.Error($"[EosPetHelper] update failed: {ex}");
            _retryAt = Environment.TickCount64 + 2000;
        }
    }

    private bool Activate(PetTarget target)
    {
        if (_files == null)
        {
            try
            {
                _files = LoadMappings(_modDirectory ?? throw new InvalidOperationException("Penumbra mod directory is not initialized."));
            }
            catch (Exception ex)
            {
                _log.Error($"[EosPetHelper] cannot read Penumbra mod files from '{_modDirectory}': {ex.Message}");
                _retryAt = Environment.TickCount64 + 5000;
                return false;
            }
        }

        Guid id = Guid.Empty;
        var already = _getCollectionForObject.Invoke(target.ObjectIndex);
        var currentId = already.Item3.Item1;
        if (already.Item2 && _ourCollections.Contains(currentId))
        {
            id = currentId;
            _log.Info($"[EosPetHelper] entity={target.EntityId} index={target.ObjectIndex} is already covered by our collection {id}; sharing it.");
        }
        else
        {
            var identity = "EosPetHelper_" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "_" + (++_nextStateId).ToString(CultureInfo.InvariantCulture);
            var ec = _createCollection.Invoke(identity, $"绿宝石兽→Eos（助手 {_nextStateId}）", out id);
            if (ec != PenumbraApiEc.Success || id == Guid.Empty)
            {
                _log.Warning($"[EosPetHelper] CreateTemporaryCollection not accepted: {ec} (Penumbra loaded? retrying).");
                _retryAt = Environment.TickCount64 + 700;
                return false;
            }
            _ourCollections.Add(id);

            ec = _addTemporaryMod.Invoke(AddonTag, id, _files, string.Empty, 0);
            if (ec != PenumbraApiEc.Success)
            {
                _log.Warning($"[EosPetHelper] AddTemporaryMod failed: {ec}; deleting temporary collection.");
                _deleteCollection.Invoke(id);
                _ourCollections.Remove(id);
                _retryAt = Environment.TickCount64 + 1000;
                return false;
            }

            ec = _assignCollection.Invoke(id, target.ObjectIndex, true);
            if (ec != PenumbraApiEc.Success && ec != PenumbraApiEc.NothingChanged)
            {
                _log.Warning($"[EosPetHelper] AssignTemporaryCollection failed: {ec}; deleting temporary collection.");
                _deleteCollection.Invoke(id);
                _ourCollections.Remove(id);
                _retryAt = Environment.TickCount64 + 1000;
                return false;
            }
        }

        var state = new PetState { Target = target, CollectionId = id, FollowUpRedraw = true };
        _active.Add(target.EntityId, state);
        ApplyDrawOffset(state, target, true);
        _redrawObject.Invoke(target.ObjectIndex, RedrawType.Redraw);
        _log.Info(string.Create(CultureInfo.InvariantCulture,
            $"[EosPetHelper] active: name={target.Name} entity={target.EntityId} objectIndex={target.ObjectIndex} ModelChara={target.ModelCharaId}/{target.ModelCharaId2} collection={id} paths={_files.Count}; redraw now + one follow-up frame."));
        return true;
    }

    private void ApplyNameplate(PetState state, PetTarget target)
    {
        var obj = _objects.SearchByEntityId(target.EntityId);
        if (obj == null || obj.ObjectIndex != target.ObjectIndex || obj.Address == IntPtr.Zero) return;
        var bc = (BattleChara*)obj.Address;
        ApplyDrawOffset(state, target, false, bc);
        if (!state.SavedNameplate)
        {
            state.SavedTarget = bc->NameplateOffsetTarget;
            state.SavedOffset = bc->NameplateOffset;
            state.SavedMultiplier = bc->NameplateOffsetScaleMultiplier;
            state.SavedNameplate = true;
        }

        var targetOffset = bc->NameplateOffsetTarget;
        targetOffset.Y = NativeEosNameplateY;
        bc->NameplateOffsetTarget = targetOffset;
        var currentOffset = bc->NameplateOffset;
        currentOffset.Y = NativeEosNameplateY;
        bc->NameplateOffset = currentOffset;
        if (!state.ApplyLogged)
        {
            state.ApplyLogged = true;
            var off = bc->NameplateOffset;
            var tt = bc->NameplateOffsetTarget;
            _log.Info(string.Create(CultureInfo.InvariantCulture,
                $"[EosPetHelper] nameplate anchored for entity={target.EntityId}: saved.Y={state.SavedTarget.Y:F4} -> target.Y={tt.Y:F4}, current.Y={off.Y:F4}; multiplier={bc->NameplateOffsetScaleMultiplier:F4}."));
        }
    }

    private void ApplyDrawOffset(PetState state, PetTarget target, bool initial, BattleChara* knownBc = null)
    {
        var bc = knownBc;
        if (bc == null)
        {
            var obj = _objects.SearchByEntityId(target.EntityId);
            if (obj == null || obj.ObjectIndex != target.ObjectIndex || obj.Address == IntPtr.Zero) return;
            bc = (BattleChara*)obj.Address;
        }
        if (!state.SavedDrawOffset)
        {
            state.SavedDrawOffsetValue = bc->DrawOffset;
            state.SavedDrawOffset = true;
        }
        var d = state.SavedDrawOffsetValue;
        d.Y += EosRenderOffsetY;
        bc->DrawOffset = d;
        if (initial)
        {
            _log.Info(string.Create(CultureInfo.InvariantCulture,
                $"[EosPetHelper] Eos render-root offset applied for entity={target.EntityId}: DrawOffset.Y {state.SavedDrawOffsetValue.Y:F3} -> {d.Y:F3}."));
        }
    }

    private void RestoreNameplateIfPossible(PetState state)
    {
        try
        {
            var obj = _objects.SearchByEntityId(state.Target.EntityId);
            if (obj == null || obj.ObjectIndex != state.Target.ObjectIndex || obj.Address == IntPtr.Zero) return;
            var bc = (BattleChara*)obj.Address;
            if (state.SavedDrawOffset)
            {
                bc->DrawOffset = state.SavedDrawOffsetValue;
                _log.Info(string.Create(CultureInfo.InvariantCulture,
                    $"[EosPetHelper] DrawOffset restored for entity={state.Target.EntityId}: Y={state.SavedDrawOffsetValue.Y:F3}."));
            }
            if (!state.SavedNameplate) return;
            bc->NameplateOffsetTarget = state.SavedTarget;
            bc->NameplateOffset = state.SavedOffset;
            bc->NameplateOffsetScaleMultiplier = state.SavedMultiplier;
            _log.Info(string.Create(CultureInfo.InvariantCulture,
                $"[EosPetHelper] nameplate restored for entity={state.Target.EntityId} to saved.Y={state.SavedTarget.Y:F4}."));
        }
        catch (Exception ex)
        {
            _log.Warning($"[EosPetHelper] could not restore old nameplate field values: {ex.Message}");
        }
    }

    private void ReleaseState(PetState state, string reason)
    {
        _active.Remove(state.Target.EntityId);
        RestoreNameplateIfPossible(state);
        var stillShared = _active.Values.Any(s => s.CollectionId == state.CollectionId);
        var deleted = "shared, kept for other active green pet";
        if (!stillShared && _ourCollections.Remove(state.CollectionId))
            deleted = _deleteCollection.Invoke(state.CollectionId).ToString();

        _log.Info(string.Create(CultureInfo.InvariantCulture,
            $"[EosPetHelper] inactive ({reason}) for entity={state.Target.EntityId}; temporary collection {state.CollectionId}: {deleted}."));
        var current = _objects.SearchByEntityId(state.Target.EntityId);
        if (current != null && current.ObjectIndex == state.Target.ObjectIndex)
        {
            try { _redrawObject.Invoke(state.Target.ObjectIndex, RedrawType.Redraw); }
            catch (Exception ex) { _log.Warning($"[EosPetHelper] redraw after cleanup failed: {ex.Message}"); }
        }
    }

    private void LogCoverage(List<PetTarget> pets)
    {
        var parts = new List<string>();
        foreach (var p in pets)
        {
            var c = _getCollectionForObject.Invoke(p.ObjectIndex);
            var live = _objects.SearchByEntityId(p.EntityId);
            var placement = "";
            if (live != null && live.ObjectIndex == p.ObjectIndex && live.Address != IntPtr.Zero)
            {
                var go = (BattleChara*)live.Address;
                var d = go->DrawOffset;
                var cam = go->CameraOffset;
                placement = string.Create(CultureInfo.InvariantCulture,
                    $" Draw=({d.X:F4},{d.Y:F4},{d.Z:F4}) VfxScale={go->VfxScale:F3} Height={go->Height:F3} Cam=({cam.X:F4},{cam.Y:F4},{cam.Z:F4})");
            }
            parts.Add(string.Create(CultureInfo.InvariantCulture,
                $"{{{p.Name}#{p.EntityId} idx={p.ObjectIndex} mc={p.ModelCharaId}/{p.ModelCharaId2} green={p.IsGreen} ourCollection={_ourCollections.Contains(c.Item3.Item1)} guid={c.Item3.Item1}{placement}}}"));
        }
        var sig = string.Join(" ", parts);
        if (sig == _lastCoverage) return;
        _lastCoverage = sig;
        _log.Info($"[EosPetHelper] coverage observed: {(sig.Length == 0 ? "(none)" : sig)}");
    }

    private static Dictionary<string, string> LoadMappings(string modDirectory)
    {
        var metaPath = Path.Combine(modDirectory, "meta.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(metaPath));
        var files = doc.RootElement.GetProperty("DefaultData").GetProperty("Files");
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var prop in files.EnumerateObject())
        {
            var relative = prop.Value.GetString() ?? throw new InvalidDataException("Null file path in meta.json");
            var full = Path.GetFullPath(Path.Combine(modDirectory, relative.Replace('\\', Path.DirectorySeparatorChar)));
            if (!File.Exists(full)) throw new FileNotFoundException("Missing mapped file", full);
            map[prop.Name] = full;
        }
        if (map.Count < 50) throw new InvalidDataException($"Expected at least 50 mappings, found {map.Count}");
        return map;
    }

    public void Dispose()
    {
        _framework.Update -= OnUpdate;
        try
        {
            foreach (var state in _active.Values.ToList()) ReleaseState(state, "plugin unloading");
        }
        catch (Exception ex)
        {
            _log.Warning($"[EosPetHelper] cleanup on unload: {ex.Message}");
        }
        _log.Info("[EosPetHelper] disposed.");
    }
}
