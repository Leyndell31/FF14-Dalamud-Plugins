using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Group;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Arrays;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System.Text;

namespace PartyListOptimization.Core;

/// <summary>/plopt dump 的诊断输出：把跨服小队相关的原生数据整理成一段日志。</summary>
public static unsafe class PartyListDiagnostics
{
    private const string AddonName = "_PartyList";

    public static void Dump(IGameGui gameGui, IPlayerState playerState, IPluginLog log)
    {
        try
        {
            var builder = new StringBuilder();
            builder.AppendLine("[PartyListOptimization][诊断] ===== 跨服小队列表诊断开始 =====");
            builder.AppendLine(
                $"[PartyListOptimization][诊断] 本地玩家 name=\"{playerState.CharacterName}\" " +
                $"entity={playerState.EntityId:X8} content={playerState.ContentId}");

            AppendCrossRealm(builder);
            AppendPartyMemberProxy(builder);
            AppendMainGroup(builder);
            AppendHud(builder);
            AppendPartyList(builder, gameGui);
            AppendNumberArray(builder);

            builder.AppendLine("[PartyListOptimization][诊断] ===== 跨服小队列表诊断结束 =====");
            log.Info(builder.ToString());
        }
        catch (Exception exception)
        {
            log.Error(exception, "[PartyListOptimization] 输出诊断信息失败。");
        }
    }

    private static void AppendCrossRealm(StringBuilder builder)
    {
        var info = InfoProxyCrossRealm.Instance();
        if (info == null)
        {
            builder.AppendLine("[PartyListOptimization][诊断] InfoProxyCrossRealm 为空。");
            return;
        }

        builder.AppendLine(
            $"[PartyListOptimization][诊断] CrossRealm IsCrossRealm={info->IsCrossRealm} " +
            $"IsInCrossRealmParty={info->IsInCrossRealmParty} IsInAllianceRaid={info->IsInAllianceRaid} " +
            $"IsPartyLeader={info->IsPartyLeader} GroupCount={info->GroupCount} " +
            $"LocalPlayerGroupIndex={info->LocalPlayerGroupIndex} EntryCount={info->EntryCount}");

        var groups = info->CrossRealmGroups;
        for (var groupIndex = 0; groupIndex < groups.Length; groupIndex++)
        {
            var group = groups[groupIndex];
            if (groupIndex >= info->GroupCount && group.GroupMemberCount == 0)
            {
                continue;
            }

            builder.AppendLine(
                $"[PartyListOptimization][诊断]   分组{groupIndex}: GroupMemberCount={group.GroupMemberCount}");

            var members = group.GroupMembers;
            var count = Math.Min((int)group.GroupMemberCount, members.Length);
            for (var memberIndex = 0; memberIndex < count; memberIndex++)
            {
                var member = members[memberIndex];
                builder.AppendLine(
                    $"[PartyListOptimization][诊断]     成员[{memberIndex}] \"{member.NameString}\" " +
                    $"entity={member.EntityId:X8} content={member.ContentId} home={member.HomeWorld} " +
                    $"current={member.CurrentWorld} job={member.ClassJobId} leader={member.IsPartyLeader} " +
                    $"memberIndex={member.MemberIndex} groupIndex={member.GroupIndex}");
            }
        }
    }

    private static void AppendPartyMemberProxy(StringBuilder builder)
    {
        var proxy = InfoProxyPartyMember.Instance();
        if (proxy == null)
        {
            builder.AppendLine("[PartyListOptimization][诊断] InfoProxyPartyMember 为空。");
            return;
        }

        var count = proxy->GetEntryCount();
        builder.AppendLine($"[PartyListOptimization][诊断] InfoProxyPartyMember EntryCount={count}");

        var entries = proxy->CharDataSpan;
        for (var index = 0; index < entries.Length && index < count; index++)
        {
            var entry = entries[index];
            builder.AppendLine(
                $"[PartyListOptimization][诊断]   队员代理[{index}] \"{entry.NameString}\" " +
                $"content={entry.ContentId} home={entry.HomeWorld} current={entry.CurrentWorld} job={entry.Job}");
        }
    }

    private static void AppendMainGroup(StringBuilder builder)
    {
        var groupManager = GroupManager.Instance();
        if (groupManager == null)
        {
            builder.AppendLine("[PartyListOptimization][诊断] GroupManager 为空。");
            return;
        }

        var group = groupManager->MainGroup;
        builder.AppendLine(
            $"[PartyListOptimization][诊断] MainGroup MemberCount={group.MemberCount} " +
            $"PartyLeaderIndex={group.PartyLeaderIndex} IsAlliance={group.IsAlliance}");
    }

