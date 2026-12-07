using Xunit;

// Avalonia headless 测试共享同一个 UI 线程与 Dispatcher，串行执行避免共享状态相互干扰。
[assembly: CollectionBehavior(DisableTestParallelization = true)]
