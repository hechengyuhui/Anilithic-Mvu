namespace Anilithic.Mvu.Tests;

public sealed class DispatchCapacityTests
{
    [Fact]
    public void FullQueueReportsOverloadedAndKeepsInput()
    {
        using var harness = new TestHarness(new StoreOptions { MessageCapacity = 2 });

        Assert.Equal(DispatchResult.Accepted, harness.Store.TryDispatch(CounterMsg.Once));
        Assert.Equal(DispatchResult.Accepted, harness.Store.TryDispatch(CounterMsg.Once));
        Assert.Equal(DispatchResult.Overloaded, harness.Store.TryDispatch(CounterMsg.Once));

        Assert.Equal(1, harness.Store.Metrics.TotalOverloaded);

        harness.Pump();
        Assert.Equal(2, harness.Store.Model.Count);
    }

    [Fact]
    public void LatestReplacesTailWithSameKey()
    {
        using var harness = new TestHarness();

        Assert.Equal(DispatchResult.Accepted, harness.Store.TryDispatchLatest("text", new CounterMsg.Edit("a", 1)));
        Assert.Equal(DispatchResult.Coalesced, harness.Store.TryDispatchLatest("text", new CounterMsg.Edit("ab", 2)));
        Assert.Equal(DispatchResult.Coalesced, harness.Store.TryDispatchLatest("text", new CounterMsg.Edit("abc", 3)));

        harness.Pump();

        Assert.Equal("abc", harness.Store.Model.Text);
        Assert.Equal(3, harness.Store.Model.Revision);
        Assert.Equal(2, harness.Store.Metrics.TotalCoalesced);
    }

    [Fact]
    public void CommandBoundaryPreventsCoalescing()
    {
        using var harness = new TestHarness();

        harness.Store.TryDispatchLatest("text", new CounterMsg.Edit("a", 1));
        harness.Store.TryDispatch(CounterMsg.Once);
        Assert.Equal(DispatchResult.Accepted, harness.Store.TryDispatchLatest("text", new CounterMsg.Edit("b", 2)));

        harness.Pump();

        Assert.Equal("b", harness.Store.Model.Text);
        Assert.Equal(1, harness.Store.Model.Count);
    }

    [Fact]
    public void DifferentKeysAreNotCoalesced()
    {
        using var harness = new TestHarness();

        harness.Store.TryDispatchLatest("a", new CounterMsg.Edit("one", 1));
        Assert.Equal(DispatchResult.Accepted, harness.Store.TryDispatchLatest("b", new CounterMsg.Edit("two", 2)));

        harness.Pump();

        // 两条消息按顺序处理，后者覆盖前者。
        Assert.Equal("two", harness.Store.Model.Text);
    }

    [Fact]
    public async Task TerminalMessageBypassesFullQueue()
    {
        using var harness = new TestHarness(new StoreOptions { MessageCapacity = 1 });
        var completion = new TaskCompletionSource<CounterMsg>(TaskCreationOptions.RunContinuationsAsynchronously);

        harness.Send(new CounterMsg.RunEffect(TestHarness.Effect(_ => completion.Task)));
        Assert.Equal(0, harness.Store.Metrics.QueueLength);

        Assert.Equal(DispatchResult.Accepted, harness.Store.TryDispatch(CounterMsg.Once));
        Assert.Equal(DispatchResult.Overloaded, harness.Store.TryDispatch(CounterMsg.Once));
        Assert.Equal(1, harness.Store.Metrics.QueueLength);

        // 队列已满，但终态仍进入预留位置。
        completion.SetResult(new CounterMsg.Completed("late"));
        await TestHarness.WaitUntilAsync(
            () => harness.Store.Metrics.QueueLength >= 2,
            "终态入队").ConfigureAwait(false);

        harness.Pump();

        Assert.Equal("late", harness.Store.Model.LastResult);
        Assert.Equal(1, harness.Store.Model.Count);
    }

    [Fact]
    public void LatestKeyRequiresNonEmptyValue()
    {
        using var harness = new TestHarness();

        Assert.Throws<ArgumentException>(() => harness.Store.TryDispatchLatest("", CounterMsg.Once));
    }
}
