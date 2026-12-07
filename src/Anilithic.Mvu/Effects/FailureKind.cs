namespace Anilithic.Mvu;

/// <summary>业务失败分类，用于终态消息与呈现策略。</summary>
public enum FailureKind
{
    /// <summary>输入或业务不变量校验失败。</summary>
    Validation,

    /// <summary>可重试的临时连接错误。</summary>
    Transient,

    /// <summary>操作超出时间预算。</summary>
    Timeout,

    /// <summary>乐观并发冲突。</summary>
    Conflict,

    /// <summary>权限被拒绝。</summary>
    PermissionDenied,

    /// <summary>服务返回的数据非法或缺失。</summary>
    InvalidData,

    /// <summary>过载或额度不足。</summary>
    Overloaded,

    /// <summary>未分类的程序异常。</summary>
    Unexpected
}
