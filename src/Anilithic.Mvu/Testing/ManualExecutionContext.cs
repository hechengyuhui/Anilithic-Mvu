namespace Anilithic.Mvu.Testing;

/// <summary>
/// 单线程测试执行上下文：把 <see cref="TryPost"/> 的工作排队，由测试显式运行。
/// 供状态机与绑定逻辑的确定性检查使用，不参与生产界面。
/// </summary>
public sealed class ManualExecutionContext : IExecutionContext
{
    private readonly Queue<Action> _queue = new();
    private readonly object _gate = new();
    private readonly int _ownerThreadId = Environment.CurrentManagedThreadId;
    private bool _unavailable;

    /// <inheritdoc />
    public event Action? Unavailable;

    /// <summary>为 <see langword="true"/> 时拒绝 <see cref="TryPost"/>，用于模拟宿主停止。</summary>
    public bool RejectPosts { get; set; }

    /// <summary>是否已触发不可用通知。</summary>
    public bool IsUnavailable
    {
        get
        {
            lock (_gate)
            {
                return _unavailable;
            }
        }
    }

    /// <summary>排队中尚未执行的工作数量。</summary>
    public int PendingCount
    {
        get
        {
            lock (_gate)
            {
                return _queue.Count;
            }
        }
    }

    /// <inheritdoc />
    public bool CheckAccess() => Environment.CurrentManagedThreadId == _ownerThreadId;

    /// <inheritdoc />
    public bool TryPost(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (RejectPosts)
            return false;

        lock (_gate)
        {
            if (_unavailable)
                return false;

            _queue.Enqueue(action);
        }

        return true;
    }

    /// <summary>触发不可用通知；之后 <see cref="TryPost"/> 返回 <see langword="false"/>。</summary>
    public void RaiseUnavailable()
    {
        lock (_gate)
        {
            if (_unavailable)
                return;

            _unavailable = true;
        }

        Unavailable?.Invoke();
    }

    /// <summary>同步执行排队的工作，直到队列为空或达到数量上限。</summary>
    /// <param name="maxActions">最多执行的工作数量。</param>
    /// <returns>实际执行的工作数量。</returns>
    public int RunPending(int maxActions = 1_000_000)
    {
        int executed = 0;
        while (executed < maxActions)
        {
            Action action;
            lock (_gate)
            {
                if (_queue.Count == 0)
                    break;

                action = _queue.Dequeue();
            }

            action();
            executed++;
        }

        return executed;
    }

    /// <summary>执行排队的工作直到队列为空。</summary>
    /// <returns>实际执行的工作数量。</returns>
    public int RunUntilIdle() => RunPending();
}
