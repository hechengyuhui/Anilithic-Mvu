namespace Anilithic.Mvu.Avalonia;

/// <summary>
/// 持有页面 Store 的 Avalonia 视图基类。
/// </summary>
/// <typeparam name="TModel">不可变业务状态类型。</typeparam>
/// <typeparam name="TMsg">封闭消息类型。</typeparam>
public abstract class MvuView<TModel, TMsg> : MvuView
    where TModel : class
{
    /// <summary>创建视图并绑定页面 Store。</summary>
    /// <param name="store">页面状态运行时；所有权仍属于创建它的页面拥有者。</param>
    protected MvuView(Store<TModel, TMsg> store)
    {
        ArgumentNullException.ThrowIfNull(store);
        Store = store;
    }

    /// <summary>页面 Store。</summary>
    public Store<TModel, TMsg> Store { get; }
}
