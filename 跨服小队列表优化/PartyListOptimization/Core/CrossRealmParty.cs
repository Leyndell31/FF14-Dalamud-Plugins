using FFXIVClientStructs.FFXIV.Client.Game.Group;
using FFXIVClientStructs.FFXIV.Client.UI.Info;

namespace PartyListOptimization.Core;

/// <summary>一名跨服小队成员的托管快照（不持有任何原生指针）。</summary>
public readonly record struct CrossRealmMemberSnapshot(
    ulong ContentId,
    uint EntityId,
    string Name,
    uint HomeWorldId,
    uint CurrentWorldId,
    uint ClassJobId,
    bool IsPartyLeader,
    byte MemberIndex,
    byte GroupIndex)
{
    public string Describe() =>
        $"\"{Name}\"@世界{HomeWorldId} entity={EntityId:X8} content={ContentId} 职业={ClassJobId} " +
        $"队长={IsPartyLeader} memberIndex={MemberIndex} groupIndex={GroupIndex}";
}

/// <summary>跨服小队（CrossRealm 代理）数据的只读封装。</summary>
public static unsafe class CrossRealmParty
{
    /// <summary>
    /// 当前是否处于"需要接管"的跨服小队：
    /// 队员数据在 CrossRealm 代理里，且本地小队（GroupManager）里没有队员。
    /// 跨服小队进了副本之后队员会进入本地小队，此时游戏原生就能点击，交给游戏处理。
    /// </summary>
    public static bool IsCrossWorldParty()
    {
        var info = InfoProxyCrossRealm.Instance();
        if (info == null || !info->IsCrossRealm || info->GroupCount <= 0)
        {
            return false;
        }

        var groupManager = GroupManager.Instance();
        return groupManager == null || groupManager->MainGroup.MemberCount == 0;
    }

    /// <summary>本地玩家所在分组的下标；找不到时返回 -1。</summary>
    public static int FindLocalGroupIndex(uint localEntityId)
    {
        var info = InfoProxyCrossRealm.Instance();
        if (info == null)
        {
            return -1;
        }

        var groups = info->CrossRealmGroups;
        for (var groupIndex = 0; groupIndex < groups.Length; groupIndex++)
        {
            var group = groups[groupIndex];
            var members = group.GroupMembers;
            var count = Math.Min((int)group.GroupMemberCount, members.Length);
            for (var memberIndex = 0; memberIndex < count; memberIndex++)
            {
                if (members[memberIndex].EntityId == localEntityId)
                {
                    return groupIndex;
                }
            }
        }

        return -1;
    }

    /// <summary>按显示顺序取指定分组里成员的标识（不分配任何字符串，供每帧使用）。</summary>
    public static bool TryGetMemberIdentity(int groupIndex, int rowIndex, out uint entityId, out ulong contentId)
    {
        entityId = 0;
        contentId = 0;

        var info = InfoProxyCrossRealm.Instance();
        if (info == null)
        {
            return false;
        }

        var groups = info->CrossRealmGroups;
        if ((uint)groupIndex >= (uint)groups.Length)
        {
            return false;
        }

        var group = groups[groupIndex];
        if ((uint)rowIndex >= (uint)group.GroupMemberCount)
        {
            return false;
        }

        var members = group.GroupMembers;
        if ((uint)rowIndex >= (uint)members.Length)
        {
            return false;
        }

        var member = members[rowIndex];
        entityId = member.EntityId;
        contentId = member.ContentId;
        return true;
    }

    /// <summary>按显示顺序取指定分组里的成员。</summary>
    public static bool TryGetMember(int groupIndex, int rowIndex, out CrossRealmMemberSnapshot snapshot)
    {
        snapshot = default;

        var info = InfoProxyCrossRealm.Instance();
        if (info == null)
        {
            return false;
        }

        var groups = info->CrossRealmGroups;
        if ((uint)groupIndex >= (uint)groups.Length)
        {
            return false;
        }

        var group = groups[groupIndex];
        if ((uint)rowIndex >= (uint)group.GroupMemberCount)
        {
            return false;
        }

        var members = group.GroupMembers;
        if ((uint)rowIndex >= (uint)members.Length)
        {
            return false;
        }

        var member = members[rowIndex];
        snapshot = new CrossRealmMemberSnapshot(
            member.ContentId,
            member.EntityId,
            member.NameString ?? string.Empty,
            unchecked((uint)(ushort)member.HomeWorld),
            unchecked((uint)(ushort)member.CurrentWorld),
            member.ClassJobId,
            member.IsPartyLeader,
            member.MemberIndex,
            member.GroupIndex);
        return true;
    }
}
