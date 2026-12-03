using System.Runtime.InteropServices;
using System.Text;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using InteropGenerator.Runtime;
using PlayerNameDIY.Core;

namespace PlayerNameDIY.GlobalNames;

/// <summary>
/// 在原生文本节点的最终显示入口做无上下文的玩家名替换。
/// 绝不持有或缓存任何原生 UI 指针。
/// </summary>
public sealed unsafe class NativeTextHook : IDisposable
{
    private static readonly TimeSpan WarningInterval = TimeSpan.FromSeconds(30);

    [ThreadStatic]
    private static int rewriteSuppressionDepth;

    private readonly Hook<SetTextDelegate> hook;
    private readonly IPluginLog log;

    private NameResolutionIndex index;
    private long nextWarningTimestamp;
    private long nextDiagnosticTick;
    private string lastDiagnosticText = string.Empty;
    private byte[] diagnosticRealNameBytes = [];
    private bool diagnosticsEnabled;
    private bool disposing;
    private bool disposed;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void SetTextDelegate(AtkTextNode* node, CStringPointer text);

    /// <summary>创建处于禁用状态的 Hook，等所有托管快照就绪后再调用 <see cref="Enable"/>。</summary>
    public NativeTextHook(
        IGameInteropProvider gameInteropProvider,
        NameResolutionIndex index,
        IPluginLog log)
    {
        ArgumentNullException.ThrowIfNull(gameInteropProvider);
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(log);

        this.index = index;
        this.log = log;

        var address = (nint)AtkTextNode.MemberFunctionPointers.SetText;
        if (address == 0)
        {
            throw new InvalidOperationException("AtkTextNode.SetText 不可用。");
        }

        hook = gameInteropProvider.HookFromAddress<SetTextDelegate>(address, SetTextDetour);
    }

    public bool IsEnabled => !disposed && hook.IsEnabled;

