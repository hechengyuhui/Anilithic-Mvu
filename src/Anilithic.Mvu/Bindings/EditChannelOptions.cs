namespace Anilithic.Mvu;

/// <summary>
/// 编辑通道配置。由 UI 适配层提供控件的读写与变更通知，框架处理主题版本、回执过滤与程序写回标记。
/// </summary>
/// <typeparam name="TModel">不可变业务状态类型。</typeparam>
/// <typeparam name="TMsg">封闭消息类型。</typeparam>
public sealed record EditChannelOptions<TModel, TMsg>
    where TModel : class
{
    /// <summary>读取模型中的文本。</summary>
    public required Func<TModel, string> ReadModelText { get; init; }

    /// <summary>读取模型中的字段版本。</summary>
    public required Func<TModel, long> ReadModelRevision { get; init; }

    /// <summary>把文本与版本转换为编辑消息。</summary>
    public required Func<string, long, TMsg> CreateEditMessage { get; init; }

    /// <summary>读取控件当前文本；尚未初始化时返回 <see langword="null"/>。</summary>
    public required Func<string?> ReadControlText { get; init; }

    /// <summary>程序写回控件文本。</summary>
    public required Action<string> WriteControl { get; init; }

    /// <summary>接纳状态变化回调；可为 <see langword="null"/>。</summary>
    public Action<DispatchResult>? OnAdmissionChanged { get; init; }

    /// <summary>非 <see langword="null"/> 时使用 <see cref="BufferedLatest{TModel,TMsg}"/> 合并排队中的绝对值输入。</summary>
    public string? CoalesceKey { get; init; }

    /// <summary>字段版本分配器；同一字段的多个编辑器应共享同一实例。</summary>
    public EditRevisionSource? Revisions { get; init; }
}
