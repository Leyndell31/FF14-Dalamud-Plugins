using System.Text;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Info;

namespace PlayerNameDIY.Core;

/// <summary>
/// 某一时刻可见玩家（自己 / 小队团队 / 其他路人）的不可变快照。
/// </summary>
public sealed class PlayerSnapshot
{
    public static PlayerSnapshot Empty { get; } = new([], string.Empty);

    private PlayerSnapshot(IReadOnlyList<PlayerEntry> entries, string signature)
    {
        Entries = entries;
        Signature = signature;
    }

    public IReadOnlyList<PlayerEntry> Entries { get; }

    /// <summary>用于判断是否需要重建索引的廉价签名。</summary>
    public string Signature { get; }

    public static unsafe PlayerSnapshot Build(
        IPlayerState playerState,
        IObjectTable objectTable,
        IPartyList partyList)
    {
        var entries = new List<PlayerEntry>();
        var seen = new HashSet<CharacterKey>();
        var jobCounters = new Dictionary<uint, int>();

        var selfName = playerState.CharacterName;
        var selfWorld = playerState.HomeWorld.RowId;
        var selfEntityId = playerState.EntityId;
        var selfContentId = playerState.ContentId;
        var selfAdded = false;

        // 小队 / 团队：按队伍顺序，对同职业递增编号。
        foreach (var member in partyList)
        {
            if (member is null)
            {
                continue;
            }

            var name = member.Name.TextValue;
            var world = member.World.RowId;
            if (string.IsNullOrWhiteSpace(name) || world == 0)
            {
                continue;
            }

            if (!CharacterKey.TryCreate(name, world, out var key) || !seen.Add(key))
            {
                continue;
            }

            var jobId = member.ClassJob.RowId;
            var number = NextNumber(jobCounters, jobId);
            var isSelf = IsSelf(
                member.EntityId,
                member.ContentId,
                name,
                world,
                selfEntityId,
                selfContentId,
                selfName,
                selfWorld);

            entries.Add(new PlayerEntry(
                name,
                world,
                jobId,
                isSelf ? PlayerCategory.Self : PlayerCategory.Group,
                number));

            if (isSelf)
            {
                selfAdded = true;
            }
        }

        // 自己不在队伍中时单独补一条。
        if (!selfAdded &&
            !string.IsNullOrWhiteSpace(selfName) &&
            selfWorld != 0 &&
            CharacterKey.TryCreate(selfName, selfWorld, out var selfKey) &&
            seen.Add(selfKey))
        {
            entries.Add(new PlayerEntry(
                selfName,
                selfWorld,
                playerState.ClassJob.RowId,
                PlayerCategory.Self,
                0));
        }

        // 跨服小队：进本前 IPartyList 里没有队友，成员只存在于 InfoProxyCrossRealm。
        AddCrossRealmGroupMembers(
            entries,
            seen,
            jobCounters,
            selfEntityId,
            selfContentId,
            selfName,
            selfWorld);

        // 其他可见玩家（路人）。
        foreach (var battleChara in objectTable.PlayerObjects)
        {
            if (battleChara is not IPlayerCharacter player)
            {
                continue;
            }

            var name = player.Name.TextValue;
            var world = player.HomeWorld.RowId;
            if (string.IsNullOrWhiteSpace(name) || world == 0)
            {
                continue;
            }

            if (!CharacterKey.TryCreate(name, world, out var key) || !seen.Add(key))
            {
                continue;
            }

            entries.Add(new PlayerEntry(
                name,
                world,
                player.ClassJob.RowId,
                PlayerCategory.Other,
                0));
        }

        return new PlayerSnapshot(entries, BuildSignature(entries));
    }

    /// <summary>
    /// 把跨服小队（本组）成员加入快照。
    /// 进副本前 IPartyList 为空，队友只在这里；进副本后 IPartyList 已有，靠去重避免重复。
    /// </summary>
    private static unsafe void AddCrossRealmGroupMembers(
        List<PlayerEntry> entries,
        HashSet<CharacterKey> seen,
        Dictionary<uint, int> jobCounters,
        uint selfEntityId,
        ulong selfContentId,
        string selfName,
        uint selfWorld)
    {
        var crossRealm = InfoProxyCrossRealm.Instance();
        if (crossRealm == null)
        {
            return;
        }

        if (!crossRealm->IsInCrossRealmParty && !InfoProxyCrossRealm.IsCrossRealmParty())
        {
            return;
        }

        var groups = crossRealm->CrossRealmGroups;
        var groupIndex = crossRealm->LocalPlayerGroupIndex;
        if (groupIndex >= groups.Length)
        {
            return;
        }

        foreach (var member in groups[groupIndex].GroupMembers)
        {
            var name = member.NameString;
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var world = (uint)member.HomeWorld;
            if (world == 0)
            {
                continue;
            }

            if (!CharacterKey.TryCreate(name, world, out var key) || !seen.Add(key))
            {
                continue;
            }

            var jobId = (uint)member.ClassJobId;
            var number = NextNumber(jobCounters, jobId);
            var isSelf = IsSelf(
                member.EntityId,
                member.ContentId,
                name,
                world,
                selfEntityId,
                selfContentId,
                selfName,
                selfWorld);

            entries.Add(new PlayerEntry(
                name,
                world,
                jobId,
                isSelf ? PlayerCategory.Self : PlayerCategory.Group,
                number));
        }
    }

    private static bool IsSelf(
        uint entityId,
        ulong contentId,
        string name,
        uint world,
        uint selfEntityId,
        ulong selfContentId,
        string selfName,
        uint selfWorld)
    {
        if (selfContentId != 0 && contentId == selfContentId)
        {
            return true;
        }

        if (selfEntityId != 0 && entityId == selfEntityId)
        {
            return true;
        }

        return world == selfWorld &&
               string.Equals(name, selfName, StringComparison.Ordinal);
    }

    private static int NextNumber(Dictionary<uint, int> counters, uint jobId)
    {
        counters.TryGetValue(jobId, out var current);
        current++;
        counters[jobId] = current;
        return current;
    }

    private static string BuildSignature(List<PlayerEntry> entries)
    {
        var builder = new StringBuilder(entries.Count * 32);
        foreach (var entry in entries)
        {
            builder
                .Append(entry.Name)
                .Append('@')
                .Append(entry.HomeWorldId)
                .Append(':')
                .Append(entry.JobId)
                .Append(':')
                .Append((int)entry.Category)
                .Append(':')
                .Append(entry.Number)
                .Append(';');
        }

        return builder.ToString();
    }
}
