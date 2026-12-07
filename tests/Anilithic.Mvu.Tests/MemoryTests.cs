namespace Anilithic.Mvu.Tests;

/// <summary>突发流量后的内存保留检查：队列与调度器在排空后应释放过大容量。</summary>
public sealed class MemoryTests
{
    [Fact]
    public void MessageQueueCapacityIsTrimmedAfterDrain()
    {
        using var harness = new TestHarness(new StoreOptions { MessageCapacity = 50_000 });

        for (int i = 0; i < 20_000; i++)
            Assert.Equal(DispatchResult.Accepted, harness.Store.TryDispatch(CounterMsg.Once));

        int peakCapacity = harness.Store.Metrics.QueueCapacity;
        Assert.True(peakCapacity >= 20_000, $"queue capacity={peakCapacity}");

        harness.Pump();

        StoreMetrics metrics = harness.Store.Metrics;
        Assert.Equal(0, metrics.QueueLength);
        Assert.InRange(metrics.QueueCapacity, 0, 64);
        Assert.Equal(20_000, harness.Store.Model.Count);
    }

    [Fact]
    public void MessageQueueCapacityIsTrimmedOnStop()
    {
        var harness = new TestHarness(new StoreOptions { MessageCapacity = 50_000 });

        for (int i = 0; i < 20_000; i++)
            harness.Store.TryDispatch(CounterMsg.Once);

        Assert.True(harness.Store.Metrics.QueueCapacity >= 20_000);

        harness.Store.Stop();

        Assert.Equal(0, harness.Store.Metrics.QueueLength);
        Assert.InRange(harness.Store.Metrics.QueueCapacity, 0, 64);
        harness.Dispose();
    }

    [Fact]
    public void SchedulerReleasesQueueCapacityAfterBurst()
    {
        var context = new Testing.ManualExecutionContext();
        using var scheduler = new UiWorkScheduler(context);

        for (int i = 0; i < 50_000; i++)
            Assert.True(scheduler.Post(static () => true));

        context.RunPending();

        Assert.Equal(0, scheduler.PendingWorkItems);
        Assert.Equal(0, scheduler.PeakPendingWorkItems);
        Assert.Equal(50_000, scheduler.CompletedWorkItems);
    }

    [Fact]
    public void CapacityMetricReflectsBoundedQueue()
    {
        using var harness = new TestHarness(new StoreOptions { MessageCapacity = 128 });

        for (int i = 0; i < 128; i++)
            harness.Store.TryDispatch(CounterMsg.Once);

        Assert.Equal(DispatchResult.Overloaded, harness.Store.TryDispatch(CounterMsg.Once));
        Assert.Equal(128, harness.Store.Metrics.QueueLength);
        Assert.True(harness.Store.Metrics.QueueCapacity >= 128);
        Assert.True(harness.Store.Metrics.QueueCapacity <= 256);
    }
}
