namespace PlayerNameDIY.Core;

/// <summary>
/// 一个完整、无歧义、可以安全替换的玩家姓名候选项。
/// </summary>
public sealed class NameCandidate
{
    private readonly byte[] utf8Name;

    internal NameCandidate(
        string originalName,
        string normalizedName,
        NameReplacementDecision decision,
        byte[] utf8Name)
    {
        OriginalName = originalName;
        NormalizedName = normalizedName;
        Decision = decision;
        this.utf8Name = utf8Name;
    }

    /// <summary>配置中记录的真实姓名（仅折叠空白，保留显示大小写）。</summary>
    public string OriginalName { get; }

    /// <summary>由 <see cref="CharacterKey.NormalizeName"/> 生成的查表形式。</summary>
    public string NormalizedName { get; }

    public NameReplacementDecision Decision { get; }

    /// <summary>预先编码的字节，用于原生热路径快速筛选。</summary>
    public ReadOnlySpan<byte> Utf8Name => utf8Name;

    public int Utf8ByteCount => utf8Name.Length;
}
