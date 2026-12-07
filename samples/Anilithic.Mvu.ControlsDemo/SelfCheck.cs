using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Anilithic.Mvu.Testing;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Anilithic.Mvu.ControlsDemo;

/// <summary>
/// 进程内 AOT 冒烟检查：在真实 Avalonia 平台上构建演示视图、驱动控件、验证状态回流并渲染截图。
/// 用于验证 Native AOT 发布产物（没有 MCP 检查器的 Release 构建）是否仍然可用。
/// </summary>
internal static class SelfCheck
{
    private static int _passed;
    private static int _failed;
    private static ManualExecutionContext? _context;

    public static int Run()
    {
        Console.WriteLine("Anilithic.Mvu ControlsDemo — AOT self-check");
        Console.WriteLine($"Runtime: {RuntimeInformation.FrameworkDescription}");
        Console.WriteLine($"Dynamic code supported: {RuntimeFeature.IsDynamicCodeSupported}");
        Console.WriteLine();

        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace()
            .SetupWithoutStarting();

        var context = new ManualExecutionContext();
        _context = context;

        using var supervisor = new EffectSupervisor();
        var store = new Store<DemoModel, DemoMsg>(
            DemoModel.Empty,
            DemoUpdate.Apply,
            context,
            onError: fault => Console.Error.WriteLine(fault),
            effectSupervisor: supervisor);

        var view = new DemoView(store);
        var window = new Window
        {
            Title = "AOT self-check",
            Width = 1000,
            Height = 780,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Position = new PixelPoint(-4000, -4000),
            Content = view
        };

        try
        {
            window.Show();
            Pump();

            RunInteractionChecks(store, view);

            Check("theme switches to light", () =>
            {
                Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
                Pump();
                return Application.Current.ActualThemeVariant == ThemeVariant.Light;
            });

            Check("theme switches back to dark", () =>
            {
                Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
                Pump();
                return Application.Current.ActualThemeVariant == ThemeVariant.Dark;
            });

            Check("skia rendering produces a screenshot", () => RenderScreenshot(window));
        }
        finally
        {
            view.Dispose();
            store.Stop();
            window.Close();
        }

        Console.WriteLine();
        Console.WriteLine($"Checks: {_passed + _failed}  passed: {_passed}  failed: {_failed}");
        return _failed == 0 ? 0 : 1;
    }

    private static void RunInteractionChecks(Store<DemoModel, DemoMsg> store, DemoView view)
    {
        T Find<T>(string name)
            where T : Control =>
            view.GetVisualDescendants().OfType<T>().FirstOrDefault(control => control.Name == name)
            ?? throw new InvalidOperationException($"找不到控件 '{name}'。");

        void Click(Button button)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
        }

        string TextOf(string name) => Find<TextBlock>(name).Text ?? "";

        Check("counter starts at zero", () => TextOf("countText") == "0");

        Click(Find<Button>("incrementButton"));
        Check("button click increments the model", () => TextOf("countText") == "1" && store.Model.Counter.Count == 1);

        Click(Find<Button>("decrementButton"));
        Check("second button decrements the model", () => TextOf("countText") == "0");

        CheckBox toggle = Find<CheckBox>("toggleCheck");
        toggle.IsChecked = true;
        Click(toggle);
        Check("checkbox toggles through the model", () => store.Model.Counter.IsChecked);
        Check("status line reflects the action", () => TextOf("statusText").Contains("勾选"));

        TextBox nameInput = Find<TextBox>("nameInput");
        nameInput.Text = "Alice";
        Pump();
        Check("text edit reaches the model", () => store.Model.Form.Name == "Alice");
        Check("text projection writes back", () => TextOf("nameEcho").Contains("Alice"));

        nameInput.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        Pump();
        Check("Enter raises the commit message", () => TextOf("statusText").Contains("回车提交：Alice"));

        ComboBox color = Find<ComboBox>("colorCombo");
        color.SelectedItem = "蓝";
        Pump();
        Check("combo selection reaches the model", () => store.Model.Form.Color == "蓝");
        Check("combo projection writes back", () => TextOf("colorText").Contains("蓝"));

        RadioButton strict = Find<RadioButton>("modeStrict");
        strict.IsChecked = true;
        Click(strict);
        Check("radio selection reaches the model", () => store.Model.Form.Mode == "严格");

        Slider slider = Find<Slider>("volumeSlider");
        slider.Value = 80;
        Pump();
        Check("slider value reaches the model", () => Math.Abs(store.Model.Counter.Volume - 80) < 0.5);
        Check("slider projection writes back", () => TextOf("volumeText").Contains("80"));

        // ── 列表、展开与浮层 ────────────────────────────────────
        store.TryDispatch(new DemoMsg.TabChanged(1));
        Pump();

        Click(Find<Button>("addItemButton"));
        Check("list add appends an item",
            () => store.Model.List.Items.Length == 3 && TextOf("listCountText").Contains("3"));

