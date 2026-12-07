namespace Anilithic.Mvu;

/// <summary>
/// 编辑绑定的本地最新值缓冲：队列满时保留一个未接纳的最新值，容量恢复后重新提交一次。
/// </summary>
/// <remarks>
/// 所有调用都应发生在 Store 的执行上下文中。容量恢复通知由 <see cref="Store{TModel,TMsg}.SubscribeCapacityAvailable"/> 驱动。
/// </remarks>
/// <typeparam name="TModel">不可变业务状态类型。</typeparam>
/// <typeparam name="TMsg">封闭消息类型。</typeparam>
public sealed class BufferedLatest<TModel, TMsg> : IDisposable
    where TModel : class
{
    private readonly Store<TModel, TMsg> _store;
    private readonly string _key;
    private readonly Action<DispatchResult>? _onAdmissionChanged;
    private readonly IDisposable _capacity;
    private TMsg _pending = default!;
    private bool _hasPending;
    private bool _disposed;
    private DispatchResult? _lastResult;

    /// <summary>创建缓冲。</summary>
    /// <param name="store">目标 Store。</param>
    /// <param name="key">合并 key，同 key 的相邻绝对值消息会被替换。</param>
    /// <param name="onAdmissionChanged">接纳状态发生变化时的回调；可为 <see langword="null"/>。</param>
    public BufferedLatest(
        Store<TModel, TMsg> store,
        string key,
        Action<DispatchResult>? onAdmissionChanged = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrEmpty(key);

        _store = store;
        _key = key;
        _onAdmissionChanged = onAdmissionChanged;
        _capacity = store.SubscribeCapacityAvailable(() => _ = Flush());
    }

    /// <summary>是否存在尚未被接纳的最新值。</summary>
    public bool HasPending => _hasPending;

    /// <summary>最近一次接纳结果。</summary>
    public DispatchResult? LastResult => _lastResult;

    /// <summary>记录最新值并立即尝试提交。</summary>
    /// <param name="message">最新载荷。</param>
    public void Set(TMsg message)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        _pending = message;
        _hasPending = true;
        Flush();
    }

    /// <summary>尝试提交尚未接纳的最新值。</summary>
    /// <returns>没有待提交值或已接纳返回 <see langword="true"/>。</returns>
    public bool Flush()
    {
        if (_disposed || !_hasPending)
            return true;

        DispatchResult result = _store.TryDispatchLatest(_key, _pending);
        if (result is DispatchResult.Accepted or DispatchResult.Coalesced)
        {
            _pending = default!;
            _hasPending = false;
        }

        if (_lastResult != result)
        {
            _lastResult = result;
            _onAdmissionChanged?.Invoke(result);
        }

        return !_hasPending;
    }

    /// <summary>丢弃尚未接纳的值并释放容量订阅。</summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _capacity.Dispose();
        _pending = default!;
        _hasPending = false;
    }
}
