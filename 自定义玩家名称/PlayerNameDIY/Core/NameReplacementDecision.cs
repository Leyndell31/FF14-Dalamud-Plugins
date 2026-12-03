namespace PlayerNameDIY.Core;

/// <summary>
/// 描述一个可见名字最终应如何显示。
/// </summary>
public readonly record struct NameReplacementDecision
{
    private NameReplacementDecision(bool replace, bool hide, string value)
    {
        Replace = replace;
        Hide = hide;
        Value = value;
    }

    /// <summary>保持游戏原文（失败时也回退到该状态）。</summary>
    public static NameReplacementDecision Keep { get; } = new(false, false, string.Empty);

    /// <summary>清空可见名字。</summary>
    public static NameReplacementDecision HideName { get; } = new(false, true, string.Empty);

    public bool Replace { get; }

    public bool Hide { get; }

    /// <summary>替换后的可见文本；仅 <see cref="Replace"/> 为 true 时有效。</summary>
    public string Value { get; }

    public bool ChangesVisibleText => Replace || Hide;

    public static NameReplacementDecision ReplaceWith(string? value) =>
        string.IsNullOrEmpty(value)
            ? HideName
            : new NameReplacementDecision(true, false, value);

    /// <summary>把该决定应用到一段可见文本。</summary>
    public string GetVisibleText(string originalText) => Replace
        ? Value
        : Hide
            ? string.Empty
            : originalText;
}
