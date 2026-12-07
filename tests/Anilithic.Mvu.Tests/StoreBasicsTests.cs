using Anilithic.Mvu.Diagnostics;

namespace Anilithic.Mvu.Tests;

public sealed class StoreBasicsTests
{
    [Fact]
    public void DispatchQueuesUntilExecutionContextRuns()
    {
        using var harness = new TestHarness();

        Assert.Equal(DispatchResult.Accepted, harness.Store.TryDispatch(CounterMsg.Once));
        Assert.Equal(0, harness.Store.Model.Count);

        harness.Pump();

        Assert.Equal(1, harness.Store.Model.Count);
    }

    [Fact]
    public void MessagesAreProcessedInDispatchOrder()
    {
        using var harness = new TestHarness();

        harness.Store.TryDispatch(new CounterMsg.Increment(1));
        harness.Store.TryDispatch(new CounterMsg.Increment(2));
        harness.Store.TryDispatch(new CounterMsg.Increment(3));
        harness.Pump();

        Assert.Equal(6, harness.Store.Model.Count);
        Assert.Equal(["inc:1", "inc:2", "inc:3"], harness.Store.Model.Log);
    }

    [Fact]
    public void UpdateRunsOnExecutionContextThread()
    {
        using var harness = new TestHarness();
        bool ranInsideContext = false;

        var store = new Store<CounterModel, CounterMsg>(
            CounterModel.Empty,
            (model, message) =>
            {
                ranInsideContext = harness.Context.CheckAccess();
                return CounterUpdate.Apply(model, message);
            },
            harness.Context);

        store.TryDispatch(CounterMsg.Once);
        harness.Pump();

        Assert.True(ranInsideContext);
        store.Stop();
    }

    [Fact]
    public void SubscriberReceivesInitialAndSubsequentStates()
    {
        using var harness = new TestHarness();
        var observed = new List<int>();

        using IDisposable subscription = harness.Store.Subscribe(model => observed.Add(model.Count));
        harness.Pump();

        harness.Send(CounterMsg.Once);

        Assert.Equal([0, 1], observed);
    }

    [Fact]
    public void SubscriberIsNotNotifiedWhenModelReferenceIsUnchanged()
    {
        using var harness = new TestHarness();
        int notifications = 0;

        using IDisposable subscription = harness.Store.Subscribe(_ => notifications++);
        harness.Pump();
        int afterInitial = notifications;

        // Revision 0 的编辑被 Update 拒绝，返回原 Model。
        harness.Send(new CounterMsg.Edit("ignored", 0));

        Assert.Equal(afterInitial, notifications);
    }

    [Fact]
    public void DisposingSubscriptionStopsNotifications()
    {
        using var harness = new TestHarness();
        int notifications = 0;

        IDisposable subscription = harness.Store.Subscribe(_ => notifications++);
        harness.Pump();
        subscription.Dispose();

        harness.Send(CounterMsg.Once);

        Assert.Equal(1, notifications);
    }

    [Fact]
    public void DispatchFromSubscriberIsQueuedAndProcessedAfterCurrentMessage()
    {
        using var harness = new TestHarness();
        bool reentered = false;

        using IDisposable subscription = harness.Store.Subscribe(model =>
        {
            if (model.Count == 1 && !reentered)
            {
                reentered = true;
                Assert.Equal(DispatchResult.Accepted, harness.Store.TryDispatch(new CounterMsg.Increment(10)));
            }
        });

        harness.Pump();
        harness.Send(CounterMsg.Once);

        Assert.True(reentered);
        Assert.Equal(11, harness.Store.Model.Count);
    }

    [Fact]
    public void MetricsTrackQueueAndDispatchCounters()
    {
        using var harness = new TestHarness();
        harness.Pump();

        harness.Store.TryDispatch(CounterMsg.Once);
        harness.Store.TryDispatch(CounterMsg.Once);

        StoreMetrics before = harness.Store.Metrics;
        Assert.Equal(2, before.QueueLength);
        Assert.Equal(2, before.TotalDispatched);

        harness.Pump();

        StoreMetrics after = harness.Store.Metrics;
        Assert.Equal(0, after.QueueLength);
        Assert.Equal(2, after.TotalDispatched);
        Assert.False(after.IsClosed);
        Assert.False(after.IsFaulted);
    }

    [Fact]
    public void SubscribeAfterStopIsInert()
    {
        var harness = new TestHarness();
        harness.Store.Stop();

        int notifications = 0;
        using IDisposable subscription = harness.Store.Subscribe(_ => notifications++);
        harness.Pump();

        Assert.Equal(0, notifications);
        harness.Dispose();
    }

    [Fact]
    public void StopClosesEntryAndDropsQueuedMessages()
    {
        using var harness = new TestHarness();

        harness.Store.TryDispatch(CounterMsg.Once);
        harness.Store.Stop();

        Assert.True(harness.Store.IsClosed);
        Assert.Equal(DispatchResult.Closed, harness.Store.TryDispatch(CounterMsg.Once));
        Assert.Equal(0, harness.Store.Model.Count);
    }

    [Fact]
    public void CapacityCallbackRunsWhenQueueDrainsBelowFull()
    {
        using var harness = new TestHarness(new StoreOptions { MessageCapacity = 2 });
        int restored = 0;

        using IDisposable subscription = harness.Store.SubscribeCapacityAvailable(() => restored++);

        harness.Store.TryDispatch(CounterMsg.Once);
        harness.Store.TryDispatch(CounterMsg.Once);
        Assert.Equal(DispatchResult.Overloaded, harness.Store.TryDispatch(CounterMsg.Once));

        harness.Pump();

        Assert.Equal(1, restored);
    }

    [Fact]
    public void LongRunningDrainYieldsAndResumes()
    {
        using var harness = new TestHarness(new StoreOptions
        {
            DrainBatchSize = 1,
            DrainTimeBudget = TimeSpan.FromMilliseconds(50)
        });

        for (int i = 0; i < 3; i++)
            Assert.Equal(DispatchResult.Accepted, harness.Store.TryDispatch(CounterMsg.Once));

        harness.Pump();

        Assert.Equal(3, harness.Store.Model.Count);
    }
}
