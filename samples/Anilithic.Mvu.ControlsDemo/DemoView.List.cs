using Anilithic.Mvu.Avalonia;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;

namespace Anilithic.Mvu.ControlsDemo;

public sealed partial class DemoView
{
    private Control BuildListTab(BindingScope bindings)
    {
        var list = new ListBox
        {
            Height = 260,
            Margin = new Thickness(0, 0, 0, 8),
            // 回收模板：文本从当前 DataContext 读取，不依赖反射式绑定（Native AOT 安全）。
            ItemTemplate = new FuncDataTemplate<DemoItem>(
                static (item, _) =>
                {
                    var title = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
                    var row = new StackPanel
                    {
                        DataContext = item,
                        Margin = new Thickness(4, 2),
                        Children = { title }
                    };

                    void Refresh() =>
                        title.Text = row.DataContext is DemoItem current ? current.Title : "";

                    row.DataContextChanged += (_, _) => Refresh();
                    Refresh();
                    return row;
                },
                supportsRecycling: true)
        };
        list.Name("itemsList");

        var projection = bindings.Add(new ListBinding<DemoItem, Guid>(
            list,
            static item => item.Id,
            scheduler: Store.Options.Scheduler));

        projection.Selected += id => Store.TryDispatch(new DemoMsg.ItemSelected(id));
        projection.Deselected += () => Store.TryDispatch(new DemoMsg.ItemSelected(null));

        bindings.Add(Store.Subscribe(model =>
        {
            projection.Offer(model.List.Items);

            if (model.List.SelectedId is { } selectedId)
                projection.Select(selectedId);
            else
                projection.ClearSelection();
        }));

        var countText = MkText("listCountText");
        countText.BindMvu(
            TextBlock.TextProperty,
            Store,
            static model => model.List.Items.Length,
            static count => $"共 {count} 项",
            bindings);

        var selectedText = MkText("selectedText");
        selectedText.BindMvu(
            TextBlock.TextProperty,
            Store,
            static model => model.List.SelectedId,
            static id => id is null ? "未选中" : $"选中：{id}",
            bindings);

        var firstTitleText = MkText("firstTitleText");
        firstTitleText.BindMvu(
            TextBlock.TextProperty,
            Store,
            static model => model.List.Items.Length == 0
                ? "(空列表)"
                : model.List.Items[0].Title,
            static title => $"首项：{title}",
            bindings);

        var toolbar = new WrapPanel
        {
            Children =
            {
                MkButton("追加条目", "addItemButton", () => Store.TryDispatch(new DemoMsg.AddItem()), bindings),
                MkButton("删除选中", "removeItemButton", () => Store.TryDispatch(new DemoMsg.RemoveSelected()), bindings),
                MkButton("轮换顺序", "shuffleButton", () => Store.TryDispatch(new DemoMsg.ShuffleItems()), bindings),
                MkButton("重命名选中", "renameButton",
                    () => Store.TryDispatch(new DemoMsg.RenameSelected("重命名条目")), bindings),
                countText,
                selectedText
            }
        };

        // 选中变化只由 ListBinding 的 Selected/Deselected 事件上报：
        // 集合应用与程序恢复选中期间不会回传用户操作。
        var popupContent = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#1F2937")),
            BorderBrush = new SolidColorBrush(Color.Parse("#4B5563")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(16),
            Child = new TextBlock
            {
                Foreground = Brushes.White,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 280,
                Text = "浮层内容：由模型状态与 Popup.IsOpen 驱动；也可用 AgentTools open_popup 打开后截图。"
            }
        };
        popupContent.Name("popupContent");

        var popupButton = MkButton("打开浮层", "popupButton",
            () => Store.TryDispatch(new DemoMsg.TogglePopup()), bindings);

        var popup = new Popup
        {
            PlacementTarget = popupButton,
            Placement = PlacementMode.Bottom,
            IsLightDismissEnabled = false,
            Child = popupContent
        };
        popup.Name("demoPopup");
        popup.BindMvu(
            Popup.IsOpenProperty,
            Store,
            static model => model.Layout.ShowPopup,
            bindings);

        var expander = new Expander
        {
            Header = "高级选项（Expander 折叠/展开）",
            IsExpanded = false,
            Margin = new Thickness(0, 8, 0, 0),
            Content = new TextBlock
            {
                Text = "这里的内容只在展开后参与布局，可用于验证 expand/collapse 与布局审计。",
                TextWrapping = TextWrapping.Wrap
            }
        };
        expander.Name("advancedExpander");
        expander.BindMvu(
            Expander.IsExpandedProperty,
            Store,
            static model => model.Layout.ShowAdvanced,
            bindings);

        // 属性变化（用户操作或程序设置）统一回写模型；模型值相同时不重复派发。
        void OnExpanderPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property != Expander.IsExpandedProperty)
                return;

            bool expandedValue = expander.IsExpanded;
            if (expandedValue != Store.Model.Layout.ShowAdvanced)
                Store.TryDispatch(new DemoMsg.AdvancedToggled(expandedValue));
        }

        expander.PropertyChanged += OnExpanderPropertyChanged;
        bindings.Add(new ActionDisposable(() => expander.PropertyChanged -= OnExpanderPropertyChanged));

        var content = new StackPanel
        {
            Children =
            {
                Card("列表（不可变快照 → 稳定 ObservableCollection，按业务键增删移动）", new StackPanel
                {
                    Children =
                    {
                        toolbar,
                        list,
                        Row(firstTitleText, new TextBlock
                        {
                            Text = "选中项按业务键恢复，程序更新期间不回传用户操作",
                            Foreground = Brushes.Gray,
                            VerticalAlignment = VerticalAlignment.Center
                        })
                    }
                }),
                Card("浮层与折叠区域", new StackPanel
                {
                    Children =
                    {
                        Row(popupButton,
                            new TextBlock
                            {
                                Text = "点击按钮切换 Popup.IsOpen；也可用 open_popup 工具打开。",
                                VerticalAlignment = VerticalAlignment.Center
                            }),
                        popup,
                        expander
                    }
                })
            }
        };

        return TabScroll(content);
    }
}
