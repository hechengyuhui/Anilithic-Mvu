using System.Collections.Concurrent;
using Anilithic.Mvu.Diagnostics;

namespace Anilithic.Mvu.Tests;

public sealed class EffectLifecycleTests
{
    [Fact]
    public void SynchronousEffectPublishesTerminalInSamePump()
    {
        using var harness = new TestHarness();

        harness.Send(new CounterMsg.RunEffect(TestHarness.Immediate("sync")));

        Assert.Equal("sync", harness.Store.Model.LastResult);
        Assert.Equal(1, harness.Store.Model.EffectStarts);
        Assert.Equal(1, harness.Store.Metrics.TotalEffectsStarted);
    }

    [Fact]
    public async Task AsyncEffectPublishesTerminalAfterCompletion()
    {
        using var harness = new TestHarness();
        var completion = new TaskCompletionSource<CounterMsg>(TaskCreationOptions.RunContinuationsAsynchronously);

        harness.Send(new CounterMsg.RunEffect(TestHarness.Effect(_ => completion.Task)));
        Assert.Null(harness.Store.Model.LastResult);

        completion.SetResult(new CounterMsg.Completed("async"));
        await harness.WaitAndPumpAsync(() => harness.Store.Model.LastResult == "async", "异步终态");

        Assert.Equal(0, harness.Store.Metrics.ActiveEffects);
    }

    [Fact]
    public void FailedEffectMapsBusinessFailure()
    {
        using var harness = new TestHarness();

        harness.Send(new CounterMsg.RunEffect(TestHarness.Effect(
            _ => Task.FromException<CounterMsg>(new InvalidDataException("bad data")))));

        Assert.Equal("invalid-data", harness.Store.Model.LastFailureCode);
        Assert.Equal(1, harness.Store.Metrics.TotalEffectFailures);
        Assert.Empty(harness.Faults);
    }

    [Fact]
    public void UnexpectedExceptionIsReportedToDiagnostics()
    {
        using var harness = new TestHarness();

        harness.Send(new CounterMsg.RunEffect(TestHarness.Effect(
            _ => Task.FromException<CounterMsg>(new DivideByZeroException()))));

        Assert.Equal("unexpected", harness.Store.Model.LastFailureCode);
        Assert.Contains(harness.Faults, fault => fault.Code == "EffectFailed");
    }

    [Fact]
    public void SynchronousThrowIsMappedWithoutUnobservedException()
    {
        using var harness = new TestHarness();

        harness.Send(new CounterMsg.RunEffect(TestHarness.Effect(
            _ => throw new TimeoutException("late"))));

        Assert.Equal("timeout", harness.Store.Model.LastFailureCode);
    }

    [Fact]
    public async Task FailureMapperExceptionDoesNotCorruptStore()
    {
        using var harness = new TestHarness();

        var request = TestHarness.Effect(
            _ => Task.FromException<CounterMsg>(new InvalidDataException()),
            failed: _ => throw new InvalidOperationException("mapper"));

        harness.Send(new CounterMsg.RunEffect(request));
        await harness.WaitAndPumpAsync(
            () => harness.Faults.Any(fault => fault.Code == "FailedMappingThrew"),
            "映射失败诊断");

        Assert.Null(harness.Store.Model.LastFailureCode);
        Assert.False(harness.Store.IsFaulted);
    }

    [Fact]
    public async Task TimeoutPublishesOnceWhilePhysicalTaskIsStillObserved()
    {
        using var harness = new TestHarness();
        var never = new TaskCompletionSource<CounterMsg>(TaskCreationOptions.RunContinuationsAsynchronously);

        try
        {
            var request = TestHarness.Effect(
                _ => never.Task,
                timeout: TimeSpan.FromMilliseconds(40));

            harness.Send(new CounterMsg.RunEffect(request));
            await harness.WaitAndPumpAsync(
                () => harness.Store.Model.LastFailureCode == "timeout",
                "超时终态");

            Assert.True(harness.Store.Metrics.CancelledNotExited >= 1);
        }
        finally
        {
            never.TrySetResult(new CounterMsg.Completed("late"));
        }

        await harness.WaitAndPumpAsync(
            () => harness.Store.Metrics.ActiveEffects == 0,
            "物理任务退出");

        // 超时终态只发布一次，迟到的成功结果被忽略。
        Assert.Equal("timeout", harness.Store.Model.LastFailureCode);
        Assert.Null(harness.Store.Model.LastResult);
    }

