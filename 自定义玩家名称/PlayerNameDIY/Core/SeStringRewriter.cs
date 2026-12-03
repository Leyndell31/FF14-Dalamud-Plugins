using System.Globalization;
using System.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Lumina.Text.ReadOnly;
using LuminaMacroCode = Lumina.Text.Payloads.MacroCode;

namespace PlayerNameDIY.Core;

/// <summary>
/// 只重写可见文本 Payload，完整保留身份与颜色/图标/链接等控制 Payload。
/// </summary>
public static class SeStringRewriter
{
    /// <summary>
    /// 解析并重写已编码的 SeString 字节。成功时输出不含结尾 NUL；
    /// 无改动时 <paramref name="rewrittenEncoded"/> 为空。
    /// </summary>
    public static bool TryRewrite(
        ReadOnlySpan<byte> source,
        NameResolutionIndex index,
        out byte[] rewrittenEncoded)
    {
        ArgumentNullException.ThrowIfNull(index);

        var parsed = SeString.Parse(source);
        if (!TryRewrite(parsed, index, null, out var rewritten))
        {
            rewrittenEncoded = [];
            return false;
        }

        rewrittenEncoded = rewritten.Encode();
        return true;
    }

    /// <summary>
    /// 重写一个已解析的 SeString。没有可见文本变化时返回原对象。
    /// <paramref name="linkedResolver"/> 用于处理玩家链接（PlayerPayload）后面
    /// 的可见名字，例如聊天中的远距离玩家匿名。
    /// </summary>
    public static bool TryRewrite(
        SeString source,
        NameResolutionIndex index,
        Func<string, uint, NameReplacementDecision>? linkedResolver,
        out SeString rewritten)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(index);

        List<Payload>? rewrittenPayloads = null;
        LinkedPlayer? linkedPlayer = null;
        var payloads = source.Payloads;

        for (var payloadIndex = 0; payloadIndex < payloads.Count; payloadIndex++)
        {
            var payload = payloads[payloadIndex];
            Payload outputPayload = payload;

            if (payload is PlayerPayload playerPayload)
            {
                var normalizedName = CharacterKey.NormalizeName(playerPayload.PlayerName);
                linkedPlayer = normalizedName.Length == 0 ||
                               !TryGetWorldId(playerPayload, out var worldId)
                    ? null
                    : new LinkedPlayer(
                        normalizedName,
                        ResolveLinked(playerPayload.PlayerName, worldId, index, linkedResolver));

                // 少数系统消息只发送链接宏本身，可见名字由链接渲染、后面没有可改写的文本。
                // 此时把链接整体换成普通文本，否则名字永远不会被替换。
                // 注意：链接与名字之间可能夹着颜色/图标等 Payload，必须扫描整段消息再决定。
                if (linkedResolver is not null &&
                    linkedPlayer is { } macroLinked &&
                    macroLinked.Decision.ChangesVisibleText &&
                    !IsNameCarriedByFollowingPayload(payloads, payloadIndex, macroLinked))
                {
                    outputPayload = new TextPayload(
                        macroLinked.Decision.GetVisibleText(playerPayload.PlayerName));
                    linkedPlayer = null;
                }
            }
            else if (payload is TextPayload textPayload)
            {
                if (TryRewriteText(
                        textPayload.Text,
                        index,
                        linkedPlayer,
                        out var rewrittenText,
                        out var matchedLinkedPlayer))
                {
                    outputPayload = new TextPayload(rewrittenText);
                }

                if (matchedLinkedPlayer)
                {
                    linkedPlayer = null;
                }
            }
            else if (linkedPlayer is not null &&
                     payload is RawPayload rawPayload &&
                     rawPayload.Equals(RawPayload.LinkTerminator))
            {
                linkedPlayer = null;
            }

            if (rewrittenPayloads is not null)
            {
                rewrittenPayloads.Add(outputPayload);
                continue;
            }

            if (ReferenceEquals(outputPayload, payload))
            {
                continue;
            }

            rewrittenPayloads = new List<Payload>(payloads.Count);
            for (var priorIndex = 0; priorIndex < payloadIndex; priorIndex++)
            {
                rewrittenPayloads.Add(payloads[priorIndex]);
            }

            rewrittenPayloads.Add(outputPayload);
        }

        if (rewrittenPayloads is null)
        {
            rewritten = source;
            return false;
        }

