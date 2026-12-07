using Anilithic.Mvu.Avalonia;
using Anilithic.Mvu.Sample.Desktop.Search;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;

namespace Anilithic.Mvu.Sample.Desktop;

/// <summary>示例应用：装配应用级任务额度、窗口级 UI 工作预算与页面 Store。</summary>
public sealed class App : Application
{
    private readonly EffectSupervisor _effects = new();

    /// <inheritdoc />
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
    }

    /// <inheritdoc />
    public override void OnFrameworkInitializationCompleted()
    {
        MvuAvaloniaDiagnostics.FaultHandler = fault =>
            System.Diagnostics.Trace.WriteLine(fault);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new Window
            {
                Title = "Anilithic.Mvu 示例：搜索",
                Width = 780,
                Height = 640
            };

            UiWorkScheduler scheduler = AvaloniaUiWork.For(window);

            Store<SearchModel, SearchMsg> store = SearchFeature.CreateStore(
                new FakeSearchService(),
                scheduler,
                _effects,
                onError: fault => System.Diagnostics.Trace.WriteLine(fault));

            var view = new SearchView(store);
            window.Content = view;

            window.Closed += (_, _) =>
            {
                try
                {
                    view.Dispose();
                }
                finally
                {
                    store.Stop();
                    AvaloniaUiWork.Release(window);
                }
            };

            desktop.MainWindow = window;
            desktop.Exit += (_, _) => _effects.Dispose();

            // 页面绑定完成后发送初始化请求句柄（示例直接触发一次搜索）。
            store.TryDispatch(SearchMsg.SearchRequested.Instance);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
