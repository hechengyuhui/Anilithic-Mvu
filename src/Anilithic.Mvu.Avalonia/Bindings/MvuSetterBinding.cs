namespace Anilithic.Mvu.Avalonia;

/// <summary>
/// 通过 CLR setter 写入控件属性的强类型绑定。
/// </summary>
/// <typeparam name="TControl">控件类型。</typeparam>
/// <typeparam name="TModel">不可变业务状态类型。</typeparam>
/// <typeparam name="TMsg">封闭消息类型。</typeparam>
/// <typeparam name="TValue">业务值类型。</typeparam>
public sealed class MvuSetterBinding<TControl, TModel, TMsg, TValue> : IDisposable
    where TModel : class
{
    private readonly MvuProjection<TModel, TMsg, TValue> _projection;

    private MvuSetterBinding(
        TControl control,
        Store<TModel, TMsg> store,
        Func<TModel, TValue> select,
        Action<TControl, TValue> apply,
        IEqualityComparer<TValue>? comparer,
        ErrorBoundary? boundary)
    {
        _projection = new MvuProjection<TModel, TMsg, TValue>(
            store,
            select,
            comparer,
            value => apply(control, value),
            boundary);
    }

    /// <summary>创建并连接 setter 绑定。</summary>
    /// <param name="control">目标控件。</param>
    /// <param name="store">状态来源。</param>
    /// <param name="select">业务值选择器。</param>
    /// <param name="apply">把业务值写入控件。</param>
    /// <param name="comparer">业务值比较器；为 <see langword="null"/> 时使用默认比较器。</param>
    /// <param name="boundary">局部错误边界；可为 <see langword="null"/>。</param>
    /// <returns>可释放的绑定句柄。</returns>
    public static MvuSetterBinding<TControl, TModel, TMsg, TValue> Attach(
        TControl control,
        Store<TModel, TMsg> store,
        Func<TModel, TValue> select,
        Action<TControl, TValue> apply,
        IEqualityComparer<TValue>? comparer = null,
        ErrorBoundary? boundary = null)
    {
        ArgumentNullException.ThrowIfNull(control);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(select);
        ArgumentNullException.ThrowIfNull(apply);

        return new MvuSetterBinding<TControl, TModel, TMsg, TValue>(
            control, store, select, apply, comparer, boundary);
    }

    /// <inheritdoc />
    public void Dispose() => _projection.Dispose();
}
