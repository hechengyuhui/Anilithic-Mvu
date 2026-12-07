namespace Anilithic.Mvu.ControlsDemo;

/// <summary>演示页面的封闭消息集合。</summary>
public abstract record DemoMsg
{
    /// <summary>重置全部演示状态（用于重复验证）。</summary>
    public sealed record ResetDemo : DemoMsg;

    // ── 基础控件 ────────────────────────────────────────────────
    /// <summary>按增量修改计数。</summary>
    public sealed record Increment(int Delta) : DemoMsg;

    /// <summary>重置计数与滑块。</summary>
    public sealed record ResetCounter : DemoMsg;

    /// <summary>勾选状态变化。</summary>
    public sealed record CheckToggled(bool Value) : DemoMsg;

    /// <summary>滑块值变化。</summary>
    public sealed record VolumeChanged(double Value) : DemoMsg;

    // ── 文本与选择 ──────────────────────────────────────────────
    /// <summary>输入框文本变化。</summary>
    public sealed record NameEdited(string Text, long Revision) : DemoMsg;

    /// <summary>输入框回车提交。</summary>
    public sealed record NameCommitted : DemoMsg;

    /// <summary>下拉选择变化。</summary>
    public sealed record ColorChanged(string Color) : DemoMsg;

    /// <summary>单选模式变化。</summary>
    public sealed record ModeChanged(string Mode) : DemoMsg;

    /// <summary>标签页切换。</summary>
    public sealed record TabChanged(int Index) : DemoMsg;

    // ── 列表 ────────────────────────────────────────────────────
    /// <summary>追加条目。</summary>
    public sealed record AddItem : DemoMsg;

    /// <summary>删除选中条目。</summary>
    public sealed record RemoveSelected : DemoMsg;

    /// <summary>打乱顺序。</summary>
    public sealed record ShuffleItems : DemoMsg;

    /// <summary>重命名选中条目。</summary>
    public sealed record RenameSelected(string Title) : DemoMsg;

    /// <summary>业务选中变化。</summary>
    public sealed record ItemSelected(Guid? Id) : DemoMsg;

    // ── 指针 ────────────────────────────────────────────────────
    /// <summary>拖动块位置更新。</summary>
    public sealed record DragMoved(double X, double Y) : DemoMsg;

    /// <summary>一次指针交互结束。</summary>
    public sealed record DragEnded(string Gesture) : DemoMsg;

    /// <summary>双击目标。</summary>
    public sealed record DoubleClicked : DemoMsg;

    // ── 异步与容错 ──────────────────────────────────────────────
    /// <summary>请求加载；<paramref name="slow"/> 为真时演示超时。</summary>
    public sealed record LoadRequested(bool Slow) : DemoMsg;

    /// <summary>加载成功。</summary>
    public sealed record LoadSucceeded(long RequestId, string Result) : DemoMsg;

    /// <summary>加载失败。</summary>
    public sealed record LoadFailed(long RequestId, string Error) : DemoMsg;

    /// <summary>加载被取消。</summary>
    public sealed record LoadCancelled(long RequestId, CancellationReason Reason) : DemoMsg;

    /// <summary>模拟业务失败。</summary>
    public sealed record FailBusiness : DemoMsg;

    /// <summary>清除错误。</summary>
    public sealed record ClearError : DemoMsg;

    /// <summary>切换“破坏绑定”状态。</summary>
    public sealed record BreakBindingToggled(bool Value) : DemoMsg;

    // ── 布局 ────────────────────────────────────────────────────
    /// <summary>切换详情区域。</summary>
    public sealed record ToggleDetails : DemoMsg;

    /// <summary>切换浮层显示。</summary>
    public sealed record TogglePopup : DemoMsg;

    /// <summary>折叠区域展开状态变化。</summary>
    public sealed record AdvancedToggled(bool Value) : DemoMsg;

    /// <summary>调整左侧栏宽度。</summary>
    public sealed record ResizeLeft(double Delta) : DemoMsg;
}
