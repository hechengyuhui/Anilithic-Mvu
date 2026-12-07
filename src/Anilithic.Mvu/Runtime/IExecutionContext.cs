namespace Anilithic.Mvu;

/// <summary>
/// Store 的执行上下文。UI 适配层各自实现该接口，把状态提交与通知连接到宿主线程。
/// </summary>
/// <remarks>
/// 实现约定：<see cref="TryPost"/> 始终使用排队语义；返回 <see langword="true"/> 表示本次提交已接纳，
/// 宿主随后停止时通过 <see cref="Unavailable"/> 让 Store 失效。实现不得在此同步执行传入的 <c>action</c>。
/// </remarks>
public interface IExecutionContext
{
    /// <summary>判断调用线程是否属于该执行上下文。</summary>
    /// <returns>当前线程可直接访问上下文所属线程时返回 <see langword="true"/>。</returns>
    bool CheckAccess();

    /// <summary>把工作排队到上下文线程。</summary>
    /// <param name="action">要执行的短时工作。</param>
    /// <returns>已接纳返回 <see langword="true"/>；上下文已停止或拒绝时返回 <see langword="false"/>。</returns>
    bool TryPost(Action action);

    /// <summary>上下文失效（例如宿主关闭）时触发。订阅者应只执行短时停止入口。</summary>
    event Action? Unavailable;
}
