using System.Runtime.CompilerServices;
using Anilithic.Mvu.Diagnostics;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Anilithic.Mvu.Avalonia;

/// <summary>
/// 按宿主窗口提供共享 UI 工作预算。<see cref="UiWorkScheduler"/> 与 Avalonia 无关，
/// 这里只负责把它绑定到窗口生命周期。
/// </summary>
public static class AvaloniaUiWork
{
    private static readonly ConditionalWeakTable<TopLevel, Entry> Schedulers = new();

    /// <summary>取得（必要时创建）宿主窗口的共享调度器。</summary>
    /// <param name="top">宿主窗口。</param>
    /// <param name="sliceBudget">单次调度窗口预算；为 <see langword="null"/> 时使用默认值。</param>
    /// <returns>该窗口的共享调度器。</returns>
    public static UiWorkScheduler For(TopLevel top, TimeSpan? sliceBudget = null)
    {
        ArgumentNullException.ThrowIfNull(top);

        if (Schedulers.TryGetValue(top, out Entry? existing))
            return existing.Scheduler;

        var entry = new Entry(top, sliceBudget);
        return Schedulers.GetValue(top, _ => entry).Scheduler;
    }

    /// <summary>释放宿主窗口的调度器；窗口关闭时自动调用，也可由宿主显式调用。</summary>
    /// <param name="top">宿主窗口。</param>
    public static void Release(TopLevel top)
    {
        ArgumentNullException.ThrowIfNull(top);

        if (!Schedulers.TryGetValue(top, out Entry? entry))
            return;

        Schedulers.Remove(top);
        entry.Dispose();
    }

    private sealed class Entry : IDisposable
    {
        private readonly DispatcherAdapter _adapter;
        private readonly Window? _window;
        private readonly EventHandler _closedHandler;
        private int _disposed;

        public Entry(TopLevel owner, TimeSpan? sliceBudget)
        {
            _adapter = new DispatcherAdapter();
            Scheduler = new UiWorkScheduler(
                _adapter,
                sliceBudget,
                onError: fault => MvuAvaloniaDiagnostics.Report(
                    fault.Stage,
                    fault.Code,
                    fault.Message,
                    fault.Exception));

            // 窗口关闭即释放调度器与 Dispatcher 适配器，避免应用忘记调用 Release 时累积订阅。
            // 释放排到 Closed 处理完成之后，让页面先 Dispose / Stop Store，避免关闭时产生伪故障。
            if (owner is Window window)
            {
                _window = window;
                _closedHandler = (_, _) => Dispatcher.UIThread.Post(() => Release(window));
                window.Closed += _closedHandler;
            }
            else
            {
                _closedHandler = static (_, _) => { };
            }
        }

        public UiWorkScheduler Scheduler { get; }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            if (_window is not null)
                _window.Closed -= _closedHandler;

            Scheduler.Dispose();
            _adapter.Dispose();
        }
    }
}
