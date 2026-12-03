using Dalamud.Game.Chat;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;
using PlayerNameDIY.Core;

namespace PlayerNameDIY.GlobalNames;

/// <summary>
/// 重写新收到的聊天消息的“发送者”和“正文”可见文本，不改变其身份 Payload。
/// 对无法获知职业的远距离玩家，可按配置显示为“匿名玩家N”。
/// </summary>
public sealed class ChatNameRewriter : IDisposable
{
    private const long ErrorLogIntervalMilliseconds = 60_000;

    private readonly IChatGui chatGui;
    private readonly IPluginLog log;
    private readonly AnonymousNameAllocator anonymousNames;
    private readonly object lifecycleGate = new();

    private NameResolutionIndex index;
    private bool anonymizeDistant;
    private bool diagnosticsEnabled;
    private string diagnosticRealName = string.Empty;
    private long nextErrorLogTick;
    private long nextDiagnosticTick;
    private bool enabled;
    private bool disposed;

    public ChatNameRewriter(
        IChatGui chatGui,
        NameResolutionIndex index,
        AnonymousNameAllocator anonymousNames,
        IPluginLog log)
    {
        this.chatGui = chatGui ?? throw new ArgumentNullException(nameof(chatGui));
        this.index = index ?? throw new ArgumentNullException(nameof(index));
        this.anonymousNames = anonymousNames ?? throw new ArgumentNullException(nameof(anonymousNames));
        this.log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public void Update(
        NameResolutionIndex nextIndex,
        bool anonymize,
        bool diagnostics,
        string? realCharacterName)
    {
        ArgumentNullException.ThrowIfNull(nextIndex);
        Volatile.Write(ref index, nextIndex);
        Volatile.Write(ref anonymizeDistant, anonymize);
        Volatile.Write(ref diagnosticsEnabled, diagnostics);
        Volatile.Write(ref diagnosticRealName, realCharacterName ?? string.Empty);
    }

    public void Enable()
    {
        lock (lifecycleGate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (enabled)
            {
                return;
            }

            chatGui.ChatMessage += OnChatMessage;
            enabled = true;
        }
    }

    public void Disable()
    {
        lock (lifecycleGate)
        {
            if (!enabled)
            {
                return;
            }

            chatGui.ChatMessage -= OnChatMessage;
            enabled = false;
        }
    }

    public void Dispose()
    {
        lock (lifecycleGate)
        {
            if (disposed)
            {
                return;
            }

            if (enabled)
            {
                chatGui.ChatMessage -= OnChatMessage;
                enabled = false;
            }

            disposed = true;
        }
    }

    private void OnChatMessage(IHandleableChatMessage chatMessage)
    {
        var originalSender = chatMessage.Sender;
        var originalMessage = chatMessage.Message;

        try
        {
            var currentIndex = Volatile.Read(ref index);
            var senderChanged = false;
            var messageChanged = false;
            SeString? rewrittenSender = null;
            SeString? rewrittenMessage = null;

            if (originalSender is not null)
            {
                senderChanged = SeStringRewriter.TryRewrite(
                    originalSender,
                    currentIndex,
                    ResolveLinked,
                    out rewrittenSender);
            }

            if (originalMessage is not null)
            {
                messageChanged = SeStringRewriter.TryRewrite(
                    originalMessage,
                    currentIndex,
                    ResolveLinked,
                    out rewrittenMessage);
            }

            if (senderChanged && rewrittenSender is not null)
            {
                chatMessage.Sender = rewrittenSender;
            }

            if (messageChanged && rewrittenMessage is not null)
            {
                chatMessage.Message = rewrittenMessage;
            }

            if (Volatile.Read(ref diagnosticsEnabled))
            {
                LogDiagnostics(
                    chatMessage,
                    originalSender,
                    originalMessage,
                    currentIndex,
                    senderChanged,
                    messageChanged);
            }
        }
        catch (Exception exception)
        {
            try
            {
                chatMessage.Sender = originalSender;
                chatMessage.Message = originalMessage;
            }
            catch
            {
                // Dalamud 的可变消息 setter 通常不会抛异常；这里兜底即可。
            }

            LogErrorThrottled(exception);
        }
    }

    /// <summary>诊断：输出聊天消息的 Payload 结构；命中真实角色名或候选项时不受限流影响。</summary>
    private void LogDiagnostics(
        IHandleableChatMessage chatMessage,
        SeString? sender,
        SeString? message,
        NameResolutionIndex currentIndex,
        bool senderChanged,
        bool messageChanged)
    {
        try
        {
            var realName = Volatile.Read(ref diagnosticRealName);
            var isHit = SeStringDiagnostics.ContainsName(sender, realName) ||
                        SeStringDiagnostics.ContainsName(message, realName) ||
                        SeStringDiagnostics.ContainsCandidate(sender, currentIndex) ||
                        SeStringDiagnostics.ContainsCandidate(message, currentIndex);

            var now = Environment.TickCount64;
            if (!isHit && now < Volatile.Read(ref nextDiagnosticTick))
            {
                return;
            }

            Volatile.Write(ref nextDiagnosticTick, now + 200);

            var senderDescription = SeStringDiagnostics.Describe(sender, currentIndex, ResolveLinked);
            var messageDescription = SeStringDiagnostics.Describe(message, currentIndex, ResolveLinked);
            log.Info(
                $"[PlayerNameDIY][诊断] 频道={chatMessage.LogKind} 发送者=[{senderDescription}] " +
                $"正文=[{messageDescription}] 改写(发送者={senderChanged}, 正文={messageChanged})");

            if (message is not null)
            {
                log.Info(
                    $"[PlayerNameDIY][诊断] 正文文本=\"{message.TextValue}\" " +
                    $"原始字节={SeStringDiagnostics.ToHex(message.Encode(), 192)}");
            }
        }
        catch
        {
            // 诊断日志绝不能影响聊天回调。
        }
    }

    /// <summary>解析玩家链接后的可见名字；无法获知职业时可匿名。</summary>
    private NameReplacementDecision ResolveLinked(string name, uint worldId)
    {
        var currentIndex = Volatile.Read(ref index);

        var decision = currentIndex.ResolveExact(name, worldId);
        if (decision.ChangesVisibleText)
        {
            return decision;
        }

        if (!Volatile.Read(ref anonymizeDistant) || currentIndex.IsKnown(name, worldId))
        {
            return NameReplacementDecision.Keep;
        }

        var anonymousName = anonymousNames.GetOrCreate(name, worldId);
        return string.IsNullOrEmpty(anonymousName)
            ? NameReplacementDecision.Keep
            : NameReplacementDecision.ReplaceWith(anonymousName);
    }

    private void LogErrorThrottled(Exception exception)
    {
        try
        {
            var now = Environment.TickCount64;
            var next = Volatile.Read(ref nextErrorLogTick);
            if (now < next ||
                Interlocked.CompareExchange(
                    ref nextErrorLogTick,
                    now + ErrorLogIntervalMilliseconds,
                    next) != next)
            {
                return;
            }

            log.Error(exception, "聊天玩家名替换失败，已显示原文。");
        }
        catch
        {
            // 日志本身绝不能导致聊天回调失败。
        }
    }
}
