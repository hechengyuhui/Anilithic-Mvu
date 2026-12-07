namespace Anilithic.Mvu.Runtime;

/// <summary>
/// 已接纳操作的运行时记录。终态、接纳名额与预留位置通过原子标记保证只发布一次。
/// 标记字段对外暴露为字段，供 <see cref="Interlocked"/> 与 <see cref="Volatile"/> 按引用访问。
/// </summary>
internal sealed class EffectOperation<TMsg>
{
    public EffectOperation(long id, EffectRequest<TMsg> request)
    {
        Id = id;
        Request = request;
    }

    public long Id { get; }

    public EffectRequest<TMsg> Request { get; }

    public CancellationTokenSource? Cancellation { get; set; }

    public ITimer? TimeoutTimer { get; set; }

    public CancellationReason? Reason { get; set; }

    public int TerminalClaimed;

    public int Voided;

    public int AcceptanceReleased;

    public int ReservationReleased;

    public int ReasonSet;

    public int CancelCounted;

    public int Started;

    public int Finished;
}
