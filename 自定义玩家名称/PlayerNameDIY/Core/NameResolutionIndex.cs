using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using PlayerNameDIY.Configuration;

namespace PlayerNameDIY.Core;

/// <summary>
/// 所有可见名字替换路径共用的不可变快照。
/// 由配置与当前玩家快照构建；配置或队伍/职业发生变化时整体重建。
/// </summary>
public sealed class NameResolutionIndex
{
    /// <summary>单个替换文本允许的最大 UTF-8 字节数。</summary>
    public const int MaximumReplacementUtf8ByteCount = 192;

    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    private readonly Dictionary<CharacterKey, NameEntry> exact;
    private readonly Dictionary<string, NameReplacementDecision> contextFree;
    private readonly NameCandidate[] candidateArray;

    private NameResolutionIndex(
        Dictionary<CharacterKey, NameEntry> exact,
        Dictionary<string, NameReplacementDecision> contextFree,
        NameCandidate[] candidates,
        bool allowCjkAdjacentNames)
    {
        this.exact = exact;
        this.contextFree = contextFree;
        candidateArray = candidates;
        Candidates = new ReadOnlyCollection<NameCandidate>(candidateArray);
        AllowCjkAdjacentNames = allowCjkAdjacentNames;
        MaximumCandidateUtf8ByteCount = candidates.Length == 0
            ? 0
            : candidates.Max(candidate => candidate.Utf8ByteCount);
    }

    public static NameResolutionIndex Empty { get; } = new(
        new Dictionary<CharacterKey, NameEntry>(),
        new Dictionary<string, NameReplacementDecision>(StringComparer.Ordinal),
        [],
        allowCjkAdjacentNames: false);

    /// <summary>有效的、带服务器信息的映射数量。</summary>
    public int Count => exact.Count;

    /// <summary>名字后面紧跟汉字时是否也算命中（中文系统消息必需）。</summary>
    public bool AllowCjkAdjacentNames { get; }

    /// <summary>可以脱离服务器上下文安全替换的完整姓名。</summary>
    public IReadOnlyList<NameCandidate> Candidates { get; }

    public int MaximumCandidateUtf8ByteCount { get; }

    public static NameResolutionIndex Build(
        PluginConfiguration config,
        PlayerSnapshot snapshot,
        Func<uint, string> jobNameResolver,
        AnonymousNameAllocator anonymousNames)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(jobNameResolver);
        ArgumentNullException.ThrowIfNull(anonymousNames);

        if (snapshot.Entries.Count == 0)
        {
            return Empty;
        }

        var exact = new Dictionary<CharacterKey, NameEntry>(snapshot.Entries.Count);
        var grouped = new Dictionary<string, DecisionGroup>(StringComparer.Ordinal);
        var replacementOutputs = new List<string>();

        foreach (var entry in snapshot.Entries)
        {
            if (!CharacterKey.TryCreate(entry.Name, entry.HomeWorldId, out var key))
            {
                continue;
            }

            var isJobNameTarget = IsJobNameReplacementTarget(config, entry);
            var decision = Decide(config, entry, jobNameResolver);

            // 处于“改为职业名”范围内、但职业读不出来（距离太远）→ 显示为“匿名玩家N”。
            if (decision == NameReplacementDecision.Keep &&
                isJobNameTarget &&
                config.AnonymizeDistantChatEnabled)
            {
                var anonymousName = anonymousNames.GetOrCreate(entry.Name, entry.HomeWorldId);
                if (!string.IsNullOrEmpty(anonymousName))
                {
                    decision = NameReplacementDecision.ReplaceWith(anonymousName);
                }
            }

            if (!exact.TryAdd(key, new NameEntry(decision, isJobNameTarget)))
            {
                continue;
            }

            if (decision.Replace)
            {
                var normalizedOutput = CharacterKey.NormalizeName(decision.Value);
                if (normalizedOutput.Length > 0)
                {
                    replacementOutputs.Add(normalizedOutput);
                }
            }

            if (!grouped.TryGetValue(key.NormalizedName, out var group))
            {
                grouped.Add(
                    key.NormalizedName,
                    new DecisionGroup(NormalizeDisplayName(entry.Name), decision));
                continue;
            }

            group.Add(decision);
        }

        var contextFree = new Dictionary<string, NameReplacementDecision>(
            grouped.Count,
            StringComparer.Ordinal);
        var candidates = new List<NameCandidate>(grouped.Count);

        foreach (var (normalizedName, group) in grouped)
        {
            // 如果某个替换结果里包含了这个真实姓名，说明它可能被二次替换，禁用无上下文替换。
            if (group.IsAmbiguous ||
                replacementOutputs.Any(output => ContainsCompleteName(output, normalizedName)))
            {
                continue;
            }

            contextFree.Add(normalizedName, group.Decision);
            if (!group.Decision.ChangesVisibleText)
            {
                continue;
            }

            if (!TryEncodeUtf8(group.OriginalName, out var utf8Name))
            {
                continue;
            }

            candidates.Add(new NameCandidate(
                group.OriginalName,
                normalizedName,
                group.Decision,
                utf8Name));
        }

