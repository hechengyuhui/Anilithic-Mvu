using System.Diagnostics;
using Anilithic.Mvu.Diagnostics;
using Anilithic.Mvu.Runtime;

namespace Anilithic.Mvu;

/// <summary>
/// 共享 UI 工作调度器：把短时工作切成预算内的片段，在同一个执行上下文上轮转执行。
/// </summary>
/// <remarks>
/// 相同宿主（例如同一个 TopLevel）的 Store Drain、列表 Apply 与恢复提交共用一个实例即可共享预算。
/// 工作项返回 <see langword="true"/> 表示已完成，返回 <see langword="false"/> 表示本次预算已用完、
/// 需要排到队尾在下一个调度窗口继续。
/// </remarks>
public sealed class UiWorkScheduler : IDisposable
{
    /// <summary>默认单次调度窗口预算。</summary>
    public static readonly TimeSpan DefaultSliceBudget = TimeSpan.FromMilliseconds(4);

    private readonly IExecutionContext _context;
    private readonly object _gate = new();
    private readonly Queue<Func<bool>> _work = new();
    private readonly FaultReporter _faults;
    private readonly int _maxWorkItemsPerSlice;
    private int _scheduled;
    private int _disposed;
    private int _peakPending;
    private long _completed;
    private long _faultCount;

    /// <summary>创建调度器。</summary>
    /// <param name="executionContext">工作执行所在的上下文。</param>
    /// <param name="sliceBudget">单个调度窗口的时间预算；为 <see langword="null"/> 时使用 <see cref="DefaultSliceBudget"/>。</param>
    /// <param name="maxWorkItemsPerSlice">单个调度窗口最多执行的工作项数量。</param>
    /// <param name="onError">诊断回调；可为 <see langword="null"/>。</param>
    public UiWorkScheduler(
        IExecutionContext executionContext,
        TimeSpan? sliceBudget = null,
        int maxWorkItemsPerSlice = 32,
        Action<RuntimeFault>? onError = null)
    {
        ArgumentNullException.ThrowIfNull(executionContext);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxWorkItemsPerSlice);

        _context = executionContext;
        _maxWorkItemsPerSlice = maxWorkItemsPerSlice;
        SliceBudget = sliceBudget ?? DefaultSliceBudget;
        if (SliceBudget <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(sliceBudget), "调度预算必须大于零。");

        _faults = new FaultReporter(executionContext, onError, 128);
    }

    /// <summary>单次调度窗口的时间预算。</summary>
    public TimeSpan SliceBudget { get; }

    /// <summary>尚未完成的工作项数量。</summary>
    public int PendingWorkItems
    {
        get
        {
            lock (_gate)
            {
                return _work.Count;
            }
        }
    }

    /// <summary>已完成的工作项数量。</summary>
    public long CompletedWorkItems => Interlocked.Read(ref _completed);

    /// <summary>工作项或调度失败次数。</summary>
    public long FaultCount => Interlocked.Read(ref _faultCount);

    /// <summary>调度器释放时触发。使用该调度器的 Store 应停止接受新工作。</summary>
    public event Action? Disposed;

    /// <summary>自上次清空以来队列中出现过的最大待处理工作项数量。</summary>
    public int PeakPendingWorkItems
    {
        get
        {
            lock (_gate)
            {
                return _peakPending;
            }
        }
    }

    /// <summary>排队一个工作项。</summary>
    /// <param name="work">返回是否已完成的工作项。</param>
    /// <returns>已接纳返回 <see langword="true"/>；调度器已释放或无法排队时返回 <see langword="false"/>。</returns>
    public bool Post(Func<bool> work)
    {
        ArgumentNullException.ThrowIfNull(work);

        lock (_gate)
        {
            if (_disposed != 0)
                return false;

            _work.Enqueue(work);
            if (_work.Count > _peakPending)
                _peakPending = _work.Count;
        }

        return Schedule();
    }

    /// <summary>丢弃尚未执行的工作项并关闭调度器。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        lock (_gate)
        {
            _work.Clear();
            _work.TrimExcess();
            _peakPending = 0;
        }

        _faults.Close();

        try
        {
            Disposed?.Invoke();
        }
        catch (Exception)
        {
            // 释放通知的订阅者失败不改变调度器状态。
        }
    }

    private bool Schedule()
    {
        if (Interlocked.Exchange(ref _scheduled, 1) != 0)
            return true;

        if (_context.TryPost(Run))
            return true;

        Interlocked.Exchange(ref _scheduled, 0);
        Report("UiWorkSchedulerPostFailed", "无法向执行上下文提交 UI 工作。", null);
        return false;
    }

    private void Run()
    {
        Interlocked.Exchange(ref _scheduled, 0);
        if (Volatile.Read(ref _disposed) != 0)
            return;

        long started = Stopwatch.GetTimestamp();
        int items = 0;

        while (items < _maxWorkItemsPerSlice && Stopwatch.GetElapsedTime(started) < SliceBudget)
        {
            Func<bool>? work;
            lock (_gate)
            {
                if (_work.Count == 0)
                    break;

                work = _work.Dequeue();
            }

            bool complete;
            try
            {
                complete = work();
            }
            catch (Exception ex)
            {
                Report("UiWorkFailed", "UI 工作项抛出异常，已丢弃。", ex);
                complete = true;
            }

            items++;
            if (complete)
            {
                Interlocked.Increment(ref _completed);
                continue;
            }

            lock (_gate)
            {
                if (_disposed == 0)
                    _work.Enqueue(work);
            }
        }

        bool more;
        lock (_gate)
        {
            more = _work.Count > 0;

            // 突发结束后释放队列容量，避免长期保留大数组。
            if (!more)
            {
                _work.TrimExcess();
                _peakPending = 0;
            }
        }

        if (more && Volatile.Read(ref _disposed) == 0)
            Schedule();
    }

    private void Report(string code, string message, Exception? error)
    {
        Interlocked.Increment(ref _faultCount);
        _faults.Report(FaultStage.Recovery, code, message, error);
    }
}
