using System.Collections.Immutable;

namespace Anilithic.Mvu.ControlsDemo;

/// <summary>列表条目。</summary>
public sealed record DemoItem(Guid Id, string Title);

/// <summary>拖拽画布的固定尺寸（模型与视图共用）。</summary>
public static class DragPad
{
    /// <summary>画布宽度。</summary>
    public const double Width = 380;

    /// <summary>画布高度。</summary>
    public const double Height = 220;

    /// <summary>拖动块边长。</summary>
    public const double Thumb = 44;
}

/// <summary>计数、勾选与滑块。</summary>
public sealed record CounterState(int Count = 0, bool IsChecked = false, double Volume = 30);

/// <summary>文本、下拉与单选。</summary>
public sealed record FormState(
    string Name = "",
    long NameRevision = 0,
    string Color = "红",
    string Mode = "标准",
    int TabIndex = 0,
    string LastAction = "无");

/// <summary>列表与业务选中。</summary>
public sealed record ListState(
    ImmutableArray<DemoItem> Items,
    Guid? SelectedId,
    int NextIndex)
{
    /// <summary>初始列表：预置两条，便于直接验证选择与删除。</summary>
    public static ListState Empty { get; } = new(
        [
            new DemoItem(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"), "演示条目 1"),
            new DemoItem(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002"), "演示条目 2")
        ],
        null,
        3);
}

/// <summary>指针交互状态。</summary>
public sealed record DragState(
    double X = 48,
    double Y = 48,
    string LastGesture = "无",
    int DoubleClicks = 0,
    ImmutableArray<string> Log = default)
{
    /// <summary>初始状态。</summary>
    public static DragState Empty { get; } = new(Log: []);
}

/// <summary>异步、失败与绑定恢复。</summary>
public sealed record WorkState(
    bool IsLoading = false,
    long RequestId = 0,
    string? Result = null,
    string? Error = null,
    bool BreakBinding = false,
    string? TimeoutNote = null);

/// <summary>响应式布局、浮层与折叠区域。</summary>
public sealed record LayoutState(
    bool ShowDetails = true,
    double LeftWidth = 260,
    bool ShowPopup = false,
    bool ShowAdvanced = false);

/// <summary>演示页面状态。由独立的子状态组成，Update 按区域分派。</summary>
public sealed record DemoModel(
    CounterState Counter,
    FormState Form,
    ListState List,
    DragState Drag,
    WorkState Work,
    LayoutState Layout)
{
    /// <summary>初始状态。</summary>
    public static DemoModel Empty { get; } =
        new(new(), new(), ListState.Empty, DragState.Empty, new(), new());
}
