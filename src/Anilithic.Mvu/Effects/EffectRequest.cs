namespace Anilithic.Mvu;

/// <summary>
/// 一次性副作用请求。执行器在提交 Model 前完成接纳并预留终态位置，随后负责入队。
/// </summary>
/// <typeparam name="TMsg">封闭消息类型。</typeparam>
/// <param name="Key">操作 key。Latest 与 Serial 按该 key 合并或保序。</param>
/// <param name="Run">实际执行的操作；在额度内启动时调用。</param>
/// <param name="Failed">失败到终态消息的短时纯映射。</param>
/// <param name="Cancelled">取消到终态消息的短时纯映射。</param>
/// <param name="Mode">并发模式，默认 <see cref="EffectMode.Parallel"/>。</param>
/// <param name="Timeout">整个操作的超时；到期先发布 Timeout 终态，物理任务仍被观察。</param>
public sealed record EffectRequest<TMsg>(
    string Key,
    Effect<TMsg> Run,
    Func<OperationFailure, TMsg> Failed,
    Func<OperationCancellation, TMsg> Cancelled,
    EffectMode Mode = EffectMode.Parallel,
    TimeSpan? Timeout = null);
