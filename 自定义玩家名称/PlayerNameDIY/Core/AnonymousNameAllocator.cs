using System.Globalization;

namespace PlayerNameDIY.Core;

/// <summary>
/// 为“读不到职业”的玩家分配稳定的“匿名玩家N”显示名。
/// 同一个玩家在任何显示位置、任何一次索引重建后都拿到同一个编号。
/// </summary>
public sealed class AnonymousNameAllocator
{
    private readonly Dictionary<CharacterKey, string> names = new();
    private readonly object gate = new();

    private int counter;

    /// <summary>取得该玩家的匿名名；无法构成身份键（名字为空或服务器未知）时返回空串。</summary>
    public string GetOrCreate(string? name, uint homeWorldId)
    {
        if (!CharacterKey.TryCreate(name, homeWorldId, out var key))
        {
            return string.Empty;
        }

        lock (gate)
        {
            if (names.TryGetValue(key, out var existing))
            {
                return existing;
            }

            counter++;
            var anonymousName = "匿名玩家" + counter.ToString(CultureInfo.InvariantCulture);
            names[key] = anonymousName;
            return anonymousName;
        }
    }
}
