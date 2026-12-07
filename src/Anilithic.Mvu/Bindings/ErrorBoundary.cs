using Anilithic.Mvu.Diagnostics;

namespace Anilithic.Mvu;

/// <summary>
/// 局部界面错误边界：隔离单个绑定、列表或内容区域的失败，并按代次限额执行自动恢复。
/// </summary>
/// <remarks>
/// 同一代次最多自动恢复一次；恢复动作与失败回调分开排队，避免在集合通知栈内递归重建。
/// 恢复再次失败后进入 <see cref="ErrorBoundaryState.Failed"/>，只有
/// <see cref="TryRequestRecovery"/>（用户重试或所属数据版本变化）才启动新代次。
/// </remarks>
public sealed class ErrorBoundary : IDisposable
{
    private readonly IExecutionContext _context;
    private readonly Action<RuntimeFault>? _onFault;
    private readonly object _gate = new();
    private ErrorBoundaryState _state = ErrorBoundaryState.Healthy;
    private Action<long>? _recovery;
    private long _generation;
    private bool _autoRecovered;
    private int _recoveryPosted;
    private int _recoveryCount;
    private long _faultSequence;
    private RuntimeFault? _lastFault;

    /// <summary>创建错误边界。</summary>
    /// <param name="pageId">页面标识。</param>
    /// <param name="areaName">区域名。</param>
    /// <param name="executionContext">恢复动作的执行上下文。</param>
    /// <param name="onFault">诊断回调；可为 <see langword="null"/>。</param>
    public ErrorBoundary(
        string pageId,
        string areaName,
        IExecutionContext executionContext,
        Action<RuntimeFault>? onFault = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(pageId);
        ArgumentException.ThrowIfNullOrEmpty(areaName);
        ArgumentNullException.ThrowIfNull(executionContext);

        PageId = pageId;
        AreaName = areaName;
        _context = executionContext;
        _onFault = onFault;
    }

    /// <summary>页面标识。</summary>
    public string PageId { get; }

    /// <summary>区域名。</summary>
    public string AreaName { get; }

    /// <summary>当前状态。</summary>
    public ErrorBoundaryState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    /// <summary>当前代次。</summary>
    public long Generation
    {
        get
        {
            lock (_gate)
            {
                return _generation;
            }
        }
    }

    /// <summary>已完成的恢复次数。</summary>
    public int RecoveryCount
    {
        get
        {
            lock (_gate)
            {
                return _recoveryCount;
            }
        }
    }

    /// <summary>最近一次故障。</summary>
    public RuntimeFault? LastFault => Volatile.Read(ref _lastFault);

    /// <summary>状态变化通知。</summary>
    public event Action<ErrorBoundaryState>? StateChanged;

    /// <summary>报告一次失败，并按代次限额排队恢复。</summary>
    /// <param name="error">原始异常，保留用于诊断。</param>
    /// <param name="recovery">重建该区域的委托；为 <see langword="null"/> 时只呈现失败状态。</param>
    public void Report(Exception error, Action<long>? recovery = null)
    {
        ArgumentNullException.ThrowIfNull(error);

        RuntimeFault? fault = null;
        ErrorBoundaryState? notify = null;
        bool queueRecovery = false;
        long generation = 0;

        lock (_gate)
        {
            if (_state == ErrorBoundaryState.Closed)
                return;

            if (recovery is not null)
                _recovery = recovery;

            fault = RecordFaultLocked(error);

            if (_state is not (ErrorBoundaryState.Failed or ErrorBoundaryState.RecoveryQueued or ErrorBoundaryState.Recovering))
            {
                if (_autoRecovered || _recovery is null)
                {
                    _state = ErrorBoundaryState.Failed;
                    notify = ErrorBoundaryState.Failed;
                }
                else
                {
                    _autoRecovered = true;
                    _state = ErrorBoundaryState.RecoveryQueued;
                    notify = ErrorBoundaryState.RecoveryQueued;
                    generation = _generation;
                    queueRecovery = true;
                }
            }
        }

        // 诊断回调在锁外执行：应用日志处理器可以安全地再次进入边界或停止页面。
        if (fault is not null)
            InvokeFault(fault);

        RaiseStateChanged(notify);
        if (queueRecovery)
            QueueRecovery(generation);
    }