    [Fact]
    public async Task LatestReplacesRunningPredecessor()
    {
        using var harness = new TestHarness();
        var first = new TaskCompletionSource<CounterMsg>(TaskCreationOptions.RunContinuationsAsynchronously);

        var blocking = TestHarness.Effect(
            async cancellationToken =>
            {
                try
                {
                    await first.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                    return new CounterMsg.Completed("first");
                }
                catch (OperationCanceledException)
                {
                    return new CounterMsg.Cancelled(CancellationReason.User);
                }
            },
            key: "search",
            mode: EffectMode.Latest);

        harness.Send(new CounterMsg.RunEffect(blocking));
        harness.Send(new CounterMsg.RunEffect(TestHarness.Immediate("second", key: "search", mode: EffectMode.Latest)));

        await harness.WaitAndPumpAsync(
            () => harness.Store.Model.LastResult == "second",
            "第二次请求终态");

        first.TrySetResult(new CounterMsg.Completed("late"));
        await harness.WaitAndPumpAsync(() => harness.Store.Metrics.ActiveEffects == 0, "旧任务退出");

        // 旧请求的取消终态被作废：只有新请求写入结果。
        Assert.Equal("second", harness.Store.Model.LastResult);
        Assert.Null(harness.Store.Model.LastCancellationReason);
        Assert.Equal(2, harness.Store.Model.EffectStarts);
    }

    [Fact]
    public async Task SerialKeepsPerKeyStartOrder()
    {
        using var harness = new TestHarness();
        var started = new ConcurrentQueue<string>();
        var first = new TaskCompletionSource<CounterMsg>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<CounterMsg>(TaskCreationOptions.RunContinuationsAsynchronously);

        harness.Send(new CounterMsg.RunEffect(TestHarness.Effect(
            _ =>
            {
                started.Enqueue("first");
                return first.Task;
            },
            key: "write",
            mode: EffectMode.Serial)));

        harness.Send(new CounterMsg.RunEffect(TestHarness.Effect(
            _ =>
            {
                started.Enqueue("second");
                return second.Task;
            },
            key: "write",
            mode: EffectMode.Serial)));

        Assert.Equal(["first"], started);

        first.SetResult(new CounterMsg.Completed("one"));
        await harness.WaitAndPumpAsync(() => started.Count == 2, "第二次写入启动");

        second.SetResult(new CounterMsg.Completed("two"));
        await harness.WaitAndPumpAsync(() => harness.Store.Model.LastResult == "two", "第二次写入终态");

        Assert.Equal(["first", "second"], started);
    }

    [Fact]
    public async Task ApplicationSupervisorBudgetLeavesEffectPending()
    {
        using var supervisor = new EffectSupervisor(2);
        using var harness = new TestHarness(
            new StoreOptions { MaxActiveEffects = 4, MaxPendingEffects = 8 },
            supervisor);

        var started = new ConcurrentQueue<string>();
        var blocked = new List<TaskCompletionSource<CounterMsg>>();
        for (int i = 0; i < 3; i++)
        {
            var completion = new TaskCompletionSource<CounterMsg>(TaskCreationOptions.RunContinuationsAsynchronously);
            blocked.Add(completion);
            string name = $"effect-{i}";

            harness.Send(new CounterMsg.RunEffect(TestHarness.Effect(
                _ =>
                {
                    started.Enqueue(name);
                    return completion.Task;
                })));
        }

        Assert.Equal(2, started.Count);
        Assert.Equal(2, supervisor.ActiveEffects);

        blocked[0].SetResult(new CounterMsg.Completed("first"));
        await harness.WaitAndPumpAsync(() => started.Count == 3, "第三个任务启动");

        Assert.Equal(2, supervisor.ActiveEffects);

        foreach (TaskCompletionSource<CounterMsg> completion in blocked)
            completion.TrySetResult(new CounterMsg.Completed("done"));

        await harness.WaitAndPumpAsync(
            () => harness.Store.Metrics.PendingEffects == 0 && harness.Store.Metrics.ActiveEffects == 0,
            "全部任务退出");
    }

