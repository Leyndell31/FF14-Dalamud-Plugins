namespace PlayerNameDIY.Core;

/// <summary>
/// 玩家在当前显示策略中的分类。
/// </summary>
public enum PlayerCategory
{
    /// <summary>本机登录角色。</summary>
    Self = 0,

    /// <summary>小队或团队成员（含自己）。</summary>
    Group = 1,

    /// <summary>其他可见玩家（路人）。</summary>
    Other = 2,
}
