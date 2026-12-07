namespace Anilithic.Mvu;

/// <summary>
/// Store 的容量、批处理与诊断预算。默认值来自设计文档，实际预算按设备与负载验证。
/// </summary>
public sealed record StoreOptions
{
    /// <summary>默认配置。</summary>
    public static StoreOptions Default { get; } = new();

    /// <summary>普通消息容量。每个 Store 默认 128 条。</summary>
    public int MessageCapacity { get; init; } = 128;

    /// <summary>单次 Drain 最多处理的消息条数。</summary>
    public int DrainBatchSize { get; init; } = 32;

    /// <summary>单次 Drain 的时间预算。</summary>
    public TimeSpan DrainTimeBudget { get; init; } = TimeSpan.FromMilliseconds(2);

    /// <summary>每 Store 的活动物理任务上限。</summary>
    public int MaxActiveEffects { get; init; } = 4;

    /// <summary>每 Store 的待启动 Effect 上限。</summary>
    public int MaxPendingEffects { get; init; } = 16;

    /// <summary>每 Store 的已接纳操作上限（活动 + 待启动）。</summary>
    public int MaxAcceptedOperations { get; init; } = 20;

    /// <summary>终态保留位置上限。</summary>
    public int MaxTerminalReservations { get; init; } = 20;

    /// <summary>诊断详细故障的缓冲容量；超出时只保留聚合计数。</summary>
    public int DiagnosticCapacity { get; init; } = 128;

    /// <summary>
    /// Store Drain 的落点。设置后消息批处理与列表、恢复工作共享同一个 UI 工作预算；
    /// 默认 <see langword="null"/> 表示直接通过执行上下文的 <see cref="IExecutionContext.TryPost"/> 调度。
    /// </summary>
    public UiWorkScheduler? Scheduler { get; init; }

    /// <summary>停止时等待活动任务退出的宽限预算。</summary>
    public TimeSpan StopGracePeriod { get; init; } = TimeSpan.FromMilliseconds(200);
}
