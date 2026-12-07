using System.Collections.Concurrent;
using Anilithic.Mvu.Diagnostics;

namespace Anilithic.Mvu.Tests;

/// <summary>
/// 并发、过载与资源回收压力检查：验证消息循环在跨线程投递、停止竞态、Effect 洪水与诊断过载下
/// 保持文档约定的不变量（串行处理、额度回收、有界诊断、无丢失）。
/// </summary>
public sealed class StressTests
{
    [Fact(Timeout = 120_000)]
    public async Task ConcurrentDispatchProcessesEveryMessage()
    {
        using var harness = new TestHarness(new StoreOptions { MessageCapacity = 8192 });
        const int workers = 8;
        const int perWorker = 3000;
        int total = workers * perWorker;

        using var start = new ManualResetEventSlim(false);

        Task[] tasks = [.. Enumerable.Range(0, workers).Select(_ => Task.Run(() =>
        {
            start.Wait();
            for (int i = 0; i < perWorker; i++)
            {
                while (harness.Store.TryDispatch(new CounterMsg.Increment(1)) == DispatchResult.Overloaded)
                    Thread.Yield();
            }
        }))];

        start.Set();

        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(60);
        while (harness.Store.Model.Count < total && DateTimeOffset.UtcNow < deadline)
        {
            harness.Pump(8192);
            AssertInvariants(harness.Store, 8192);
        }

        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(true);

        while (harness.Store.Model.Count < total && DateTimeOffset.UtcNow < deadline)
            harness.Pump(8192);

        Assert.Equal(total, harness.Store.Model.Count);
        Assert.Equal(0, harness.Store.Metrics.QueueLength);
        Assert.Equal(0, harness.Store.Metrics.AcceptedOperations);
    }