        rewritten = new SeString(rewrittenPayloads);
        return true;
    }

    private static NameReplacementDecision ResolveLinked(
        string name,
        uint worldId,
        NameResolutionIndex index,
        Func<string, uint, NameReplacementDecision>? linkedResolver) =>
        linkedResolver is null
            ? index.ResolveExact(name, worldId)
            : linkedResolver(name, worldId);

    /// <summary>
    /// 判断玩家链接后面是否还有承载该名字的可见文本。
    /// 链接与名字之间可能夹着颜色、跨服图标等控制 Payload，所以必须扫描整段消息：
    /// 只有当整段消息里都不存在承载该名字的文本时，才认为可见名字由链接宏本身渲染。
    /// </summary>
    private static bool IsNameCarriedByFollowingPayload(
        List<Payload> payloads,
        int payloadIndex,
        LinkedPlayer linkedPlayer)
    {
        for (var index = payloadIndex + 1; index < payloads.Count; index++)
        {
            if (payloads[index] is not TextPayload nextText ||
                string.IsNullOrEmpty(nextText.Text))
            {
                continue;
            }

            var normalizedNext = CharacterKey.NormalizeName(nextText.Text);
            if (normalizedNext.StartsWith(linkedPlayer.NormalizedName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool TryGetWorldId(PlayerPayload playerPayload, out uint worldId)
    {
        // 通过已编码的链接宏读取服务器 ID，避免在登录/传送/退出过程中等待服务。
        var encoded = playerPayload.Encode();
        var payloads = new ReadOnlySeStringSpan(encoded);
        foreach (var payload in payloads)
        {
            if (payload.Type != ReadOnlySePayloadType.Macro ||
                payload.MacroCode != LuminaMacroCode.Link)
            {
                break;
            }

            if (payload.TryGetExpression(
                    out _,
                    out _,
                    out var worldExpression,
                    out _,
                    out _) &&
                worldExpression.TryGetUInt(out worldId) &&
                worldId > 0)
            {
                return true;
            }

            if (payload.TryGetExpression(
                    out _,
                    out var legacyWorldExpression,
                    out _,
                    out _) &&
                legacyWorldExpression.TryGetUInt(out worldId) &&
                worldId > 0)
            {
                return true;
            }

            break;
        }

        worldId = 0;
        return false;
    }

    private static bool TryRewriteText(
        string? text,
        NameResolutionIndex index,
        LinkedPlayer? linkedPlayer,
        out string rewritten,
        out bool matchedLinkedPlayer)
    {
        rewritten = text ?? string.Empty;
        matchedLinkedPlayer = false;
        if (string.IsNullOrEmpty(text) ||
            (linkedPlayer is null && index.Candidates.Count == 0))
        {
            return false;
        }

        var normalizedText = NormalizedText.Create(text);
        if (normalizedText is null || normalizedText.Value.Value.Length == 0)
        {
            return false;
        }

        var matches = new List<TextMatch>();
        if (linkedPlayer is { } exactPlayer)
        {
            normalizedText.Value.AddMatches(
                exactPlayer.NormalizedName,
                exactPlayer.Decision,
                isExact: true,
                allowCjkAdjacent: true,
                matches);
        }

        foreach (var candidate in index.Candidates)
        {
            normalizedText.Value.AddMatches(
                candidate.NormalizedName,
                candidate.Decision,
                isExact: false,
                index.AllowCjkAdjacentNames,
                matches);
        }

        if (matches.Count == 0)
        {
            return false;
        }

        matches.Sort(TextMatchComparer.Instance);
        var selectedThrough = 0;
        var outputThrough = 0;
        StringBuilder? builder = null;

        foreach (var match in matches)
        {
            if (match.Start < selectedThrough)
            {
                continue;
            }

            selectedThrough = match.End;
            matchedLinkedPlayer |= match.IsExact;

            var replacement = match.Decision.GetVisibleText(
                text.Substring(match.Start, match.Length));
            if (replacement.AsSpan().SequenceEqual(
                    text.AsSpan(match.Start, match.Length)))
            {
                continue;
            }

            builder ??= new StringBuilder(text.Length + replacement.Length);
            builder.Append(text, outputThrough, match.Start - outputThrough);
            builder.Append(replacement);
            outputThrough = match.End;
        }

        if (builder is null)
        {
            return false;
        }

        builder.Append(text, outputThrough, text.Length - outputThrough);
        rewritten = builder.ToString();
        return true;
    }

    /// <summary>中日文文字（含全角字符）；这些字符之间不存在单词边界的概念。</summary>
    private static bool IsCjkCharacter(char value) =>
        value is >= '\u3040' and <= '\u30FF' ||
        value is >= '\u3400' and <= '\u4DBF' ||
        value is >= '\u4E00' and <= '\u9FFF' ||
        value is >= '\uF900' and <= '\uFAFF' ||
        value is >= '\uFF00' and <= '\uFFEF';

    private static bool IsNameCharacter(char value)
    {
        if (char.IsLetterOrDigit(value) ||
            value is '\'' or '\u2019' or '\u02BC' or '-' or '\u2010' or '\u2011')
        {
            return true;
        }

        return char.GetUnicodeCategory(value) is
            UnicodeCategory.NonSpacingMark or
            UnicodeCategory.SpacingCombiningMark or
            UnicodeCategory.EnclosingMark;
    }

    private readonly record struct LinkedPlayer(
        string NormalizedName,
        NameReplacementDecision Decision);

    private readonly record struct TextMatch(
        int Start,
        int Length,
        NameReplacementDecision Decision,
        bool IsExact)
    {
        public int End => Start + Length;
    }

    private sealed class TextMatchComparer : IComparer<TextMatch>
    {
        public static TextMatchComparer Instance { get; } = new();

        public int Compare(TextMatch left, TextMatch right)
        {
            var startComparison = left.Start.CompareTo(right.Start);
            if (startComparison != 0)
            {
                return startComparison;
            }

            var exactComparison = right.IsExact.CompareTo(left.IsExact);
            if (exactComparison != 0)
            {
                return exactComparison;
            }

            return right.Length.CompareTo(left.Length);
        }
    }

    private readonly record struct NormalizedText(
        string Value,
        int[] OriginalStarts,
        int[] OriginalEnds,
        string Original)
    {
        public static NormalizedText? Create(string source)
        {
            try
            {
                var value = new StringBuilder(source.Length);
                var starts = new List<int>(source.Length);
                var ends = new List<int>(source.Length);
                var textElements = StringInfo.GetTextElementEnumerator(source);
                var whitespaceStart = -1;
                var whitespaceEnd = -1;

                while (textElements.MoveNext())
                {
                    var originalStart = textElements.ElementIndex;
                    var element = (string)textElements.Current!;
                    var originalEnd = originalStart + element.Length;
                    var normalizedElement = element
                        .Normalize(NormalizationForm.FormKC)
                        .ToUpperInvariant();

                    foreach (var character in normalizedElement)
                    {
                        if (char.IsWhiteSpace(character))
                        {
                            if (value.Length > 0)
                            {
                                whitespaceStart = whitespaceStart < 0
                                    ? originalStart
                                    : whitespaceStart;
                                whitespaceEnd = originalEnd;
                            }

                            continue;
                        }

                        if (whitespaceStart >= 0)
                        {
                            value.Append(' ');
                            starts.Add(whitespaceStart);
                            ends.Add(whitespaceEnd);
                            whitespaceStart = -1;
                            whitespaceEnd = -1;
                        }

                        value.Append(character);
                        starts.Add(originalStart);
                        ends.Add(originalEnd);
                    }
                }

                return new NormalizedText(
                    value.ToString(),
                    [.. starts],
                    [.. ends],
                    source);
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        public void AddMatches(
            string candidate,
            NameReplacementDecision decision,
            bool isExact,
            bool allowCjkAdjacent,
            List<TextMatch> matches)
        {
            if (candidate.Length == 0 || candidate.Length > Value.Length)
            {
                return;
            }

            var searchStart = 0;
            while (searchStart <= Value.Length - candidate.Length)
            {
                var normalizedStart = Value.IndexOf(
                    candidate,
                    searchStart,
                    StringComparison.Ordinal);
                if (normalizedStart < 0)
                {
                    return;
                }

                var normalizedEnd = normalizedStart + candidate.Length;
                searchStart = normalizedStart + 1;

                if ((normalizedStart > 0 &&
                     OriginalStarts[normalizedStart] ==
                     OriginalStarts[normalizedStart - 1]) ||
                    (normalizedEnd < Value.Length &&
                     OriginalEnds[normalizedEnd - 1] ==
                     OriginalEnds[normalizedEnd]))
                {
                    continue;
                }

                var originalStart = OriginalStarts[normalizedStart];
                var originalEnd = OriginalEnds[normalizedEnd - 1];

                // 左侧仍严格：名字前面若是汉字，多半是正文词汇的一部分，不替换。
                var leftBlocks = originalStart > 0 &&
                                 IsNameCharacter(Original[originalStart - 1]);

                // 右侧放宽：中文系统消息里名字后面紧跟汉字且没有空格
                //（如“迹宸将罗波那打倒了。”），此时必须允许命中，否则永远替换不到。
                var rightBlocks = originalEnd < Original.Length &&
                                  IsNameCharacter(Original[originalEnd]) &&
                                  !(allowCjkAdjacent && IsCjkCharacter(Original[originalEnd]));

                if (!isExact && (leftBlocks || rightBlocks))
                {
                    continue;
                }

                matches.Add(new TextMatch(
                    originalStart,
                    originalEnd - originalStart,
                    decision,
                    isExact));
            }
        }
    }
}
