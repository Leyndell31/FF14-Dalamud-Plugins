using Dalamud.Configuration;

namespace PlayerNameDIY.Configuration;

/// <summary>
/// 插件持久化设置。运行期查找状态由不可变的 <c>NameResolutionIndex</c> 承担，不在此序列化。
/// </summary>
public sealed class PluginConfiguration : IPluginConfiguration
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;

    /// <summary>插件总开关。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>自定义自己的游戏名。</summary>
    public bool SelfNameEnabled { get; set; }

    public string SelfName { get; set; } = string.Empty;

    /// <summary>自定义自己的称号（显示在游戏名上方）。</summary>
    public bool SelfTitleEnabled { get; set; }

    public string SelfTitle { get; set; } = string.Empty;

    /// <summary>自定义自己的部队简称。</summary>
    public bool SelfFreeCompanyEnabled { get; set; }

    public string SelfFreeCompany { get; set; } = string.Empty;

    /// <summary>把小队/团队成员的游戏名改为“职业名+编号”。</summary>
    public bool PartyJobNameEnabled { get; set; }

    /// <summary>把其他玩家（非小队/团队）的游戏名改为职业名。</summary>
    public bool OtherJobNameEnabled { get; set; }

    /// <summary>让无法获知职业的远距离聊天玩家显示为“匿名玩家N”。</summary>
    public bool AnonymizeDistantChatEnabled { get; set; }

    /// <summary>排查“名字没有被替换”时输出聊天与原生文本的 Payload 结构日志。</summary>
    public bool DebugChatDiagnostics { get; set; }

    /// <summary>
    /// 允许名字后面紧跟中日文字符时也被替换。
    /// 中文系统消息（如“迹宸将罗波那打倒了。”）里名字与后续汉字之间没有空格，
    /// 关闭该项会导致这类消息完全无法替换。
    /// </summary>
    public bool AllowCjkAdjacentNames { get; set; } = true;

    /// <summary>修复旧版本或手工编辑产生的非法值。</summary>
    public bool Normalize()
    {
        var changed = false;

        if (Version != CurrentVersion)
        {
            Version = CurrentVersion;
            changed = true;
        }

        if (SelfName is null)
        {
            SelfName = string.Empty;
            changed = true;
        }

        if (SelfTitle is null)
        {
            SelfTitle = string.Empty;
            changed = true;
        }

        if (SelfFreeCompany is null)
        {
            SelfFreeCompany = string.Empty;
            changed = true;
        }

        return changed;
    }
}
