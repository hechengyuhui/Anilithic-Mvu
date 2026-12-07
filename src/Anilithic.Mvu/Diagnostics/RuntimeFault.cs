namespace Anilithic.Mvu.Diagnostics;

/// <summary>
/// 运行时故障记录。序号单调递增，便于与应用日志关联。
/// </summary>
/// <param name="Sequence">单调递增序号。</param>
/// <param name="Timestamp">发生时间。</param>
/// <param name="Stage">所属阶段。</param>
/// <param name="Code">稳定错误码。</param>
/// <param name="Message">面向开发者与日志的短消息。</param>
/// <param name="Exception">原始异常；业务失败通常为 <see langword="null"/>。</param>
public sealed record RuntimeFault(
    long Sequence,
    DateTimeOffset Timestamp,
    FaultStage Stage,
    string Code,
    string Message,
    Exception? Exception = null)
{
    /// <summary>返回包含阶段、错误码与消息的单行文本。</summary>
    /// <returns>用于日志输出的短文本。</returns>
    public override string ToString() =>
        $"#{Sequence} {Timestamp:O} [{Stage}] {Code}: {Message}";
}
