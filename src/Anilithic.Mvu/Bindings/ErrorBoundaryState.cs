namespace Anilithic.Mvu;

/// <summary>局部错误边界状态。</summary>
public enum ErrorBoundaryState
{
    /// <summary>正常。</summary>
    Healthy,

    /// <summary>已排队一次自动恢复。</summary>
    RecoveryQueued,

    /// <summary>正在重建。</summary>
    Recovering,

    /// <summary>本代次自动恢复已用尽，等待用户重试或所属数据版本变化。</summary>
    Failed,

    /// <summary>页面关闭。</summary>
    Closed
}
