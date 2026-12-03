namespace PlayerNameDIY.Core;

/// <summary>
/// 某一帧内一名可见玩家（或小队成员）的显示信息。
/// </summary>
/// <param name="Name">游戏真实姓名。</param>
/// <param name="HomeWorldId">所属服务器 ID。</param>
/// <param name="JobId">当前职业 ID。</param>
/// <param name="Category">显示分类。</param>
/// <param name="Number">同职业内顺序编号；非小队/团队成员为 0。</param>
public readonly record struct PlayerEntry(
    string Name,
    uint HomeWorldId,
    uint JobId,
    PlayerCategory Category,
    int Number);
