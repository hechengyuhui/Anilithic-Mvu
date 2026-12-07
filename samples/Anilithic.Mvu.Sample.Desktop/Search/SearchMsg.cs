namespace Anilithic.Mvu.Sample.Desktop.Search;

/// <summary>搜索页面消息。使用封闭继承层次表达完整消息集合。</summary>
public abstract record SearchMsg
{
    /// <summary>输入框文本变化。</summary>
    public sealed record QueryEdited(string Text, long Revision) : SearchMsg;

    /// <summary>请求搜索。</summary>
    public sealed record SearchRequested : SearchMsg
    {
        /// <summary>共享的无载荷消息实例。</summary>
        public static SearchRequested Instance { get; } = new();
    }

    /// <summary>搜索成功。</summary>
    public sealed record SearchSucceeded(long RequestId, IReadOnlyList<SearchItem> Items) : SearchMsg;

    /// <summary>搜索失败。</summary>
    public sealed record SearchFailed(long RequestId, string Message) : SearchMsg;

    /// <summary>搜索取消。</summary>
    public sealed record SearchCancelled(long RequestId, CancellationReason Reason) : SearchMsg;

    /// <summary>选中条目变化。</summary>
    public sealed record SelectionChanged(Guid? Id) : SearchMsg;
}