    public void Enable()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!hook.IsEnabled)
        {
            hook.Enable();
        }
    }

    public void Disable()
    {
        if (!disposed && hook.IsEnabled)
        {
            hook.Disable();
        }
    }

    /// <summary>原子地发布一份新的不可变替换快照。</summary>
    public void UpdateIndex(NameResolutionIndex newIndex)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(newIndex);
        Volatile.Write(ref index, newIndex);
    }

    /// <summary>开关诊断日志（输出含有真实角色名或候选项名字的文本节点）。</summary>
    public void UpdateDiagnostics(bool enabled, string? realCharacterName)
    {
        Volatile.Write(ref diagnosticsEnabled, enabled);
        diagnosticRealNameBytes = string.IsNullOrEmpty(realCharacterName)
            ? []
            : Encoding.UTF8.GetBytes(realCharacterName);
    }

    public void Dispose()
    {
        if (disposed || disposing)
        {
            return;
        }

        disposing = true;
        Exception? disableException = null;
        Exception? disposeException = null;
        try
        {
            try
            {
                if (hook.IsEnabled)
                {
                    hook.Disable();
                }
            }
            catch (Exception exception)
            {
                disableException = exception;
            }

            try
            {
                // 绝不能把活动的原生 detour 留到插件卸载之后。
                hook.Dispose();
                disposed = true;
            }
            catch (Exception exception)
            {
                disposeException = exception;
            }

            if (disposeException is not null)
            {
                throw disableException is null
                    ? disposeException
                    : new AggregateException(
                        "无法禁用或释放原生文本 Hook。",
                        disableException,
                        disposeException);
            }

            if (disableException is not null)
            {
                Warn(disableException);
            }
        }
        finally
        {
            disposing = false;
        }
    }

    /// <summary>写入本插件自己的显示文本，避免再次经过本 Hook。</summary>
    internal static void SetTextWithoutRewrite(AtkTextNode* node, string text)
    {
        if (node == null)
        {
            return;
        }

        rewriteSuppressionDepth++;
        try
        {
            node->SetText(text ?? string.Empty);
            node->OriginalTextPointer = node->NodeText.StringPtr;
        }
        finally
        {
            rewriteSuppressionDepth--;
        }
    }

    /// <summary>写入已编码的 SeString，不改变控制 Payload，也不再次应用索引。</summary>
    internal static void SetTextWithoutRewrite(
        AtkTextNode* node,
        ReadOnlySpan<byte> encoded)
    {
        if (node == null ||
            !NativeTextBuffer.TryCreateNullTerminatedBuffer(
                encoded,
                out var nullTerminated))
        {
            return;
        }

        fixed (byte* text = nullTerminated)
        {
            rewriteSuppressionDepth++;
            try
            {
                node->SetText(text);
                node->OriginalTextPointer = node->NodeText.StringPtr;
            }
            finally
            {
                rewriteSuppressionDepth--;
            }
        }
    }

    private void SetTextDetour(AtkTextNode* node, CStringPointer text)
    {
        var originalInvoked = false;

        // 绝不让托管异常穿过原生调用边界。
        try
        {
            if (node == null || !text.HasValue || rewriteSuppressionDepth > 0)
            {
                originalInvoked = true;
                hook.Original(node, text);
                return;
            }

            var source = text.AsSpan();
            var snapshot = Volatile.Read(ref index);

            // 诊断必须在候选项快速筛选之前：名字可能因为不在候选项里而未被替换。
            if (Volatile.Read(ref diagnosticsEnabled) && IsDiagnosticTarget(source))
            {
                LogDiagnostics(source, snapshot);
            }

            if (source.Length > NativeTextBuffer.MaximumEncodedByteCount ||
                source.IsEmpty ||
                !snapshot.ContainsAnyCandidate(source))
            {
                originalInvoked = true;
                hook.Original(node, text);
                return;
            }

            if (!SeStringRewriter.TryRewrite(source, snapshot, out var rewritten) ||
                !NativeTextBuffer.TryCreateNullTerminatedBuffer(
                    rewritten,
                    out var nullTerminated))
            {
                originalInvoked = true;
                hook.Original(node, text);
                return;
            }

            fixed (byte* rewrittenPointer = nullTerminated)
            {
                try
                {
                    originalInvoked = true;
                    hook.Original(node, rewrittenPointer);
                }
                finally
                {
                    // SetText 可能保留调用方指针用于后续文本排版，先把它指回节点自身的缓冲区。
                    node->OriginalTextPointer = node->NodeText.StringPtr;
                }
            }
        }
        catch (Exception exception)
        {
            Warn(exception);
            if (!originalInvoked)
            {
                originalInvoked = true;
                TryCallOriginal(node, text);
            }
        }
    }

    /// <summary>该文本节点是否含有真实角色名（用于诊断，不受候选项列表限制）。</summary>
    private bool IsDiagnosticTarget(ReadOnlySpan<byte> source)
    {
        var realNameBytes = diagnosticRealNameBytes;
        return realNameBytes.Length > 0 && source.IndexOf(realNameBytes) >= 0;
    }

    /// <summary>诊断：把含有真实角色名的原生文本节点结构写进日志。</summary>
    private void LogDiagnostics(ReadOnlySpan<byte> source, NameResolutionIndex snapshot)
    {
        try
        {
            var now = Environment.TickCount64;
            if (now < Volatile.Read(ref nextDiagnosticTick))
            {
                return;
            }

            var description = SeStringDiagnostics.Describe(source, snapshot, null);
            if (description == lastDiagnosticText)
            {
                return;
            }

            Volatile.Write(ref nextDiagnosticTick, now + 500);
            lastDiagnosticText = description;
            log.Info(
                $"[PlayerNameDIY][诊断/原生] {description} " +
                $"字节={SeStringDiagnostics.ToHex(source, 192)}");
        }
        catch
        {
            // 诊断日志绝不能影响原生 detour。
        }
    }

    private void TryCallOriginal(AtkTextNode* node, CStringPointer text)
    {
        try
        {
            hook.Original(node, text);
        }
        catch (Exception exception)
        {
            Warn(exception);
        }
    }

    private void Warn(Exception exception)
    {
        try
        {
            var now = Environment.TickCount64;
            var next = Volatile.Read(ref nextWarningTimestamp);
            if (now < next ||
                Interlocked.CompareExchange(
                    ref nextWarningTimestamp,
                    now + (long)WarningInterval.TotalMilliseconds,
                    next) != next)
            {
                return;
            }

            log.Warning(
                exception,
                "原生玩家名文本替换失败，已保留原文。");
        }
        catch
        {
            // 日志本身绝不能导致原生 detour 失败。
        }
    }
}
