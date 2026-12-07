using Anilithic.Mvu.Diagnostics;

namespace Anilithic.Mvu.Avalonia;

/// <summary>
/// Avalonia 适配层的全局诊断入口。绑定、列表与视图在未配置 <see cref="ErrorBoundary"/> 时把故障送到这里。
/// </summary>
/// <remarks>应用通常在启动时设置一次处理器，把故障写入自己的日志管道。</remarks>
public static class MvuAvaloniaDiagnostics
{
    private static Action<RuntimeFault>? _handler;
    private static long _sequence;

    /// <summary>故障处理器；为 <see langword="null"/> 时故障被丢弃。</summary>
    public static Action<RuntimeFault>? FaultHandler
    {
        get => Volatile.Read(ref _handler);
        set => Volatile.Write(ref _handler, value);
    }

    /// <summary>上报一条故障。应用可复用该方法把自定义适配层的失败送入同一诊断管道。</summary>
    /// <param name="stage">所属阶段。</param>
    /// <param name="code">稳定错误码。</param>
    /// <param name="message">短消息。</param>
    /// <param name="exception">原始异常；可为 <see langword="null"/>。</param>
    public static void Report(FaultStage stage, string code, string message, Exception? exception = null)
    {
        var fault = new RuntimeFault(
            Interlocked.Increment(ref _sequence),
            DateTimeOffset.UtcNow,
            stage,
            code,
            message,
            exception);

        Action<RuntimeFault>? handler = Volatile.Read(ref _handler);
        if (handler is null)
            return;

        try
        {
            handler(fault);
        }
        catch (Exception)
        {
            // 诊断处理器失败时保持静默，避免在界面线程形成异常循环。
        }
    }
}