        ListBox list = Find<ListBox>("itemsList");
        list.SelectedIndex = 0;
        Pump();
        Check("list selection is reported by business key",
            () => store.Model.List.SelectedId == store.Model.List.Items[0].Id);

        Click(Find<Button>("renameButton"));
        Check("list rename replaces content", () => TextOf("firstTitleText").Contains("重命名条目"));

        Click(Find<Button>("removeItemButton"));
        Check("list remove deletes the selected item", () => store.Model.List.Items.Length == 2);

        Click(Find<Button>("shuffleButton"));
        Check("list rotation keeps the count", () => store.Model.List.Items.Length == 2);

        Expander expander = Find<Expander>("advancedExpander");
        expander.IsExpanded = true;
        Pump();
        Check("expander state is model driven",
            () => store.Model.Layout.ShowAdvanced && expander.IsExpanded);

        Popup popup = Find<Popup>("demoPopup");
        Click(Find<Button>("popupButton"));
        bool opened = popup.IsOpen && store.Model.Layout.ShowPopup;
        Click(Find<Button>("popupButton"));
        Check("popup opens and closes through state",
            () => opened && !popup.IsOpen && !store.Model.Layout.ShowPopup);

        // ── 指针与手势状态 ──────────────────────────────────────
        store.TryDispatch(new DemoMsg.TabChanged(2));
        Pump();

        store.TryDispatch(new DemoMsg.DragMoved(120, 90));
        Pump();
        Check("drag state projects into the pad", () => TextOf("dragText").Contains("(120,90)"));

        store.TryDispatch(new DemoMsg.DoubleClicked());
        Pump();
        Check("double click is recorded", () => TextOf("doubleClickText").Contains("双击次数：1"));

        // ── 异步与容错 ──────────────────────────────────────────
        store.TryDispatch(new DemoMsg.TabChanged(3));
        Pump();

        Click(Find<Button>("loadButton"));
        Check("effect starts loading", () => TextOf("loadingText").Contains("加载中"));
        WaitFor(() => TextOf("workResultText").Contains("完成"), 4000);
        Check("async effect publishes a terminal message", () => TextOf("workResultText").Contains("完成"));

        Click(Find<Button>("slowLoadButton"));
        WaitFor(() => TextOf("errorText").Contains("Timeout"), 3000);
        Check("timeout terminal is surfaced", () => TextOf("errorText").Contains("Timeout"));

        Click(Find<Button>("failButton"));
        Pump();
        Check("business failure is rendered", () => TextOf("errorText").Contains("演示业务失败"));

        CheckBox breakBinding = Find<CheckBox>("breakBindingCheck");
        breakBinding.IsChecked = true;
        Click(breakBinding);
        Pump();
        Check("error boundary stops after one recovery", () => view.BoundaryState == ErrorBoundaryState.Failed);
        Check("failed binding keeps its last value", () => TextOf("boundValueText").Contains("就绪"));

        Click(Find<Button>("retryBoundaryButton"));
        WaitFor(() => view.BoundaryState == ErrorBoundaryState.Healthy, 2000);
        Check("user retry recovers the boundary", () => view.BoundaryState == ErrorBoundaryState.Healthy);

        // ── 布局 ────────────────────────────────────────────────
        store.TryDispatch(new DemoMsg.TabChanged(4));
        Pump();

        Click(Find<Button>("widenButton"));
        Check("model-driven width applies", () => Math.Abs(Find<Border>("layoutLeft").Width - 320) < 1);

        Click(Find<Button>("toggleDetailsButton"));
        Check("hidden region is collapsed", () => !Find<StackPanel>("layoutRight").IsVisible);
    }

    private static void WaitFor(Func<bool> condition, int timeoutMs)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTimeOffset.UtcNow > deadline)
                return;

            Pump();
            Thread.Sleep(10);
        }
    }

    private static bool RenderScreenshot(Window window)
    {
        try
        {
            var bitmap = new RenderTargetBitmap(new PixelSize(1000, 780), new Vector(96, 96));
            bitmap.Render(window);

            string path = Path.Combine(AppContext.BaseDirectory, "aot-self-check.png");
#pragma warning disable CS0618 // RenderTargetBitmap 的旧 Save 重载在 Avalonia 12 中仍可用。
            bitmap.Save(path);
#pragma warning restore CS0618

            long length = new FileInfo(path).Length;
            Console.WriteLine($"Screenshot: {path} ({length} bytes)");
            return length > 5000;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Screenshot failed: {ex}");
            return false;
        }
    }

    private static void Pump()
    {
        _context!.RunPending();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Check(string name, Func<bool> condition)
    {
        bool passed;
        string detail = "";

        try
        {
            passed = condition();
        }
        catch (Exception ex)
        {
            passed = false;
            detail = " :: " + ex.GetType().Name + ": " + ex.Message;
        }

        if (passed)
        {
            _passed++;
            Console.WriteLine("PASS  " + name);
        }
        else
        {
            _failed++;
            Console.WriteLine("FAIL  " + name + detail);
        }
    }
}
