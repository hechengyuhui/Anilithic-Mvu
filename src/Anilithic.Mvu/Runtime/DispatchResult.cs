namespace Anilithic.Mvu;

/// <summary>
/// 消息接纳结果。Accepted 表示消息进入内存队列，Coalesced 表示替换了允许合并的待处理值。
/// </summary>
public enum DispatchResult
{
    /// <summary>消息已进入队列。</summary>
    Accepted,

    /// <summary>消息替换了队尾同 key 的可合并消息载荷。</summary>
    Coalesced,

    /// <summary>队列已满，消息未被接纳。调用方保留输入并显示可恢复的繁忙状态。</summary>
    Overloaded,

    /// <summary>Store 已停止，后续消息不再产生状态影响。</summary>
    Closed,

    /// <summary>执行上下文无法继续调度工作，Store 已进入故障状态。</summary>
    DispatcherUnavailable
}
