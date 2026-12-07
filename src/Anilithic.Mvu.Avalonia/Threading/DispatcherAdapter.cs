using Anilithic.Mvu.Diagnostics;
using Avalonia.Threading;

namespace Anilithic.Mvu.Avalonia;

/// <summary>
/// 把 Store 的执行上下文连接到 Avalonia <see cref="Dispatcher"/>。
/// </summary>
/// <remarks>
/// 默认使用 <see cref="DispatcherPriority.Background"/>，让原生输入与渲染先获得机会。
/// </remarks>
public sealed class DispatcherAdapter : IExecutionContext, IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherPriority _priority;
    private int _stopped;

    /// <summary>使用 UI 线程 Dispatcher 创建适配器。</summary>
    public DispatcherAdapter()
        : this(Dispatcher.UIThread)
    {
    }

    /// <summary>使用指定 Dispatcher 创建适配器。</summary>
    /// <param name="dispatcher">目标 Dispatcher。</param>
    /// <param name="priority">排队优先级；为 <see langword="null"/> 时使用 <see cref="DispatcherPriority.Background"/>。</param>
    public DispatcherAdapter(Dispatcher dispatcher, DispatcherPriority? priority = null)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);

        _dispatcher = dispatcher;
        _priority = priority ?? DispatcherPriority.Background;
        _dispatcher.ShutdownStarted += OnShutdown;
    }

    /// <inheritdoc />
    public event Action? Unavailable;

    /// <summary>执行上下文是否已停止。</summary>
    public bool IsStopped => Volatile.Read(ref _stopped) != 0;

    /// <inheritdoc />
    public bool CheckAccess() => _dispatcher.CheckAccess();

    /// <inheritdoc />
    public bool TryPost(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (Volatile.Read(ref _stopped) != 0)
            return false;

        try
        {
            _dispatcher.Post(action, _priority);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            Interlocked.Exchange(ref _stopped, 1);
            return false;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _dispatcher.ShutdownStarted -= OnShutdown;
        Interlocked.Exchange(ref _stopped, 1);
    }

    private void OnShutdown(object? sender, EventArgs e)
    {
        Interlocked.Exchange(ref _stopped, 1);

        try
        {
            Unavailable?.Invoke();
        }
        catch (Exception ex)
        {
            MvuAvaloniaDiagnostics.Report(
                FaultStage.Dispatch,
                "UnavailableHandlerFailed",
                "上下文失效订阅者抛出异常。",
                ex);
        }
    }
}