    private static void AppendHud(StringBuilder builder)
    {
        var hud = AgentHUD.Instance();
        if (hud == null)
        {
            builder.AppendLine("[PartyListOptimization][诊断] AgentHUD 为空。");
            return;
        }

        builder.AppendLine(
            $"[PartyListOptimization][诊断] AgentHUD PartyMemberCount={hud->PartyMemberCount} " +
            $"TargetPartyMemberId={hud->TargetPartyMemberId}");

        var members = hud->PartyMembers;
        for (var index = 0; index < members.Length; index++)
        {
            var member = members[index];
            var objectPointer = member.Object == null ? "null" : ((nint)member.Object).ToString("X");
            var memberType = *(int*)((byte*)&member + 0x1C);
            builder.AppendLine(
                $"[PartyListOptimization][诊断]   HUD成员[{index}] 类型={memberType} entity={member.EntityId:X8} " +
                $"content={member.ContentId} index={member.Index} object={objectPointer}");
        }
    }

    private static void AppendPartyList(StringBuilder builder, IGameGui gameGui)
    {
        var addon = gameGui.GetAddonByName<AddonPartyList>(AddonName, 1);
        if (addon == null)
        {
            builder.AppendLine("[PartyListOptimization][诊断] _PartyList 不存在。");
            return;
        }

        builder.AppendLine(
            $"[PartyListOptimization][诊断] _PartyList ready={addon->AtkUnitBase.IsReady} " +
            $"visible={addon->AtkUnitBase.IsVisible} id={addon->AtkUnitBase.Id} " +
            $"MemberCount={addon->MemberCount} TrustCount={addon->TrustCount} PetCount={addon->PetCount} " +
            $"ChocoboCount={addon->ChocoboCount} HoveredIndex={addon->HoveredIndex} " +
            $"TargetedIndex={addon->TargetedIndex} RowHeight={addon->RowHeight}");

        var members = addon->PartyMembers;
        for (var slot = 0; slot < members.Length; slot++)
        {
            var member = members[slot];
            var nameText = member.Name != null ? member.Name->NodeText.ToString() : string.Empty;
            builder.AppendLine(
                $"[PartyListOptimization][诊断]   槽位[{slot}] DisplayRow={member.DisplayRow} " +
                $"文本=\"{nameText}\" 容器={DescribeNode(member.NameAndBarsContainer)} " +
                $"碰撞={DescribeCollision(member.Collision)}");        }
    }

    private static void AppendNumberArray(StringBuilder builder)
    {
        var numbers = PartyListNumberArray.Instance();
        if (numbers == null)
        {
            builder.AppendLine("[PartyListOptimization][诊断] PartyListNumberArray 为空。");
            return;
        }

        builder.AppendLine(
            $"[PartyListOptimization][诊断] PartyListNumberArray IsVisible={numbers->IsVisible} " +
            $"IsCrossRealmParty={numbers->IsCrossRealmParty} PartyListCount={numbers->PartyListCount} " +
            $"PartyLeaderIndex={numbers->PartyLeaderIndex} PetCount={numbers->PetCount} " +
            $"ChocoboCount={numbers->ChocoboCount}");

        var members = numbers->PartyMembers;
        for (var index = 0; index < members.Length; index++)
        {
            var member = members[index];
            builder.AppendLine(
                $"[PartyListOptimization][诊断]   数字槽[{index}] EntityId={member.EntityId:X8} " +
                $"DisplayRow={member.DisplayRow} Targetable={member.Targetable} " +
                $"Level={member.Level} ClassIconId={member.ClassIconId}");
        }
    }

    private static string DescribeNode(AtkResNode* node) =>
        node == null
            ? "null"
            : $"({node->ScreenX:F0},{node->ScreenY:F0},{node->Width}x{node->Height})";

    private static string DescribeCollision(AtkCollisionNode* node) =>
        node == null
            ? "null"
            : $"({node->ScreenX:F0},{node->ScreenY:F0},{node->Width}x{node->Height}) " +
              $"flags=0x{(ushort)node->NodeFlags:X4} draw=0x{node->DrawFlags:X8} " +
              $"drawDisabled={(node->IsDrawDisabled ? 1 : 0)} 可见={(node->IsVisible() ? 1 : 0)}";
}
