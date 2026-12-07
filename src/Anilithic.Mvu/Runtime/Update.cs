namespace Anilithic.Mvu;

/// <summary>
/// 同步纯状态转换：根据当前状态与消息计算新状态及副作用。
/// </summary>
/// <typeparam name="TModel">不可变业务状态类型。</typeparam>
/// <typeparam name="TMsg">封闭消息类型。</typeparam>
/// <param name="model">当前已提交状态。</param>
/// <param name="message">待处理消息。</param>
/// <returns>新状态与可选的副作用请求。返回原 <paramref name="model"/> 表示业务状态未变化。</returns>
public delegate Transition<TModel, TMsg> Update<TModel, TMsg>(TModel model, TMsg message)
    where TModel : class;
