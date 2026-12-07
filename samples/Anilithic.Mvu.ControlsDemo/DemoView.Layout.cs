using Anilithic.Mvu.Avalonia;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Anilithic.Mvu.ControlsDemo;

public sealed partial class DemoView
{
    private static readonly string[] Chips =
    [
        "不可变 Model", "封闭 Msg", "纯 Update", "Effect", "业务键", "虚拟化",
        "回收模板", "属性投影", "编辑回执", "错误边界", "UI 预算", "AOT"
    ];

    private Control BuildLayoutTab(BindingScope bindings)
    {
        var leftPanel = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#F1F5F9")),
            BorderBrush = new SolidColorBrush(Color.Parse("#CBD5E1")),
            BorderThickness = new Thickness(0, 0, 1, 0),
            Padding = new Thickness(12),
            Child = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = "左栏（宽度由模型驱动）", FontWeight = FontWeight.SemiBold },
                    new TextBlock
                    {
                        Text = "用 set_window_size 改变窗口宽度，观察两列与下方换行区域。",
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = Brushes.Gray
                    }
                }
            }
        };
        leftPanel.Name("layoutLeft");
        leftPanel.BindMvu(
            Layoutable.WidthProperty,
            Store,
            static model => model.Layout.LeftWidth,
            bindings);

        var rightPanel = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(12, 0, 0, 0),
            Children =
            {
                new TextBlock
                {
                    Text = "右侧内容：可见性由模型控制，宽度随窗口自适应。",
                    TextWrapping = TextWrapping.Wrap
                },
                new TextBlock
                {
                    Text = "这是一段用于验证 text-clipped 与换行行为的较长文本。" +
                           "它应当自动换行，不会超出可用宽度，也不会触发布局审计告警。",
                    TextWrapping = TextWrapping.Wrap
                }
            }
        };
        rightPanel.Name("layoutRight");
        rightPanel.BindMvu(
            Visual.IsVisibleProperty,
            Store,
            static model => model.Layout.ShowDetails,
            bindings);

        var columns = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            Height = 200
        };
        columns.Children.Add(leftPanel);
        columns.Children.Add(rightPanel);
        Grid.SetColumn(rightPanel, 1);

        var chips = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (string chip in Chips)
        {
            chips.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.Parse("#E0E7FF")),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 4),
                Margin = new Thickness(0, 0, 8, 8),
                Child = new TextBlock { Text = chip }
            });
        }
        chips.Name("layoutChips");

        var content = new StackPanel
        {
            Children =
            {
                Card("两列布局（左栏宽度与右栏可见性由状态驱动）", new StackPanel
                {
                    Children =
                    {
                        new WrapPanel
                        {
                            Children =
                            {
                                MkButton("左栏加宽", "widenButton",
                                    () => Store.TryDispatch(new DemoMsg.ResizeLeft(60)), bindings),
                                MkButton("左栏变窄", "narrowButton",
                                    () => Store.TryDispatch(new DemoMsg.ResizeLeft(-60)), bindings),
                                MkButton("切换右侧内容", "toggleDetailsButton",
                                    () => Store.TryDispatch(new DemoMsg.ToggleDetails()), bindings)
                            }
                        },
                        columns
                    }
                }),
                Card("换行与自适应", chips)
            }
        };

        return TabScroll(content);
    }
}
