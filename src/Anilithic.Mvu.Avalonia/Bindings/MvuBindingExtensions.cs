using Avalonia;

namespace Anilithic.Mvu.Avalonia;

/// <summary>
/// 强类型属性绑定的扩展方法入口。
/// </summary>
/// <remarks>
/// 绑定在登记时完成初始同步；返回值为原控件，便于链式构建。所有绑定由 <see cref="BindingScope"/> 登记释放。
/// </remarks>
public static class MvuBindingExtensions
{
    /// <summary>
    /// 先比较业务值，再格式化并写入控件属性。
    /// </summary>
    /// <typeparam name="TControl">控件类型。</typeparam>
    /// <typeparam name="TModel">不可变业务状态类型。</typeparam>
    /// <typeparam name="TMsg">封闭消息类型。</typeparam>
    /// <typeparam name="TValue">业务值类型。</typeparam>
    /// <typeparam name="TProperty">控件属性值类型。</typeparam>
    /// <param name="control">目标控件。</param>
    /// <param name="property">目标属性。</param>
    /// <param name="store">状态来源。</param>
    /// <param name="select">业务值选择器。</param>
    /// <param name="convert">业务值到属性值的转换。</param>
    /// <param name="scope">绑定作用域。</param>
    /// <param name="comparer">业务值比较器；为 <see langword="null"/> 时使用默认比较器。</param>
    /// <param name="boundary">局部错误边界；可为 <see langword="null"/>。</param>
    /// <returns>原控件。</returns>
    public static TControl BindMvu<TControl, TModel, TMsg, TValue, TProperty>(
        this TControl control,
        AvaloniaProperty<TProperty> property,
        Store<TModel, TMsg> store,
        Func<TModel, TValue> select,
        Func<TValue, TProperty> convert,
        BindingScope scope,
        IEqualityComparer<TValue>? comparer = null,
        ErrorBoundary? boundary = null)
        where TControl : AvaloniaObject
        where TModel : class
    {
        ArgumentNullException.ThrowIfNull(scope);

        scope.Add(MvuPropertyBinding<TControl, TModel, TMsg, TValue, TProperty>.Attach(
            control, property, store, select, convert, comparer, boundary));

        return control;
    }

    /// <summary>
    /// 把业务值直接写入控件属性（值与属性类型相同）。
    /// </summary>
    /// <typeparam name="TControl">控件类型。</typeparam>
    /// <typeparam name="TModel">不可变业务状态类型。</typeparam>
    /// <typeparam name="TMsg">封闭消息类型。</typeparam>
    /// <typeparam name="TValue">值类型。</typeparam>
    /// <param name="control">目标控件。</param>
    /// <param name="property">目标属性。</param>
    /// <param name="store">状态来源。</param>
    /// <param name="select">值选择器。</param>
    /// <param name="scope">绑定作用域。</param>
    /// <param name="comparer">值比较器；为 <see langword="null"/> 时使用默认比较器。</param>
    /// <param name="boundary">局部错误边界；可为 <see langword="null"/>。</param>
    /// <returns>原控件。</returns>
    public static TControl BindMvu<TControl, TModel, TMsg, TValue>(
        this TControl control,
        AvaloniaProperty<TValue> property,
        Store<TModel, TMsg> store,
        Func<TModel, TValue> select,
        BindingScope scope,
        IEqualityComparer<TValue>? comparer = null,
        ErrorBoundary? boundary = null)
        where TControl : AvaloniaObject
        where TModel : class
    {
        return BindMvu<TControl, TModel, TMsg, TValue, TValue>(
            control, property, store, select, static value => value, scope, comparer, boundary);
    }

    /// <summary>
    /// 通过 CLR setter 写入控件（不要求控件属性为 <see cref="AvaloniaProperty{T}"/>）。
    /// </summary>
    /// <typeparam name="TControl">控件类型。</typeparam>
    /// <typeparam name="TModel">不可变业务状态类型。</typeparam>
    /// <typeparam name="TMsg">封闭消息类型。</typeparam>
    /// <typeparam name="TValue">值类型。</typeparam>
    /// <param name="control">目标控件。</param>
    /// <param name="store">状态来源。</param>
    /// <param name="select">值选择器。</param>
    /// <param name="apply">把值写入控件。</param>
    /// <param name="scope">绑定作用域。</param>
    /// <param name="comparer">值比较器；为 <see langword="null"/> 时使用默认比较器。</param>
    /// <param name="boundary">局部错误边界；可为 <see langword="null"/>。</param>
    /// <returns>原控件。</returns>
    public static TControl BindMvu<TControl, TModel, TMsg, TValue>(
        this TControl control,
        Store<TModel, TMsg> store,
        Func<TModel, TValue> select,
        Action<TControl, TValue> apply,
        BindingScope scope,
        IEqualityComparer<TValue>? comparer = null,
        ErrorBoundary? boundary = null)
        where TModel : class
    {
        ArgumentNullException.ThrowIfNull(scope);

        scope.Add(MvuSetterBinding<TControl, TModel, TMsg, TValue>.Attach(
            control, store, select, apply, comparer, boundary));

        return control;
    }
}