    [Fact(Timeout = 120_000)]
    public void StopDuringConcurrentDispatchIsConsistent()
    {
        using var harness = new TestHarness(new StoreOptions { MessageCapacity = 4096 });
        using var stopPump = new CancellationTokenSource();

        Task pumpTask = Task.Run(() =>
        {
            while (!stopPump.IsCancellationRequested)
                harness.Pump(512);
        });

        Task[] producers = [.. Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            while (!stopPump.IsCancellationRequested)
            {
                if (harness.Store.TryDispatch(new CounterMsg.Increment(1)) == DispatchResult.Closed)
                    return;
            }
        }))];

        Thread.Sleep(300);
        harness.Store.Stop();
        stopPump.Cancel();

        Assert.True(Task.WaitAll(producers, TimeSpan.FromSeconds(10)), "producers 未在预算内退出");
        pumpTask.Wait(TimeSpan.FromSeconds(10));

        Assert.True(harness.Store.IsClosed);
        Assert.Equal(DispatchResult.Closed, harness.Store.TryDispatch(new CounterMsg.Increment(1)));

        int settled = harness.Store.Model.Count;
        harness.Pump();
        Assert.Equal(settled, harness.Store.Model.Count);
        Assert.Equal(0, harness.Store.Metrics.QueueLength);
    }

    [Fact]
    public void SynchronousEffectChurnReturnsQuotaCountersToZero()
    {
        using var supervisor = new EffectSupervisor();
        using var harness = new TestHarness(supervisor: supervisor);

        EffectRequest<CounterMsg> request = TestHarness.Immediate("ok");

        for (int i = 0; i < 5000; i++)
        {
            DispatchResult result = harness.Store.TryDispatch(new CounterMsg.RunEffect(request));
            if (result != DispatchResult.Accepted)
            {
                harness.Pump();
                result = harness.Store.TryDispatch(new CounterMsg.RunEffect(request));
            }

            Assert.Equal(DispatchResult.Accepted, result);
            harness.Pump();
        }

        StoreMetrics metrics = harness.Store.Metrics;
        Assert.Equal(0, metrics.ActiveEffects);
        Assert.Equal(0, metrics.PendingEffects);
        Assert.Equal(0, metrics.AcceptedOperations);
        Assert.Equal(0, metrics.TerminalReservations);
        Assert.Equal(0, metrics.CancelledNotExited);
        Assert.Equal(0, supervisor.ActiveEffects);
        Assert.Equal(0, supervisor.CancelledNotExited);
    }

    [Fact(Timeout = 120_000)]
    public async Task TimeoutFloodPublishesOncePerOperationAndRecoversQuotas()
    {
        using var supervisor = new EffectSupervisor(16);
        using var harness = new TestHarness(
            new StoreOptions
            {
                MaxActiveEffects = 8,
                MaxPendingEffects = 64,
                MaxAcceptedOperations = 100,
                MaxTerminalReservations = 120
            },
            supervisor);

        int timeouts = 0;
        using IDisposable subscription = harness.Store.Subscribe(model =>
        {
            if (model.LastFailureCode == "timeout")
                Interlocked.Increment(ref timeouts);
        });

        var completions = new List<TaskCompletionSource<CounterMsg>>();
        const int operations = 60;

        for (int i = 0; i < operations; i++)
        {
            EffectRequest<CounterMsg> request = TestHarness.Effect(
                async cancellationToken =>
                {
                    // 只响应取消：超时后物理任务退出，释放活动额度。
                    await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
                    return new CounterMsg.Completed("unreachable");
                },
                timeout: TimeSpan.FromMilliseconds(20));

            while (true)
            {
                DispatchResult result = harness.Store.TryDispatch(new CounterMsg.RunEffect(request));
                harness.Pump();

                if (result == DispatchResult.Accepted)
                    break;

                await Task.Delay(20).ConfigureAwait(true);
            }
        }

        try
        {
            await harness.WaitAndPumpAsync(
                () => Volatile.Read(ref timeouts) >= operations,
                "全部操作超时",
                20_000).ConfigureAwait(true);
        }
        catch (TimeoutException)
        {
            StoreMetrics current = harness.Store.Metrics;
            throw new InvalidOperationException(
                $"diagnostics: timeouts={Volatile.Read(ref timeouts)}, last='{harness.Store.Model.LastFailureCode}', " +
                $"active={current.ActiveEffects}, pending={current.PendingEffects}, accepted={current.AcceptedOperations}, " +
                $"started={current.TotalEffectsStarted}, rejected={current.TotalEffectRejections}, " +
                $"overloaded={current.TotalOverloaded}, maxAccepted={harness.Store.Options.MaxAcceptedOperations}, " +
                $"maxPending={harness.Store.Options.MaxPendingEffects}, maxActive={harness.Store.Options.MaxActiveEffects}, " +
                $"supervisor={supervisor.ActiveEffects}");
        }

        Assert.Equal(operations, Volatile.Read(ref timeouts));
        Assert.Equal(0, harness.Store.Metrics.TotalEffectRejections);

        Assert.Equal(operations, Volatile.Read(ref timeouts));

        await harness.WaitAndPumpAsync(
            () => harness.Store.Metrics.ActiveEffects == 0 && harness.Store.Metrics.AcceptedOperations == 0,
            "物理任务退出",
            20_000).ConfigureAwait(true);

        StoreMetrics metrics = harness.Store.Metrics;
        Assert.Equal(0, metrics.ActiveEffects);
        Assert.Equal(0, metrics.PendingEffects);
        Assert.Equal(0, metrics.AcceptedOperations);
        Assert.Equal(0, metrics.TerminalReservations);
        Assert.Equal(0, metrics.CancelledNotExited);
        Assert.Equal(0, supervisor.ActiveEffects);
    }

    [Fact(Timeout = 60_000)]
    public async Task SubscriptionChurnDoesNotLeakOrThrow()
    {
        using var harness = new TestHarness();
        using var cancellation = new CancellationTokenSource();

        Task[] churn = [.. Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            while (!cancellation.IsCancellationRequested)
            {
                using IDisposable subscription = harness.Store.Subscribe(static _ => { });
                Thread.SpinWait(50);
            }
        }))];

        for (int i = 0; i < 2000; i++)
        {
            harness.Store.TryDispatch(harness.Store.Model.Count < 1000 ? CounterMsg.Once : new CounterMsg.Increment(0));
            harness.Pump();
        }

        cancellation.Cancel();
        await Task.WhenAll(churn).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(true);

        Assert.Equal(0, harness.Store.Metrics.ActiveSubscriptions);
    }

    [Fact]
    public void ReentrantDispatchFromSubscriberKeepsUp()
    {
        using var harness = new TestHarness();
        const int target = 2000;

        using IDisposable subscription = harness.Store.Subscribe(model =>
        {
            if (model.Count < target)
                harness.Store.TryDispatch(CounterMsg.Once);
        });

        harness.Pump();

        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(20);
        while (harness.Store.Model.Count < target && DateTimeOffset.UtcNow < deadline)
            harness.Pump();

        Assert.Equal(target, harness.Store.Model.Count);
        Assert.Equal(0, harness.Store.Metrics.QueueLength);
    }

    [Fact]
    public void DiagnosticFloodIsBoundedAndStoreRemainsUsable()
    {
        using var harness = new TestHarness(new StoreOptions
        {
            MessageCapacity = 4096,
            DiagnosticCapacity = 8
        });

        for (int i = 0; i < 500; i++)
            harness.Store.TryDispatch(new CounterMsg.ThrowUpdate());

        harness.Pump();

        StoreMetrics metrics = harness.Store.Metrics;
        Assert.True(metrics.TotalFaults >= 500, $"TotalFaults={metrics.TotalFaults}");
        Assert.True(metrics.TotalFaultsDropped > 0, "诊断缓冲未触发丢弃计数");
        Assert.False(harness.Store.IsFaulted);

        DispatchResult result = harness.Store.TryDispatch(CounterMsg.Once);
        harness.Pump();

        Assert.Equal(DispatchResult.Accepted, result);
        Assert.Equal(1, harness.Store.Model.Count);
    }

    [Fact]
    public void DisposedSchedulerFaultsStoreInsteadOfSilentlyStalling()
    {
        var context = new Testing.ManualExecutionContext();
        var scheduler = new UiWorkScheduler(context);
        using var store = new Store<CounterModel, CounterMsg>(
            CounterModel.Empty,
            CounterUpdate.Apply,
            context,
            options: new StoreOptions { Scheduler = scheduler });

        Assert.Equal(DispatchResult.Accepted, store.TryDispatch(CounterMsg.Once));

        scheduler.Dispose();

        Assert.True(store.IsFaulted);
        Assert.Equal(DispatchResult.DispatcherUnavailable, store.TryDispatch(CounterMsg.Once));
        Assert.Equal("SchedulerDisposed", store.LastFault!.Code);
    }

    [Fact]
    public void SchedulerRejectingWorkFaultsStore()
    {
        var context = new Testing.ManualExecutionContext { RejectPosts = true };
        var scheduler = new UiWorkScheduler(context);
        using var store = new Store<CounterModel, CounterMsg>(
            CounterModel.Empty,
            CounterUpdate.Apply,
            context,
            options: new StoreOptions { Scheduler = scheduler });

        Assert.Equal(DispatchResult.DispatcherUnavailable, store.TryDispatch(CounterMsg.Once));
        Assert.True(store.IsFaulted);
        Assert.Equal("SchedulerUnavailable", store.LastFault!.Code);

        scheduler.Dispose();
    }

    [Fact]
    public void LateCrossThreadStopDoesNotCommitInFlightMessage()
    {
        var context = new Testing.ManualExecutionContext();
        Store<CounterModel, CounterMsg>? store = null;
        store = new Store<CounterModel, CounterMsg>(
            CounterModel.Empty,
            (model, message) =>
            {
                // 模拟 Update 执行期间另一线程调用 Stop。
                if (message is CounterMsg.Increment)
                    store!.Stop();

                return CounterUpdate.Apply(model, message);
            },
            context);

        using (store)
        {
            store.TryDispatch(CounterMsg.Once);
            context.RunPending();

            Assert.True(store.IsClosed);
            Assert.Equal(0, store.Model.Count);
        }
    }

    private static void AssertInvariants(Store<CounterModel, CounterMsg> store, int capacity)
    {
        StoreMetrics metrics = store.Metrics;
        Assert.InRange(metrics.QueueLength, 0, capacity);
        Assert.InRange(metrics.AcceptedOperations, 0, 20);
        Assert.InRange(metrics.TerminalReservations, 0, 20);
        Assert.InRange(metrics.ActiveEffects + metrics.PendingEffects, 0, metrics.AcceptedOperations);
    }
}
