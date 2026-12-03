using System.Globalization;
using System.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;

namespace PlayerNameDIY.Core;

/// <summary>
/// 调试用：把 SeString 的 Payload 结构描述成一行可读文本，用于定位“名字没有被替换”的消息。
/// 只在用户打开诊断开关时才会被调用。
/// </summary>
internal static class SeStringDiagnostics
{
    private const int MaximumTextLength = 48;

    public static string Describe(
        SeString? seString,
        NameResolutionIndex index,
        Func<string, uint, NameReplacementDecision>? linkedResolver)
    {
        if (seString is null)
        {
            return "<null>";
        }

        var builder = new StringBuilder();
        foreach (var payload in seString.Payloads)
        {
            if (builder.Length > 0)
            {
                builder.Append(" | ");
            }

            DescribePayload(payload, index, linkedResolver, builder);
        }

        return builder.Length == 0 ? "<empty>" : builder.ToString();
    }

    public static string Describe(
        ReadOnlySpan<byte> encoded,
        NameResolutionIndex index,
        Func<string, uint, NameReplacementDecision>? linkedResolver)
    {
        try
        {
            return Describe(SeString.Parse(encoded), index, linkedResolver);
        }
        catch (Exception)
        {
            return "<解析失败>";
        }
    }

    /// <summary>该 SeString 是否可能含有候选项名字（不要求单词边界）。</summary>
    public static bool ContainsCandidate(SeString? seString, NameResolutionIndex index)
    {
        if (seString is null || index.Candidates.Count == 0)
        {
            return false;
        }

        foreach (var payload in seString.Payloads)
        {
            var text = payload switch
            {
                TextPayload textPayload => textPayload.Text,
                PlayerPayload playerPayload => playerPayload.PlayerName,
                _ => null,
            };

            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            foreach (var candidate in index.Candidates)
            {
                if (text.Contains(candidate.OriginalName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>该 SeString 是否含有指定名字（含藏在链接宏等原始 Payload 里的情况）。</summary>
    public static bool ContainsName(SeString? seString, string? name)
    {
        if (seString is null || string.IsNullOrEmpty(name))
        {
            return false;
        }

        foreach (var payload in seString.Payloads)
        {
            var text = payload switch
            {
                TextPayload textPayload => textPayload.Text,
                PlayerPayload playerPayload => playerPayload.PlayerName,
                _ => null,
            };

            if (!string.IsNullOrEmpty(text) &&
                text.Contains(name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        try
        {
            var bytes = Encoding.UTF8.GetBytes(name);
            return seString.Encode().AsSpan().IndexOf(bytes) >= 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static string ToHex(ReadOnlySpan<byte> bytes, int maximumBytes)
    {
        var length = Math.Min(bytes.Length, maximumBytes);
        var builder = new StringBuilder(length * 3);
        for (var index = 0; index < length; index++)
        {
            if (index > 0)
            {
                builder.Append(' ');
            }

            builder.Append(bytes[index].ToString("X2", CultureInfo.InvariantCulture));
        }

        if (bytes.Length > length)
        {
            builder.Append(" …");
        }

        return builder.ToString();
    }

    private static void DescribePayload(
        Payload payload,
        NameResolutionIndex index,
        Func<string, uint, NameReplacementDecision>? linkedResolver,
        StringBuilder builder)
    {
        switch (payload)
        {
            case TextPayload textPayload:
                builder.Append("Text(\"").Append(Truncate(textPayload.Text)).Append("\")");
                return;

            case PlayerPayload playerPayload:
                builder.Append("Player(\"").Append(Truncate(playerPayload.PlayerName)).Append('"');
                if (SeStringRewriter.TryGetWorldId(playerPayload, out var worldId))
                {
                    var decision = linkedResolver is null
                        ? index.ResolveExact(playerPayload.PlayerName, worldId)
                        : linkedResolver(playerPayload.PlayerName, worldId);
                    builder
                        .Append(", world=").Append(worldId)
                        .Append(", known=")
                        .Append(index.IsKnown(playerPayload.PlayerName, worldId) ? "yes" : "no")
                        .Append(", decision=").Append(DescribeDecision(decision));
                }
                else
                {
                    builder.Append(", world=?, decision=?");
                }

                builder.Append(')');
                return;

            case RawPayload rawPayload when rawPayload.Equals(RawPayload.LinkTerminator):
                builder.Append("LinkTerminator");
                return;

            default:
                builder.Append(payload.Type).Append('(').Append(payload.GetType().Name).Append(')');
                return;
        }
    }

    private static string DescribeDecision(NameReplacementDecision decision) =>
        NameResolutionIndex.Describe(decision);

    private static string Truncate(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value.Length <= MaximumTextLength
            ? value
            : value[..MaximumTextLength] + "…";
    }
}
