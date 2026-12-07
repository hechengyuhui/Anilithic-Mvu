using Avalonia;

namespace Anilithic.Mvu.Avalonia;

/// <summary>
/// 强类型属性绑定：先比较业务值，再格式化并写入明确的 <see cref="AvaloniaProperty{T}"/>。
/// </summary>
/// <typeparam name="TControl">控件类型。</typeparam>
/// <typeparam name="TModel">不可变业务状态类型。</typeparam>
/// <typeparam name="TMsg">封闭消息类型。</typeparam>
/// <typeparam name="TValue">业务值类型。</typeparam>
/// <typeparam name="TProperty">控件属性值类型。</typeparam>
public sealed class MvuPropertyBinding<TControl, TModel, TMsg, TValue, TProperty> : IDisposable
    where TControl : AvaloniaObject
    where TModel : class
{
    private readonly ProjectionObservable _observable = new();
    private readonly MvuProjection<TModel, TMsg, TValue> _projection;

    private MvuPropertyBinding(
        TControl control,
        AvaloniaProperty<TProperty> property,
        Store<TModel, TMsg> store,
        Func<TModel, TValue> select,
        Func<TValue, TProperty> convert,
        IEqualityComparer<TValue>? comparer,
        ErrorBoundary? boundary)
    {
        _projection = new MvuProjection<TModel, TMsg, TValue>(
            store,
            select,
            comparer,
            value => _observable.Push(convert(value)),
            boundary,
            connect: () => control.Bind(property, _observable));
    }

    /// <summary>创建并连接属性绑定。</summary>
    /// <param name="control">目标控件。</param>
    /// <param name="property">目标属性。</param>
    /// <param name="store">状态来源。</param>
    /// <param name="select">业务值选择器。</param>
    /// <param name="convert">业务值到属性值的转换。</param>
    /// <param name="comparer">业务值比较器；为 <see langword="null"/> 时使用默认比较器。</param>
    /// <param name="boundary">局部错误边界；为 <see langword="null"/> 时故障进入 <see cref="MvuAvaloniaDiagnostics"/>。</param>
    /// <returns>可释放的绑定句柄。</returns>
    public static MvuPropertyBinding<TControl, TModel, TMsg, TValue, TProperty> Attach(
        TControl control,
        AvaloniaProperty<TProperty> property,
        Store<TModel, TMsg> store,
        Func<TModel, TValue> select,
        Func<TValue, TProperty> convert,
        IEqualityComparer<TValue>? comparer = null,
        ErrorBoundary? boundary = null)
    {
        ArgumentNullException.ThrowIfNull(control);
        ArgumentNullException.ThrowIfNull(property);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(select);
        ArgumentNullException.ThrowIfNull(convert);

        return new MvuPropertyBinding<TControl, TModel, TMsg, TValue, TProperty>(
            control, property, store, select, convert, comparer, boundary);
    }

    /// <inheritdoc />
    public void Dispose() => _projection.Dispose();

    private sealed class ProjectionObservable : IObservable<TProperty>
    {
        private IObserver<TProperty>? _observer;

        public IDisposable Subscribe(IObserver<TProperty> observer)
        {
            Volatile.Write(ref _observer, observer);
            return new ActionDisposable(() => Interlocked.CompareExchange(ref _observer, null, observer));
        }

        public void Push(TProperty value) => Volatile.Read(ref _observer)?.OnNext(value);
    }
}
