namespace Anilithic.Mvu;

/// <summary>
/// 面向业务的失败描述。异常对象、堆栈与运行任务由诊断与执行层持有。
/// </summary>
/// <param name="Kind">失败分类。</param>
/// <param name="Code">业务或传输层稳定错误码。</param>
/// <param name="UserMessage">可展示给用户的短消息。</param>
public sealed record OperationFailure(
    FailureKind Kind,
    string Code,
    string UserMessage);
