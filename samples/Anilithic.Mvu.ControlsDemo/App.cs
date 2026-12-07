using System.Diagnostics;
using Anilithic.Mvu.Avalonia;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

#if DEBUG
using Declarative.Avalonia.AgentTools;
#endif

namespace Anilithic.Mvu.ControlsDemo;

/// <summary>演示应用：装配 Store、共享 UI 预算与（Debug 下的）Agent 检查器状态。</summary>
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
        {
            // Console 输出会被 AgentTools 的日志缓冲捕获，可从 get_logs 读取。
            string message = fault.Exception is null
                ? fault.ToString()
                : fault + Environment.NewLine + fault.Exception;

            Trace.WriteLine(message);
            Console.Error.WriteLine(message);
        };

#if DEBUG
        // 演示进程保持存活：运行时异常仍由 AgentTools 的 RuntimeErrorSink 记录到 get_errors。
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Trace.WriteLine($"UI 未处理异常：{e.Exception}");
            e.Handled = true;
        };
#endif

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new Window
            {
                Title = "Anilithic.Mvu 控件演示",
                Width = 1000,
                Height = 780,
                MinWidth = 640,
                MinHeight = 520
            };

            UiWorkScheduler scheduler = AvaloniaUiWork.For(window);

            var store = new Store<DemoModel, DemoMsg>(
                DemoModel.Empty,
                DemoUpdate.Apply,
                new DispatcherAdapter(),
                onError: fault => Trace.WriteLine(fault),
                effectSupervisor: _effects,
                options: new StoreOptions { Scheduler = scheduler });

            var view = new DemoView(store);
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

#if DEBUG
            AgentConnectionMonitor.StatusChanged += (_, e) =>
            {
                window.Title = e.IsConnected
                    ? "🟢 Agent 已连接 · Anilithic.Mvu 控件演示"
                    : "Anilithic.Mvu 控件演示";

                view.SetAgentStatus(e.IsConnected
                    ? $"Agent 工具：已连接（请求 {e.RequestCount}）"
                    : "Agent 工具：等待 MCP 客户端（127.0.0.1:5599）");
            };
#endif
        }

        base.OnFrameworkInitializationCompleted();
    }
}
