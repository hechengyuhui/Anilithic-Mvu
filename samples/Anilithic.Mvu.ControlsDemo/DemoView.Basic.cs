using Anilithic.Mvu.Avalonia;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Anilithic.Mvu.ControlsDemo;

public sealed partial class DemoView
{
    private Control BuildBasicTab(BindingScope bindings)
    {
        // ── 计数 ────────────────────────────────────────────────
        var countText = MkText("countText");
        countText.FontSize = 30;
        countText.FontWeight = FontWeight.Bold;
        countText.BindMvu(
            TextBlock.TextProperty,
            Store,
            static model => model.Counter.Count,
            static value => value.ToString(),
            bindings);

        var counterRow = Row(
            MkButton("加一", "incrementButton", () => Store.TryDispatch(new DemoMsg.Increment(1)), bindings),
            MkButton("减一", "decrementButton", () => Store.TryDispatch(new DemoMsg.Increment(-1)), bindings),
            MkButton("重置", "resetButton", () => Store.TryDispatch(new DemoMsg.ResetCounter()), bindings),
            countText);

        // ── 勾选 ────────────────────────────────────────────────
        var check = new CheckBox
        {
            Content = "启用选项（点击切换，模型与控件双向同步）",
            Margin = new Thickness(0, 0, 0, 4)
        };
        check.Name("toggleCheck");
        check.BindMvu(
            CheckBox.IsCheckedProperty,
            Store,
            static model => (bool?)model.Counter.IsChecked,
            bindings);

        EventHandler<RoutedEventArgs> checkClicked = (_, _) =>
            Store.TryDispatch(new DemoMsg.CheckToggled(check.IsChecked ?? false));
        check.Click += checkClicked;
        bindings.Add(new ActionDisposable(() => check.Click -= checkClicked));

        // ── 滑块 ────────────────────────────────────────────────
        var volumeText = MkText("volumeText");
        volumeText.BindMvu(
            TextBlock.TextProperty,
            Store,
            static model => model.Counter.Volume,
            static value => $"音量 {value:0}",
            bindings);

        var slider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            TickFrequency = 1,
            IsSnapToTickEnabled = true,
            Width = 280,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0)
        };
        slider.Name("volumeSlider");
        slider.BindMvu(Slider.ValueProperty, Store, static model => model.Counter.Volume, bindings);

        EventHandler<RangeBaseValueChangedEventArgs> volumeChanged = (_, _) =>
        {
            if (Math.Abs(slider.Value - Store.Model.Counter.Volume) >= 0.5)
                Store.TryDispatch(new DemoMsg.VolumeChanged(slider.Value));
        };
        slider.ValueChanged += volumeChanged;
        bindings.Add(new ActionDisposable(() => slider.ValueChanged -= volumeChanged));

        // ── 文本编辑 ────────────────────────────────────────────
        var nameInput = new TextBox { Width = 320 };
        nameInput.Name("nameInput");
        nameInput.PlaceholderText = "输入名称后回车提交";

        var edit = bindings.Add(MvuEditBinding<TextBox, DemoModel, DemoMsg>.Attach(
            nameInput,
            TextBox.TextProperty,
            Store,
            new EditChannelOptions<DemoModel, DemoMsg>
            {
                ReadModelText = static model => model.Form.Name,
                ReadModelRevision = static model => model.Form.NameRevision,
                CreateEditMessage = static (text, revision) => new DemoMsg.NameEdited(text, revision),
                ReadControlText = static () => null,
                WriteControl = static _ => { },
                CoalesceKey = "name"
            }));

        EventHandler<KeyEventArgs> nameKeyDown = (_, e) =>
        {
            if (e.Key != Key.Enter)
                return;

            edit.Flush();
            Store.TryDispatch(new DemoMsg.NameCommitted());
            e.Handled = true;
        };
        nameInput.KeyDown += nameKeyDown;
        bindings.Add(new ActionDisposable(() => nameInput.KeyDown -= nameKeyDown));

        var nameEcho = MkText("nameEcho");
        nameEcho.BindMvu(
            TextBlock.TextProperty,
            Store,
            static model => model.Form.Name,
            static name => $"当前名称：{(string.IsNullOrEmpty(name) ? "(空)" : name)}",
            bindings);

        // ── 下拉与单选 ──────────────────────────────────────────
        var combo = new ComboBox
        {
            ItemsSource = new[] { "红", "绿", "蓝" },
            Width = 140,
            Margin = new Thickness(0, 0, 12, 0)
        };
        combo.Name("colorCombo");
        combo.BindMvu(
            SelectingItemsControl.SelectedItemProperty,
            Store,
            static model => model.Form.Color,
            static value => (object?)value,
            bindings);

        EventHandler<SelectionChangedEventArgs> colorChanged = (_, _) =>
        {
            if (combo.SelectedItem is string color && color != Store.Model.Form.Color)
                Store.TryDispatch(new DemoMsg.ColorChanged(color));
        };
        combo.SelectionChanged += colorChanged;
        bindings.Add(new ActionDisposable(() => combo.SelectionChanged -= colorChanged));

        var colorText = MkText("colorText");
        colorText.BindMvu(
            TextBlock.TextProperty,
            Store,
            static model => model.Form.Color,
            static color => $"颜色：{color}",
            bindings);

        var standard = new RadioButton { Content = "标准", GroupName = "demo-mode", Margin = new Thickness(0, 0, 12, 0) };
        standard.Name("modeStandard");
        standard.BindMvu(
            RadioButton.IsCheckedProperty,
            Store,
            static model => (bool?)(model.Form.Mode == "标准"),
            bindings);
        EventHandler<RoutedEventArgs> standardClicked = (_, _) =>
        {
            if (Store.Model.Form.Mode != "标准")
                Store.TryDispatch(new DemoMsg.ModeChanged("标准"));
        };
        standard.Click += standardClicked;
        bindings.Add(new ActionDisposable(() => standard.Click -= standardClicked));

        var strict = new RadioButton { Content = "严格", GroupName = "demo-mode" };
        strict.Name("modeStrict");
        strict.BindMvu(
            RadioButton.IsCheckedProperty,
            Store,
            static model => (bool?)(model.Form.Mode == "严格"),
            bindings);
        EventHandler<RoutedEventArgs> strictClicked = (_, _) =>
        {
            if (Store.Model.Form.Mode != "严格")
                Store.TryDispatch(new DemoMsg.ModeChanged("严格"));
        };
        strict.Click += strictClicked;
        bindings.Add(new ActionDisposable(() => strict.Click -= strictClicked));

        var modeText = MkText("modeText");
        modeText.BindMvu(
            TextBlock.TextProperty,
            Store,
            static model => model.Form.Mode,
            static mode => $"模式：{mode}",
            bindings);

        var content = new StackPanel
        {
            Children =
            {
                Card("计数（按钮驱动，状态回流到文本）", counterRow),
                Card("勾选（Click 事件派发消息，IsChecked 由状态投影）", check),
                Card("滑块（原生 ValueChanged 派发消息）", Row(slider, volumeText)),
                Card("文本编辑（版本化回执 + 回车提交）", new StackPanel
                {
                    Children = { Row(nameInput, nameEcho) }
                }),
                Card("下拉与单选", new StackPanel
                {
                    Children =
                    {
                        Row(combo, colorText),
                        Row(standard, strict, modeText)
                    }
                })
            }
        };

        return TabScroll(content);
    }
}