    /// <summary>用户重试或所属数据版本变化，启动新代次的恢复。</summary>
    /// <param name="recovery">重建该区域的委托；为 <see langword="null"/> 时沿用已登记的委托。</param>
    /// <returns>已排队返回 <see langword="true"/>。</returns>
    public bool TryRequestRecovery(Action<long>? recovery = null)
    {
        long generation;
        lock (_gate)
        {
            if (_state == ErrorBoundaryState.Closed)
                return false;

            if (recovery is not null)
                _recovery = recovery;

            if (_recovery is null)
                return false;

            _autoRecovered = false;
            _state = ErrorBoundaryState.RecoveryQueued;
            generation = _generation;
        }

        RaiseStateChanged(ErrorBoundaryState.RecoveryQueued);
        QueueRecovery(generation);
        return true;
    }

    /// <summary>页面关闭：不再接受失败与恢复。</summary>
    public void Close()
    {
        bool changed;
        lock (_gate)
        {
            changed = _state != ErrorBoundaryState.Closed;
            _state = ErrorBoundaryState.Closed;
            _recovery = null;
        }

        if (changed)
            RaiseStateChanged(ErrorBoundaryState.Closed);
    }

    /// <inheritdoc />
    public void Dispose() => Close();

    private void QueueRecovery(long generation)
    {
        if (Interlocked.Exchange(ref _recoveryPosted, 1) != 0)
            return;

        if (_context.TryPost(ExecuteRecovery))
            return;

        Interlocked.Exchange(ref _recoveryPosted, 0);
        lock (_gate)
        {
            _state = ErrorBoundaryState.Failed;
        }

        RaiseStateChanged(ErrorBoundaryState.Failed);
    }

    private void ExecuteRecovery()
    {
        Interlocked.Exchange(ref _recoveryPosted, 0);

        Action<long>? recovery;
        long generation;
        lock (_gate)
        {
            if (_state != ErrorBoundaryState.RecoveryQueued)
                return;

            recovery = _recovery;
            generation = _generation;
            _state = ErrorBoundaryState.Recovering;
        }

        RaiseStateChanged(ErrorBoundaryState.Recovering);

        bool success = false;
        try
        {
            recovery?.Invoke(generation);
            success = true;
        }
        catch (Exception ex)
        {
            RecordFault(FaultStage.Recovery, "RecoveryFailed", "局部恢复抛出异常。", ex);
        }

        ErrorBoundaryState next;
        lock (_gate)
        {
            if (_state == ErrorBoundaryState.Closed)
                return;

            if (success)
            {
                // 代次推进用于让回调识别最新一代，但本失败代次的自动恢复额度保持用尽：
                // 只有用户重试或数据版本变化（TryRequestRecovery）才重新开启自动恢复。
                _generation++;
                _recoveryCount++;
                _state = ErrorBoundaryState.Healthy;
            }
            else
            {
                _state = ErrorBoundaryState.Failed;
            }

            next = _state;
        }

        RaiseStateChanged(next);
    }

    private RuntimeFault RecordFaultLocked(Exception error)
    {
        var fault = new RuntimeFault(
            Interlocked.Increment(ref _faultSequence),
            DateTimeOffset.UtcNow,
            FaultStage.Binding,
            "BoundaryFailed",
            $"区域 {AreaName} 发生失败。",
            error);

        Volatile.Write(ref _lastFault, fault);
        return fault;
    }

    private void RecordFault(FaultStage stage, string code, string message, Exception error)
    {
        var fault = new RuntimeFault(
            Interlocked.Increment(ref _faultSequence),
            DateTimeOffset.UtcNow,
            stage,
            code,
            message,
            error);

        Volatile.Write(ref _lastFault, fault);
        InvokeFault(fault);
    }

    private void InvokeFault(RuntimeFault fault)
    {
        try
        {
            _onFault?.Invoke(fault);
        }
        catch (Exception)
        {
            // 诊断回调失败不改变边界状态。
        }
    }

    private void RaiseStateChanged(ErrorBoundaryState? state)
    {
        if (state is not { } value)
            return;

        try
        {
            StateChanged?.Invoke(value);
        }
        catch (Exception)
        {
            // 状态订阅者失败不影响边界状态机。
        }
    }
}
