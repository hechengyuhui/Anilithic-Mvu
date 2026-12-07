namespace Anilithic.Mvu;

/// <summary>用 <see cref="Action"/> 表示的可释放动作。</summary>
public sealed class ActionDisposable : IDisposable
{
    private Action? _action;

    /// <summary>创建可释放动作。</summary>
    /// <param name="action">释放时执行一次的动作。</param>
    public ActionDisposable(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        _action = action;
    }

    /// <summary>创建可释放动作。</summary>
    /// <param name="action">释放时执行一次的动作。</param>
    /// <returns>新的可释放句柄。</returns>
    public static ActionDisposable Create(Action action) => new(action);

    /// <inheritdoc />
    public void Dispose() => Interlocked.Exchange(ref _action, null)?.Invoke();
}
