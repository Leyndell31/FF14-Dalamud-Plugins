using System.Text;

namespace PlayerNameDIY.Core;

/// <summary>
/// 用于精确匹配一名玩家的本地身份键：规范化后的真实姓名 + 所属服务器 ID。
/// </summary>
public readonly record struct CharacterKey
{
    private CharacterKey(string normalizedName, uint homeWorldId)
    {
        NormalizedName = normalizedName;
        HomeWorldId = homeWorldId;
    }

    public string NormalizedName { get; }

    public uint HomeWorldId { get; }

    public static bool TryCreate(
        string? characterName,
        uint homeWorldId,
        out CharacterKey key)
    {
        key = default;
        if (homeWorldId == 0)
        {
            return false;
        }

        var normalizedName = NormalizeName(characterName);
        if (normalizedName.Length == 0)
        {
            return false;
        }

        key = new CharacterKey(normalizedName, homeWorldId);
        return true;
    }

    /// <summary>
    /// 做 Unicode 兼容规范化、把所有空白折叠成单个空格并去掉首尾空白，最后统一大写。
    /// </summary>
    public static string NormalizeName(string? characterName)
    {
        if (string.IsNullOrWhiteSpace(characterName))
        {
            return string.Empty;
        }

        string compatibleName;
        try
        {
            compatibleName = characterName.Normalize(NormalizationForm.FormKC);
        }
        catch (ArgumentException)
        {
            // 手工编辑过的配置文件可能含有不成对的代理项，不能让整份配置失效。
            return string.Empty;
        }

        var builder = new StringBuilder(compatibleName.Length);
        var needsSeparator = false;
        foreach (var character in compatibleName)
        {
            if (char.IsWhiteSpace(character))
            {
                needsSeparator = builder.Length > 0;
                continue;
            }

            if (needsSeparator)
            {
                builder.Append(' ');
                needsSeparator = false;
            }

            builder.Append(character);
        }

        return builder.ToString().ToUpperInvariant();
    }

    public override string ToString() => $"{NormalizedName}@{HomeWorldId}";
}
