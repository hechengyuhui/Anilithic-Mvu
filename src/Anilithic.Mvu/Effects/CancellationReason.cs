namespace Anilithic.Mvu;

/// <summary>取消来源。业务侧据此区分用户取消、被新请求替换、进入后台与 Store 停止。</summary>
public enum CancellationReason
{
    /// <summary>用户主动取消。</summary>
    User,

    /// <summary>被同 key 的新版本请求替换。</summary>
    Replaced,

    /// <summary>页面或应用进入后台而取消。</summary>
    Background,

    /// <summary>Store 停止。</summary>
    Stopped
}
