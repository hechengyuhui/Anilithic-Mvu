namespace Anilithic.Mvu;

/// <summary>
/// 一次取消的归属描述，用于映射终态消息。
/// </summary>
/// <param name="Reason">取消来源。</param>
public sealed record OperationCancellation(CancellationReason Reason);
