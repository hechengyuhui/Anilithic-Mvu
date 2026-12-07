using Anilithic.Mvu.Avalonia;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Anilithic.Mvu.ControlsDemo;

public sealed partial class DemoView
{
    private Control BuildWorkTab(BindingScope bindings)
    {
        ErrorBoundary boundary = _boundary
            ?? throw new InvalidOperationException("错误边界尚未创建。");

        var loadingText = MkText("loadingText");
        loadingText.BindMvu(
            TextBlock.TextProperty,
            Store,
            static model => model.Work.IsLoading,
            static loading => loading ? "加载中…" : "空闲",
            bindings);

        var progress = new ProgressBar { Width = 260, Height = 8, Minimum = 0, Maximum = 100 };
        progress.Name("loadProgress");
        progress.BindMvu(
            ProgressBar.IsIndeterminateProperty,
            Store,
            static model => model.Work.IsLoading,
            bindings);

        var resultText = MkText("workResultText");
        resultText.BindMvu(
            TextBlock.TextProperty,
            Store,
            static model => model.Work.Result,
            static result => result ?? "(尚无结果)",
            bindings);

        var timeoutText = MkText("timeoutNoteText");
        timeoutText.Foreground = Brushes.Gray;
        timeoutText.BindMvu(
            TextBlock.TextProperty,
            Store,
            static model => model.Work.TimeoutNote,
            static note => note ?? "未发起加载",
            bindings);

        var errorText = MkText("errorText");
        errorText.Foreground = Brushes.IndianRed;
        errorText.TextWrapping = TextWrapping.Wrap;
        errorText.BindMvu(
            TextBlock.TextProperty,
            Store,
            static model => model.Work.Error,
            static error => error ?? "",
            bindings);

        var requestText = MkText("requestIdText");
        requestText.BindMvu(
            TextBlock.TextProperty,
            Store,
            static model => model.Work.RequestId,
            static id => $"请求号：{id}",
            bindings);

        var boundaryStateText = MkText("boundaryStateText", "边界：Healthy");
        _boundaryStateText = boundaryStateText;

        Action<ErrorBoundaryState> stateChanged = state =>
            boundaryStateText.Text = $"边界：{state}";
        boundary.StateChanged += stateChanged;
        bindings.Add(new ActionDisposable(() => boundary.StateChanged -= stateChanged));

        var boundValueText = MkText("boundValueText");
        boundValueText.FontSize = 18;
        boundValueText.BindMvu(
            TextBlock.TextProperty,
            Store,
            static model => model.Work.BreakBinding
                ? throw new InvalidOperationException("演示：状态投影失败（用于验证局部错误边界）。")
                : model.Work.IsLoading ? "加载中…" : "就绪",
            bindings,
            boundary: boundary);

        var breakBinding = new CheckBox
        {
            Content = "破坏值绑定（投影抛异常，观察边界恢复一次后进入 Failed）",
            Margin = new Thickness(0, 0, 0, 8)
        };
        breakBinding.Name("breakBindingCheck");
        breakBinding.BindMvu(
            CheckBox.IsCheckedProperty,
            Store,
            static model => (bool?)model.Work.BreakBinding,
            bindings);

        EventHandler<RoutedEventArgs> breakClicked = (_, _) =>
            Store.TryDispatch(new DemoMsg.BreakBindingToggled(breakBinding.IsChecked ?? false));
        breakBinding.Click += breakClicked;
        bindings.Add(new ActionDisposable(() => breakBinding.Click -= breakClicked));

        // 绑定从“破坏”恢复为“正常”时，如果边界已 Failed，则主动重试一次。
        bool previousBreak = Store.Model.Work.BreakBinding;
        bindings.Add(Store.Subscribe(model =>
        {
            bool current = model.Work.BreakBinding;
            if (previousBreak && !current && boundary.State == ErrorBoundaryState.Failed)
                boundary.TryRequestRecovery();

            previousBreak = current;
        }));

        var throwButton = MkButton("抛出运行时异常", "throwButton", static () =>
            throw new InvalidOperationException("演示：事件处理器中的运行时异常（应出现在 get_errors）。"),
            bindings);

        var content = new StackPanel
        {
            Children =
            {
                Card("异步 Effect（Latest + 请求号过滤 + 超时）", new StackPanel
                {
                    Children =
                    {
                        new WrapPanel
                        {
                            Children =
                            {
                                MkButton("加载（900 ms）", "loadButton",
                                    () => Store.TryDispatch(new DemoMsg.LoadRequested(false)), bindings),
                                MkButton("加载（慢速，超时 800 ms）", "slowLoadButton",
                                    () => Store.TryDispatch(new DemoMsg.LoadRequested(true)), bindings),
                                MkButton("业务失败", "failButton",
                                    () => Store.TryDispatch(new DemoMsg.FailBusiness()), bindings),
                                MkButton("清除错误", "clearErrorButton",
                                    () => Store.TryDispatch(new DemoMsg.ClearError()), bindings)
                            }
                        },
                        Row(progress, loadingText, requestText, timeoutText),
                        resultText,
                        errorText
                    }
                }),
                Card("局部错误边界（BindingScope + ErrorBoundary）", new StackPanel
                {
                    Children =
                    {
                        Row(boundValueText, boundaryStateText),
                        breakBinding,
                        new WrapPanel
                        {
                            Children =
                            {
                                MkButton("恢复绑定并重试", "retryBoundaryButton", () =>
                                {
                                    if (Store.Model.Work.BreakBinding)
                                        Store.TryDispatch(new DemoMsg.BreakBindingToggled(false));
                                    else
                                        boundary.TryRequestRecovery();
                                }, bindings),
                                throwButton
                            }
                        },
                        new TextBlock
                        {
                            Text = "“抛出运行时异常”会进入 AgentTools 的 get_errors；Demo 进程在 Debug 下保持存活。",
                            Foreground = Brushes.Gray,
                            TextWrapping = TextWrapping.Wrap
                        }
                    }
                })
            }
        };

        return TabScroll(content);
    }
}
