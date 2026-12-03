namespace PlayerNameDIY.Core;

/// <summary>
/// 校验重写后的原生文本，并为它创建独立的、以 NUL 结尾的缓冲区。
/// 调用方必须在整个原生调用期间保持返回数组被固定（pinned）。
/// </summary>
public static class NativeTextBuffer
{
    // 原生文本都很短；拒绝异常大的重写，避免在游戏线程上产生巨额分配。
    public const int MaximumEncodedByteCount = 65_535;

    /// <summary>
    /// 把编码后的文本复制进一个独立的 C 字符串缓冲区。空输入合法，代表隐藏名字。
    /// </summary>
    public static bool TryCreateNullTerminatedBuffer(
        ReadOnlySpan<byte> rewritten,
        out byte[] nullTerminated)
    {
        if (rewritten.Length > MaximumEncodedByteCount || rewritten.IndexOf((byte)0) >= 0)
        {
            nullTerminated = [];
            return false;
        }

        nullTerminated = new byte[rewritten.Length + 1];
        rewritten.CopyTo(nullTerminated);
        return true;
    }
}