        candidates.Sort(static (left, right) =>
        {
            var lengthComparison = right.Utf8ByteCount.CompareTo(left.Utf8ByteCount);
            return lengthComparison != 0
                ? lengthComparison
                : string.CompareOrdinal(left.NormalizedName, right.NormalizedName);
        });

        return new NameResolutionIndex(exact, contextFree, [.. candidates], config.AllowCjkAdjacentNames);
    }

    /// <summary>在已知所属服务器时精确解析一个玩家名。</summary>
    public NameReplacementDecision ResolveExact(string? name, uint homeWorldId)
    {
        if (!CharacterKey.TryCreate(name, homeWorldId, out var key))
        {
            return NameReplacementDecision.Keep;
        }

        return exact.TryGetValue(key, out var entry)
            ? entry.Decision
            : NameReplacementDecision.Keep;
    }

    /// <summary>
    /// 该玩家是否处于“游戏名改为职业名”的功能范围内。
    /// 只看对应的开关是否打开，与职业能否读出、名字是否真的被替换无关；
    /// 用于决定是否一并隐藏称号/部队简称，以及职业读不出时是否退化为“匿名玩家N”。
    /// </summary>
    public bool IsJobNameReplacementTarget(string? name, uint homeWorldId)
    {
        if (!CharacterKey.TryCreate(name, homeWorldId, out var key))
        {
            return false;
        }

        return exact.TryGetValue(key, out var entry) && entry.IsJobNameReplacementTarget;
    }

    /// <summary>按玩家分类与开关判断是否处于“改为职业名”范围内（自己由自己的勾选框控制，不在此列）。</summary>
    private static bool IsJobNameReplacementTarget(
        PluginConfiguration config,
        PlayerEntry entry) => entry.Category switch
    {
        PlayerCategory.Group => config.PartyJobNameEnabled,
        PlayerCategory.Other => config.OtherJobNameEnabled,
        _ => false,
    };

    /// <summary>是否已知该玩家（用于聊天匿名的判定）。</summary>
    public bool IsKnown(string? name, uint homeWorldId) =>
        CharacterKey.TryCreate(name, homeWorldId, out var key) && exact.ContainsKey(key);

    /// <summary>在没有服务器上下文时解析一个完整玩家名。</summary>
    public NameReplacementDecision ResolveContextFree(string? name)
    {
        var normalizedName = CharacterKey.NormalizeName(name);
        if (normalizedName.Length == 0)
        {
            return NameReplacementDecision.Keep;
        }

        return contextFree.TryGetValue(normalizedName, out var decision)
            ? decision
            : NameReplacementDecision.Keep;
    }

    /// <summary>诊断用：列出所有可以脱离上下文替换的候选项及其决定。</summary>
    internal string DescribeCandidates()
    {
        if (candidateArray.Length == 0)
        {
            return "<无>";
        }

        var builder = new StringBuilder();
        foreach (var candidate in candidateArray)
        {
            if (builder.Length > 0)
            {
                builder.Append(", ");
            }

            builder.Append(candidate.OriginalName).Append("→").Append(Describe(candidate.Decision));
        }

        return builder.ToString();
    }

    /// <summary>诊断用：描述一个名字的最终决定。</summary>
    internal static string Describe(NameReplacementDecision decision) => decision.Replace
        ? "Replace(\"" + decision.Value + "\")"
        : decision.Hide
            ? "Hide"
            : "Keep";

    /// <summary>
    /// 原生热路径的零分配快速筛选：若文本中不可能含有任何候选项则返回 false。
    /// </summary>
    public bool ContainsAnyCandidate(ReadOnlySpan<byte> utf8Text)
    {
        if (utf8Text.IsEmpty)
        {
            return false;
        }

        foreach (var candidate in candidateArray)
        {
            var candidateBytes = candidate.Utf8Name;
            if (utf8Text.IndexOf(candidateBytes) >= 0 ||
                (IsAscii(candidateBytes) &&
                 ContainsAsciiCaseInsensitive(utf8Text, candidateBytes)))
            {
                return true;
            }

            if (!IsAscii(candidateBytes))
            {
                return true;
            }
        }

        return false;
    }

    private static NameReplacementDecision Decide(
        PluginConfiguration config,
        PlayerEntry entry,
        Func<uint, string> jobNameResolver)
    {
        switch (entry.Category)
        {
            case PlayerCategory.Self:
                if (config.SelfNameEnabled)
                {
                    // 勾选但输入框留空：回退成职业名（与队伍成员的显示规则一致）。
                    return string.IsNullOrWhiteSpace(config.SelfName)
                        ? CreateJobReplacement(entry, jobNameResolver)
                        : CreateReplacement(config.SelfName);
                }

                if (config.PartyJobNameEnabled && entry.Number > 0)
                {
                    return CreateJobReplacement(entry, jobNameResolver);
                }

                return NameReplacementDecision.Keep;

            case PlayerCategory.Group:
                return config.PartyJobNameEnabled
                    ? CreateJobReplacement(entry, jobNameResolver)
                    : NameReplacementDecision.Keep;

            case PlayerCategory.Other:
                return config.OtherJobNameEnabled
                    ? CreateJobReplacement(entry, jobNameResolver)
                    : NameReplacementDecision.Keep;

            default:
                return NameReplacementDecision.Keep;
        }
    }

    private static NameReplacementDecision CreateJobReplacement(
        PlayerEntry entry,
        Func<uint, string> jobNameResolver)
    {
        var jobName = jobNameResolver(entry.JobId);
        if (string.IsNullOrWhiteSpace(jobName))
        {
            return NameReplacementDecision.Keep;
        }

        var text = entry.Number > 0
            ? jobName + entry.Number.ToString(CultureInfo.InvariantCulture)
            : jobName;
        return CreateReplacement(text);
    }

    private static NameReplacementDecision CreateReplacement(string? value)
    {
        if (!IsSafeReplacement(value))
        {
            return NameReplacementDecision.Keep;
        }

        return NameReplacementDecision.ReplaceWith(value);
    }

    private static bool IsSafeReplacement(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Contains('\0'))
        {
            return false;
        }

        try
        {
            return StrictUtf8.GetByteCount(value) <= MaximumReplacementUtf8ByteCount;
        }
        catch (EncoderFallbackException)
        {
            return false;
        }
    }

    private static bool TryEncodeUtf8(string value, out byte[] bytes)
    {
        try
        {
            bytes = StrictUtf8.GetBytes(value);
            return bytes.Length > 0;
        }
        catch (EncoderFallbackException)
        {
            bytes = [];
            return false;
        }
    }

    private static bool ContainsCompleteName(string text, string candidate)
    {
        if (candidate.Length == 0 || candidate.Length > text.Length)
        {
            return false;
        }

        var searchStart = 0;
        while (searchStart <= text.Length - candidate.Length)
        {
            var matchStart = text.IndexOf(candidate, searchStart, StringComparison.Ordinal);
            if (matchStart < 0)
            {
                return false;
            }

            var matchEnd = matchStart + candidate.Length;
            if ((matchStart == 0 || !IsNameCharacter(text[matchStart - 1])) &&
                (matchEnd == text.Length || !IsNameCharacter(text[matchEnd])))
            {
                return true;
            }

            searchStart = matchStart + 1;
        }

        return false;
    }

    // 与 SeStringRewriter 保持一致：同样基于 FormKC/大写文本，使用相同的完整姓名边界。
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

    private static bool IsAscii(ReadOnlySpan<byte> value)
    {
        foreach (var character in value)
        {
            if (character > 0x7F)
            {
                return false;
            }
        }

        return true;
    }

    private static bool ContainsAsciiCaseInsensitive(
        ReadOnlySpan<byte> text,
        ReadOnlySpan<byte> candidate)
    {
        if (candidate.IsEmpty || candidate.Length > text.Length)
        {
            return false;
        }

        var lastStart = text.Length - candidate.Length;
        for (var start = 0; start <= lastStart; start++)
        {
            var matched = true;
            for (var offset = 0; offset < candidate.Length; offset++)
            {
                if (FoldAsciiCase(text[start + offset]) == FoldAsciiCase(candidate[offset]))
                {
                    continue;
                }

                matched = false;
                break;
            }

            if (matched)
            {
                return true;
            }
        }

        return false;
    }

    private static byte FoldAsciiCase(byte value) =>
        value is >= (byte)'a' and <= (byte)'z'
            ? (byte)(value - ('a' - 'A'))
            : value;

    private static string NormalizeDisplayName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        string compatibleName;
        try
        {
            compatibleName = name.Normalize(NormalizationForm.FormKC);
        }
        catch (ArgumentException)
        {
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

        return builder.ToString();
    }

    /// <summary>一名已解析玩家的完整信息：可见名字决定，以及是否处于“改为职业名”范围内。</summary>
    private readonly record struct NameEntry(
        NameReplacementDecision Decision,
        bool IsJobNameReplacementTarget);

    private sealed class DecisionGroup
    {
        public DecisionGroup(string originalName, NameReplacementDecision decision)
        {
            OriginalName = originalName;
            Decision = decision;
        }

        public string OriginalName { get; }

        public NameReplacementDecision Decision { get; }

        public bool IsAmbiguous { get; private set; }

        public void Add(NameReplacementDecision decision)
        {
            if (decision != Decision)
            {
                IsAmbiguous = true;
            }
        }
    }
}
