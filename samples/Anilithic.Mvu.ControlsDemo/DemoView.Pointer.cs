using Anilithic.Mvu.Avalonia;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Anilithic.Mvu.ControlsDemo;

public sealed partial class DemoView
{
    private Control BuildPointerTab(BindingScope bindings)
    {
        // ── 可拖动块 ────────────────────────────────────────────
        var thumb = new Border
        {
            Width = DragPad.Thumb,
            Height = DragPad.Thumb,
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Color.Parse("#3B82F6")),
            Child = new TextBlock
            {
                Text = "拖",
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        thumb.Name("dragThumb");
        thumb.BindMvu(
            Canvas.LeftProperty,
            Store,
            static model => model.Drag.X,
            bindings);
        thumb.BindMvu(
            Canvas.TopProperty,
            Store,
            static model => model.Drag.Y,
            bindings);

        var canvas = new Canvas
        {
            Width = DragPad.Width,
            Height = DragPad.Height,
            Background = new SolidColorBrush(Color.Parse("#F8FAFC")),
            Margin = new Thickness(0, 0, 0, 8)
        };
        canvas.Name("dragPad");
        canvas.Children.Add(new Border
        {
            BorderBrush = new SolidColorBrush(Color.Parse("#CBD5E1")),
            BorderThickness = new Thickness(1)
        });
        canvas.Children.Add(thumb);

        bool dragging = false;

        void MoveTo(Point point)
        {
            double x = point.X - (DragPad.Thumb / 2);
            double y = point.Y - (DragPad.Thumb / 2);
            Store.TryDispatch(new DemoMsg.DragMoved(x, y));
        }

        EventHandler<PointerPressedEventArgs> pressed = (_, e) =>
        {
            if (!e.GetCurrentPoint(canvas).Properties.IsLeftButtonPressed)
                return;

            dragging = true;
            e.Pointer.Capture(canvas);
            MoveTo(e.GetPosition(canvas));
            e.Handled = true;
        };

        EventHandler<PointerEventArgs> moved = (_, e) =>
        {
            if (!dragging)
                return;

            MoveTo(e.GetPosition(canvas));
            e.Handled = true;
        };

        EventHandler<PointerReleasedEventArgs> released = (_, e) =>
        {
            if (!dragging)
                return;

            dragging = false;
            e.Pointer.Capture(null);
            Point point = e.GetPosition(canvas);
            Store.TryDispatch(new DemoMsg.DragEnded(
                $"释放 ({point.X:0},{point.Y:0}) · {e.Pointer.Type}"));
            e.Handled = true;
        };

        canvas.PointerPressed += pressed;
        canvas.PointerMoved += moved;
        canvas.PointerReleased += released;
        bindings.Add(new ActionDisposable(() =>
        {
            canvas.PointerPressed -= pressed;
            canvas.PointerMoved -= moved;
            canvas.PointerReleased -= released;
        }));

        var dragText = MkText("dragText");
        dragText.BindMvu(
            TextBlock.TextProperty,
            Store,
            static model => model.Drag,
            static drag => $"位置：({drag.X:0},{drag.Y:0}) · 最近手势：{drag.LastGesture}",
            bindings);

        // ── 双击目标 ────────────────────────────────────────────
        var doubleClickTarget = new Border
        {
            Width = 220,
            Height = 84,
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.Parse("#E0F2FE")),
            BorderBrush = new SolidColorBrush(Color.Parse("#0284C7")),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 12, 0),
            Child = new TextBlock
            {
                Text = "双击我（tap count=2）",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        doubleClickTarget.Name("doubleClickTarget");

        EventHandler<TappedEventArgs> doubleTapped = (_, _) =>
            Store.TryDispatch(new DemoMsg.DoubleClicked());
        doubleClickTarget.DoubleTapped += doubleTapped;
        bindings.Add(new ActionDisposable(() => doubleClickTarget.DoubleTapped -= doubleTapped));

        var doubleClickText = MkText("doubleClickText");
        doubleClickText.BindMvu(
            TextBlock.TextProperty,
            Store,
            static model => model.Drag.DoubleClicks,
            static count => $"双击次数：{count}",
            bindings);

        // ── 滚动区域 ────────────────────────────────────────────
        var scrollRows = new StackPanel();
        for (int i = 1; i <= 40; i++)
        {
            scrollRows.Children.Add(new TextBlock
            {
                Text = $"可滚动行 {i:00}",
                Margin = new Thickness(0, 2)
            });
        }

        var scrollArea = new ScrollViewer
        {
            Height = 190,
            Width = 300,
            Content = scrollRows,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        scrollArea.Name("scrollArea");

        var gestureLog = MkText("gestureLogText");
        gestureLog.BindMvu(
            TextBlock.TextProperty,
            Store,
            static model => LogText(model.Drag.Log),
            static log => $"手势记录：{log}",
            bindings);

        var content = new StackPanel
        {
            Children =
            {
                Card("拖动块（PointerPressed/Moved/Released + 指针捕获）", new StackPanel
                {
                    Children = { canvas, dragText }
                }),
                Card("双击与滚轮", new StackPanel
                {
                    Children =
                    {
                        Row(doubleClickTarget, new StackPanel
                        {
                            Children =
                            {
                                doubleClickText,
                                new TextBlock
                                {
                                    Text = "滚轮：pointer_wheel 或 scroll_by 驱动右侧滚动区域",
                                    TextWrapping = TextWrapping.Wrap
                                }
                            }
                        }),
                        scrollArea,
                        gestureLog
                    }
                })
            }
        };

        return TabScroll(content);
    }

    private static string LogText(System.Collections.Immutable.ImmutableArray<string> log) =>
        log.IsDefaultOrEmpty ? "无" : string.Join(" | ", log);
}
