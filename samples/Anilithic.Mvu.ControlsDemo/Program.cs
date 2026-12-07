using System.Diagnostics;
using System.Text;
using Anilithic.Mvu.ControlsDemo;
using Avalonia;

#if DEBUG
using Declarative.Avalonia.AgentTools;
#endif

namespace Anilithic.Mvu.ControlsDemo;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
#if DEBUG
        // Debug 下把 Trace 输出（含 AgentTools 启动信息与框架日志）落到文件，便于排查 MCP 端点。
        var logWriter = new StreamWriter(
            Path.Combine(AppContext.BaseDirectory, "agent-tools.log"), append: false, Encoding.UTF8)
        {
            AutoFlush = true
        };
        Trace.Listeners.Add(new TextWriterTraceListener(logWriter)
        {
            TraceOutputOptions = TraceOptions.Timestamp
        });
        Trace.AutoFlush = true;

        TaskScheduler.UnobservedTaskException += (_, e) =>
            Trace.WriteLine($"未观察的任务异常：{e.Exception}");

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Trace.WriteLine($"进程级未处理异常：{e.ExceptionObject}");
#endif

        if (args.Any(argument => string.Equals(argument, "--self-check", StringComparison.OrdinalIgnoreCase)))
            return SelfCheck.Run();

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        AppBuilder builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

#if DEBUG
        // Debug 专用：进程内 MCP 检查器，提供截图、控件树、布局审计与真实输入驱动。
        builder = builder.UseAgentInspector(options =>
        {
            options.Port = 5599;
            options.EnableInteraction = true;
            options.EnableSourceTagging = true;
            options.CaptureLogs = true;
            options.CaptureConsole = true;
        });
#endif

        return builder;
    }
}

