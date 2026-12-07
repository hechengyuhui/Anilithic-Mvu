namespace Anilithic.Mvu;

/// <summary>
/// 一次状态转换的结果：新 Model 与可选的副作用请求。
/// </summary>
/// <typeparam name="TModel">不可变业务状态类型。</typeparam>
/// <typeparam name="TMsg">封闭消息类型。</typeparam>
/// <param name="Model">转换后的状态；必须非空。</param>
/// <param name="Effect">需要执行的副作用；没有副作用时为 <see langword="null"/>。</param>
public readonly record struct Transition<TModel, TMsg>(
    TModel Model,
    EffectRequest<TMsg>? Effect = null)
    where TModel : class;
