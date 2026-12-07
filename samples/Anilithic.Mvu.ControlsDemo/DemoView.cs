using Anilithic.Mvu.Avalonia;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace Anilithic.Mvu.ControlsDemo;

/// <summary>
/// 控件演示页面。每个标签页对应一组可被 Agent 工具（截图 / 控件树 / 真实输入）验证的交互。
/// </summary>
public sealed partial class DemoView : MvuView<DemoModel, DemoMsg>
{
    private TextBlock? _agentStatusText;
    private TextBlock? _boundaryStateText;
    private ErrorBoundary? _boundary;
    private string _agentStatus = "Agent 工具：等待 MCP 客户端（Debug 构建，127.0.0.1:5599）";

    /// <summary>创建演示页面。</summary>
    /// <param name="store">页面 Store。</param>
    public DemoView(Store<DemoModel, DemoMsg> store)
        : base(store)
    {
    }

    /// <summary>当前本地错误边界状态；构建完成前为 <see langword="null"/>。</summary>
    public ErrorBoundaryState? BoundaryState => _boundary?.State;

    /// <summary>更新底部状态栏中的 Agent 连接状态。</summary>
    /// <param name="text">新的状态文本。</param>
    public void SetAgentStatus(string text)
    {
        _agentStatus = text;
        if (_agentStatusText is not null)
            _agentStatusText.Text = text;
    }

    /// <inheritdoc />
    protected override Control Build(BindingScope bindings)
    {
        _boundary = bindings.Add(new ErrorBoundary(
            "controls-demo",
            "work",
            Store.ExecutionContext,
            static fault => MvuAvaloniaDiagnostics.Report(fault.Stage, fault.Code, fault.Message, fault.Exception)));

        var tabs = new TabControl { Margin = new Thickness(12, 12, 12, 0) };
        tabs.Items.Add(new TabItem { Header = "基础交互", Content = BuildBasicTab(bindings) });
        tabs.Items.Add(new TabItem { Header = "列表与选择", Content = BuildListTab(bindings) });
        tabs.Items.Add(new TabItem { Header = "指针与手势", Content = BuildPointerTab(bindings) });
        tabs.Items.Add(new TabItem { Header = "异步与容错", Content = BuildWorkTab(bindings) });
        tabs.Items.Add(new TabItem { Header = "布局与响应", Content = BuildLayoutTab(bindings) });

        tabs.BindMvu(
            SelectingItemsControl.SelectedIndexProperty,
            Store,
            static model => model.Form.TabIndex,
            bindings);

        EventHandler<SelectionChangedEventArgs> tabChanged = (_, _) =>
        {
            if (tabs.SelectedIndex != Store.Model.Form.TabIndex)
                Store.TryDispatch(new DemoMsg.TabChanged(tabs.SelectedIndex));
        };
        tabs.SelectionChanged += tabChanged;
        bindings.Add(new ActionDisposable(() => tabs.SelectionChanged -= tabChanged));

        var status = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };        status.Name("statusText");
        status.BindMvu(
            TextBlock.TextProperty,
            Store,
            static model =>
                $"{model.Form.LastAction} · 计数 {model.Counter.Count} · 列表 {model.List.Items.Length} · " +
                $"拖拽 ({model.Drag.X:0},{model.Drag.Y:0}) · 音量 {model.Counter.Volume:0} · 标签 {model.Form.TabIndex + 1}",
            bindings);

        var agent = new TextBlock
        {
            Text = _agentStatus,
            Foreground = Brushes.Gray,
            VerticalAlignment = VerticalAlignment.Center
        };
        agent.Name("agentStatusText");
        _agentStatusText = agent;

        var agentHost = new Border
        {
            Padding = new Thickness(12, 0, 0, 0),
            Child = agent
        };

        var statusBar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(12, 6, 12, 8)
        };
        statusBar.Children.Add(status);
        statusBar.Children.Add(agentHost);
        Grid.SetColumn(agentHost, 1);

        var statusBorder = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#EEF1F5")),
            Child = statusBar
        };

        var title = new TextBlock
        {
            Text = "Anilithic.Mvu 控件演示",
            FontSize = 18,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };

        var resetButton = MkButton(
            "重置演示",
            "resetDemoButton",
            () => Store.TryDispatch(new DemoMsg.ResetDemo()),
            bindings);
        resetButton.Margin = new Thickness(0);

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(12, 10, 12, 2)
        };
        header.Children.Add(title);
        header.Children.Add(resetButton);
        Grid.SetColumn(resetButton, 1);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        root.Children.Add(header);
        root.Children.Add(tabs);
        root.Children.Add(statusBorder);
        Grid.SetRow(tabs, 1);
        Grid.SetRow(statusBorder, 2);
        return root;
    }

    private static Button MkButton(string text, string name, Action onClick, BindingScope bindings)
    {
        var button = new Button
        {
            Content = text,
            MinWidth = 92,
            Height = 34,
            Margin = new Thickness(0, 0, 8, 8)
        };
        button.Name(name);

        EventHandler<RoutedEventArgs> handler = (_, _) => onClick();
        button.Click += handler;
        bindings.Add(new ActionDisposable(() => button.Click -= handler));
        return button;
    }

    private static TextBlock MkText(string name, string text = "")
    {
        var block = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
        block.Name(name);
        return block;
    }

    private static Border Card(string title, Control content) =>
        new()
        {
            BorderBrush = new SolidColorBrush(Color.Parse("#D6DBE3")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 0, 12),
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock
                    {
                        Text = title,
                        FontWeight = FontWeight.SemiBold
                    },
                    content
                }
            }
        };

    private static Control Row(params Control[] children)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Margin = new Thickness(0, 0, 0, 4)
        };

        foreach (Control child in children)
            panel.Children.Add(child);

        return panel;
    }

    private static Control TabScroll(Control content) =>
        new ScrollViewer
        {
            Content = new Border { Padding = new Thickness(4, 12, 4, 12), Child = content },
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
}
