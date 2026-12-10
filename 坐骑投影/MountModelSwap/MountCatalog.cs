using System;
using System.Collections.Generic;
using Dalamud.Plugin.Services;
using MountSheet = Lumina.Excel.Sheets.Mount;

namespace MountModelSwap;

internal readonly record struct MountInfo(uint Id, string Name, string Whistle);

/// <summary>
/// 运行时从游戏 Mount 表读取坐骑列表（ID / 名称 / 召唤音效名），游戏新增坐骑不需要更新插件。
/// 表里没有名字或没有召唤音效的行是测试/开发用坐骑，玩家用不到，直接过滤。
/// </summary>
internal sealed class MountCatalog
{
    private readonly IDataManager _data;
    private readonly IPluginLog _log;
    private readonly object _gate = new();

    private MountInfo[]? _all;
    private Dictionary<uint, MountInfo> _byId = [];

    public MountCatalog(IDataManager data, IPluginLog log)
    {
        _data = data;
        _log = log;
    }

    /// <summary> 全部可用坐骑，按表内顺序排列；首次访问时读取并缓存。 </summary>
    public IReadOnlyList<MountInfo> All
    {
        get
        {
            EnsureLoaded();
            return _all!;
        }
    }

    private void EnsureLoaded()
    {
        if (_all is not null)
            return;

        lock (_gate)
        {
            _all ??= Build();
        }
    }

    public MountInfo? Find(int mountId)
    {
        EnsureLoaded();
        return _byId.TryGetValue((uint)mountId, out var info) ? info : null;
    }

    /// <summary> 查召唤音效名；运行时候选表没有的旧数据，退回插件内置表。 </summary>
    public string? GetWhistle(int mountId)
    {
        if (Find(mountId) is { } info)
            return info.Whistle;

        return MountWhistles.Paths.TryGetValue(mountId, out var fallback) ? fallback : null;
    }

    public string Label(int mountId)
        => Find(mountId) is { } info ? $"{info.Id}（{info.Name}）" : mountId.ToString();

    private MountInfo[] Build()
    {
        var list = new List<MountInfo>(512);
        try
        {
            var sheet = _data.Excel.GetSheet<MountSheet>();
            if (sheet is null)
            {
                _log.Warning("[MountModelSwap] 未找到 Mount 表，坐骑列表为空。");
                return [];
            }

            var skipped = 0;
            foreach (var row in sheet)
            {
                try
                {
                    var name = row.Singular.ExtractText();
                    var whistle = row.Unknown1.ExtractText();
                    if (name.Length == 0 || whistle.Length == 0)
                    {
                        ++skipped;
                        continue;
                    }

                    list.Add(new MountInfo(row.RowId, name, whistle));
                }
                catch (Exception ex)
                {
                    ++skipped;
                    _log.Debug($"[MountModelSwap] 跳过坐骑行 {row.RowId}：{ex.Message}");
                }
            }

            _log.Info(
                $"[MountModelSwap] 从游戏数据读取到 {list.Count} 只坐骑（Mount 表 {sheet.Count} 行，跳过 {skipped} 行）。");
            if (list.Count > 0)
            {
                var first = list[0];
                var last = list[^1];
                _log.Debug($"[MountModelSwap] 坐骑样例：{first.Id} {first.Name} / {last.Id} {last.Name}");
            }
        }
        catch (Exception ex)
        {
            _log.Error($"[MountModelSwap] 读取 Mount 表失败: {ex}");
        }

        var array = list.ToArray();
        var byId = new Dictionary<uint, MountInfo>(array.Length);
        foreach (var info in array)
            byId[info.Id] = info;
        _byId = byId;
        return array;
    }
}
