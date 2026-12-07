using Anilithic.Mvu.Diagnostics;

namespace Anilithic.Mvu.Tests;

public sealed class StoreFaultTests
{
    [Fact]
    public void UpdateExceptionKeepsPreviousStateAndReportsFault()
    {
        using var harness = new TestHarness();

        harness.Send(new CounterMsg.Increment(2));
        harness.Send(new CounterMsg.ThrowUpdate());

        Assert.Equal(2, harness.Store.Model.Count);
        Assert.Contains(harness.Faults, fault =>
            fault.Stage == FaultStage.Update && fault.Code == "UpdateFailed");
    }

    [Fact]
    public void NullModelIsRejectedWithoutChangingState()
    {
        using var harness = new TestHarness();
        harness.Send(CounterMsg.Once);

        harness.Send(new CounterMsg.PublishModelNull());

        Assert.Equal(1, harness.Store.Model.Count);
        Assert.Contains(harness.Faults, fault => fault.Code == "ModelNull");
    }

    [Fact]
    public void SubscriberExceptionIsIsolated()
    {
        using var harness = new TestHarness();
        var observed = new List<int>();

        using IDisposable failing = harness.Store.Subscribe(_ => throw new InvalidOperationException("binding"));
        using IDisposable healthy = harness.Store.Subscribe(model => observed.Add(model.Count));
        harness.Pump();

        harness.Send(CounterMsg.Once);

        Assert.Equal([0, 1], observed);
        Assert.Contains(harness.Faults, fault =>
            fault.Stage == FaultStage.Notification && fault.Code == "SubscriberFailed");
    }

    [Fact]
    public void SubscriberStoppingStoreSkipsRemainingNotifications()
    {
        using var harness = new TestHarness();
        int laterNotifications = 0;

        using IDisposable first = harness.Store.Subscribe(_ => harness.Store.Stop());
        using IDisposable second = harness.Store.Subscribe(_ => laterNotifications++);
        harness.Pump();

        int before = laterNotifications;
        harness.Send(CounterMsg.Once);

        Assert.True(harness.Store.IsClosed);
        Assert.Equal(before, laterNotifications);
    }

    [Fact]
    public void ContextUnavailableMarksStoreFaulted()
    {
        using var harness = new TestHarness();
        harness.Pump();

        harness.Context.RaiseUnavailable();

        Assert.True(harness.Store.IsFaulted);
        Assert.Equal(DispatchResult.DispatcherUnavailable, harness.Store.TryDispatch(CounterMsg.Once));
        // 上下文已停止，诊断投递被拒绝；故障仍保留在 Store 上供读取。
        Assert.NotNull(harness.Store.LastFault);
        Assert.Equal("ContextUnavailable", harness.Store.LastFault!.Code);
    }

    [Fact]
    public void PostFailureMarksStoreFaulted()
    {
        using var harness = new TestHarness();

        harness.Context.RejectPosts = true;

        Assert.Equal(DispatchResult.DispatcherUnavailable, harness.Store.TryDispatch(CounterMsg.Once));
        Assert.True(harness.Store.IsFaulted);
        Assert.Equal("DispatcherPostFailed", harness.Store.LastFault!.Code);
    }

    [Fact]
    public void ThrowingDiagnosticsSinkDoesNotBreakProcessing()
    {
        var context = new Testing.ManualExecutionContext();
        int calls = 0;

        using var store = new Store<CounterModel, CounterMsg>(
            CounterModel.Empty,
            CounterUpdate.Apply,
            context,
            onError: _ =>
            {
                calls++;
                throw new InvalidOperationException("sink");
            });

        store.TryDispatch(new CounterMsg.ThrowUpdate());
        context.RunPending();

        store.TryDispatch(CounterMsg.Once);
        store.TryDispatch(CounterMsg.Once);
        context.RunPending();

        Assert.Equal(2, store.Model.Count);
        Assert.True(calls >= 1);
        Assert.NotNull(store.LastFault);
    }

    [Fact]
    public async Task CancelAsyncReportsWhenTasksExit()
    {
        var harness = new TestHarness();
        var blocked = new TaskCompletionSource<CounterMsg>(TaskCreationOptions.RunContinuationsAsynchronously);

        harness.Send(new CounterMsg.RunEffect(TestHarness.Effect(
            async cancellationToken =>
            {
                await blocked.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                return new CounterMsg.Completed("late");
            })));

        harness.Store.Stop();
        Task<bool> exit = harness.Store.CancelAsync(TimeSpan.FromMilliseconds(300));

        blocked.TrySetResult(new CounterMsg.Completed("late"));

        Assert.True(await exit.ConfigureAwait(false));
        harness.Dispose();
    }
}
