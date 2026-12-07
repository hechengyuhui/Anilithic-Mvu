namespace Anilithic.Mvu;

/// <summary>
/// 绑定作用域：按登记的逆序释放属性绑定、事件处理器与视图拥有的异步资源。
/// </summary>
/// <remarks>
/// 释放幂等。释放时聚合异常：配置了错误回调时逐条上报且不抛出；未配置时抛出
/// <see cref="AggregateException"/>，保持后续资源继续清理。
/// </remarks>
public sealed class BindingScope : IDisposable
{
    private readonly Action<Exception>? _onError;
    private readonly object _gate = new();
    private List<IDisposable>? _owned = [];
    private int _disposed;

    /// <summary>创建作用域。</summary>
    /// <param name="onError">释放异常回调；为 <see langword="null"/> 时聚合后抛出。</param>
    public BindingScope(Action<Exception>? onError = null)
    {
        _onError = onError;
    }

    /// <summary>是否已释放。</summary>
    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    /// <summary>当前登记的资源数量。</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _owned?.Count ?? 0;
            }
        }
    }

    /// <summary>登记资源；作用域已释放时立即释放该资源。</summary>
    /// <typeparam name="T">资源类型。</typeparam>
    /// <param name="resource">资源。</param>
    /// <returns>原资源，便于链式调用。</returns>
    public T Add<T>(T resource)
        where T : IDisposable
    {
        ArgumentNullException.ThrowIfNull(resource);

        lock (_gate)
        {
            if (_owned is not null)
            {
                _owned.Add(resource);
                return resource;
            }
        }

        resource.Dispose();
        return resource;
    }

    /// <summary>登记一个释放动作。</summary>
    /// <param name="dispose">释放动作。</param>
    /// <returns>本次登记的可释放句柄。</returns>
    public IDisposable Add(Action dispose)
    {
        ArgumentNullException.ThrowIfNull(dispose);
        return Add(new ActionDisposable(dispose));
    }

    /// <summary>创建子作用域；父作用域释放时子作用域先于更早登记的资源释放。</summary>
    /// <returns>新的子作用域。</returns>
    public BindingScope CreateChild()
    {
        var child = new BindingScope(_onError);
        Add(child);
        return child;
    }

    /// <summary>释放全部登记资源。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        List<IDisposable>? owned;
        lock (_gate)
        {
            owned = _owned;
            _owned = null;
        }

        if (owned is null || owned.Count == 0)
            return;

        List<Exception>? errors = null;
        for (int i = owned.Count - 1; i >= 0; i--)
        {
            try
            {
                owned[i].Dispose();
            }
            catch (Exception ex)
            {
                (errors ??= []).Add(ex);
            }
        }

        owned.Clear();

        if (errors is null)
            return;

        if (_onError is not null)
        {
            foreach (Exception error in errors)
            {
                try
                {
                    _onError(error);
                }
                catch (Exception)
                {
                    // 错误回调自身失败时保持静默，避免释放过程递归失败。
                }
            }

            return;
        }

        throw new AggregateException("绑定作用域释放时发生异常。", errors);
    }
}
