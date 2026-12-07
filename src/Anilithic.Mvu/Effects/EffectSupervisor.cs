namespace Anilithic.Mvu;

/// <summary>
/// 应用级任务额度。多个 Store 共享一个实例，统一约束物理任务数量，包括已请求取消但尚未退出的任务。
/// </summary>
/// <remarks>
/// <see cref="CapacityAvailable"/> 在线程池线程触发，订阅者应把后续工作排队到自己的执行上下文。
/// </remarks>
public sealed class EffectSupervisor : IDisposable
{
    /// <summary>默认应用级活动任务额度。</summary>
    public const int DefaultMaxActiveEffects = 12;

    private readonly object _gate = new();
    private readonly int _maxActiveEffects;
    private int _active;
    private int _cancelledNotExited;
    private int _closed;

    /// <summary>创建应用级任务额度。</summary>
    /// <param name="maxActiveEffects">活动物理任务上限，必须大于零。</param>
    public EffectSupervisor(int maxActiveEffects = DefaultMaxActiveEffects)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxActiveEffects);
        _maxActiveEffects = maxActiveEffects;
    }

    /// <summary>额度放开（有活动任务退出）时触发。</summary>
    public event Action? CapacityAvailable;

    /// <summary>活动物理任务上限。</summary>
    public int MaxActiveEffects => _maxActiveEffects;

    /// <summary>当前活动物理任务数量。</summary>
    public int ActiveEffects
    {
        get { lock (_gate) { return _active; } }
    }

    /// <summary>已请求取消但尚未退出的任务数量。</summary>
    public int CancelledNotExited
    {
        get { lock (_gate) { return _cancelledNotExited; } }
    }

    /// <summary>尝试取得一个活动名额。</summary>
    /// <returns>取得名额返回 <see langword="true"/>。</returns>
    internal bool TryAcquire()
    {
        lock (_gate)
        {
            if (_closed != 0 || _active >= _maxActiveEffects)
                return false;

            _active++;
            return true;
        }
    }

    /// <summary>归还一个活动名额。</summary>
    internal void Release()
    {
        bool notify;
        lock (_gate)
        {
            if (_active > 0)
                _active--;

            notify = _closed == 0 && _active < _maxActiveEffects;
        }

        if (!notify)
            return;

        try
        {
            CapacityAvailable?.Invoke();
        }
        catch (Exception)
        {
            // 额度订阅者失败不影响任务计数；订阅者应把工作排队到自己的执行上下文。
        }
    }

    /// <summary>记录一次取消请求，任务在实际退出前继续占用额度。</summary>
    internal void NoteCancelRequested()
    {
        lock (_gate)
        {
            _cancelledNotExited++;
        }
    }

    /// <summary>记录被取消的任务已实际退出。</summary>
    internal void NoteCancelledTaskExited()
    {
        lock (_gate)
        {
            if (_cancelledNotExited > 0)
                _cancelledNotExited--;
        }
    }

    /// <summary>关闭额度，不再接纳新任务。已在运行的任务继续归还名额。</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _closed = 1;
        }
    }
}
