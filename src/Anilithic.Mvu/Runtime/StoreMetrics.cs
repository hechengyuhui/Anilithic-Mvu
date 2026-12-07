namespace Anilithic.Mvu;

/// <summary>
/// 单次采样得到的 Store 运行指标。
/// </summary>
public readonly record struct StoreMetrics(
    int QueueLength,
    int ActiveEffects,
    int PendingEffects,
    int AcceptedOperations,
    int TerminalReservations,
    int CancelledNotExited,
    long TotalDispatched,
    long TotalCoalesced,
    long TotalOverloaded,
    long TotalEffectRejections,
    long TotalEffectsStarted,
    long TotalEffectFailures,
    long TotalFaults,
    long TotalFaultsDropped,
    bool IsClosed,
    bool IsFaulted)
{
    /// <summary>当前状态订阅（绑定）数量。</summary>
    public int ActiveSubscriptions { get; init; }

    /// <summary>当前容量恢复订阅数量。</summary>
    public int ActiveCapacitySubscriptions { get; init; }

    /// <summary>消息队列底层容量；突发结束后应回落到较小值。</summary>
    public int QueueCapacity { get; init; }
}