    [Fact]
    public void EffectIsRejectedWhenAcceptedOperationsAreExhausted()
    {
        using var harness = new TestHarness(new StoreOptions
        {
            MaxAcceptedOperations = 1,
            MaxPendingEffects = 16
        });

        var blocked = new TaskCompletionSource<CounterMsg>(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Send(new CounterMsg.RunEffect(TestHarness.Effect(_ => blocked.Task)));

        Assert.Equal(1, harness.Store.Model.EffectStarts);

        // 第一条转换已提交；第二条转换因额度不足保留旧 Model。
        harness.Send(new CounterMsg.RunEffect(TestHarness.Immediate("second")));

        Assert.Equal(1, harness.Store.Model.EffectStarts);
        Assert.Equal(1, harness.Store.Metrics.TotalEffectRejections);
        Assert.Contains(harness.Faults, fault => fault.Code == "EffectRejected");

        blocked.SetResult(new CounterMsg.Completed("first"));
    }

    [Fact]
    public async Task StopVoidsLateResults()
    {
        var harness = new TestHarness();
        var blocked = new TaskCompletionSource<CounterMsg>(TaskCreationOptions.RunContinuationsAsynchronously);

        harness.Send(new CounterMsg.RunEffect(TestHarness.Effect(_ => blocked.Task)));
        harness.Store.Stop();

        blocked.SetResult(new CounterMsg.Completed("late"));
        await TestHarness.WaitUntilAsync(() => harness.Store.Metrics.ActiveEffects == 0, "任务退出");
        harness.Pump();

        Assert.True(harness.Store.IsClosed);
        Assert.Null(harness.Store.Model.LastResult);
        harness.Dispose();
    }

    [Fact]
    public void EffectIsRejectedWhenTerminalReservationsAreExhausted()
    {
        using var harness = new TestHarness(new StoreOptions
        {
            MaxAcceptedOperations = 20,
            MaxPendingEffects = 16,
            MaxTerminalReservations = 1
        });

        var blocked = new TaskCompletionSource<CounterMsg>(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Send(new CounterMsg.RunEffect(TestHarness.Effect(_ => blocked.Task)));

        Assert.Equal(1, harness.Store.Metrics.TerminalReservations);

        // 运行中的操作占满终态预留池：新操作保留旧 Model 并报告过载。
        harness.Send(new CounterMsg.RunEffect(TestHarness.Immediate("second")));

        Assert.Equal(1, harness.Store.Model.EffectStarts);
        Assert.Equal(1, harness.Store.Metrics.TotalEffectRejections);

        blocked.SetResult(new CounterMsg.Completed("first"));
    }

    [Fact]
    public void TransitionCommitsBeforeEffectStarts()
    {
        using var harness = new TestHarness();
        int countWhenEffectStarts = -1;

        harness.Send(new CounterMsg.RunEffect(TestHarness.Effect(
            _ =>
            {
                countWhenEffectStarts = harness.Store.Model.EffectStarts;
                return Task.FromResult<CounterMsg>(new CounterMsg.Completed("ok"));
            })));

        Assert.Equal(1, countWhenEffectStarts);
        Assert.Equal("ok", harness.Store.Model.LastResult);
    }
}
