namespace Anilithic.Mvu.Tests;

public sealed class BufferedLatestTests
{
    [Fact]
    public void OverloadedEditIsRetainedAndFlushedWhenCapacityReturns()
    {
        using var harness = new TestHarness(new StoreOptions { MessageCapacity = 1 });
        var admissions = new List<DispatchResult>();

        using var buffer = new BufferedLatest<CounterModel, CounterMsg>(
            harness.Store, "edit", admissions.Add);

        // 先占满队列。
        Assert.Equal(DispatchResult.Accepted, harness.Store.TryDispatch(CounterMsg.Once));

        buffer.Set(new CounterMsg.Edit("draft", 1));

        Assert.True(buffer.HasPending);
        Assert.Equal(DispatchResult.Overloaded, admissions[^1]);

        harness.Pump();

        Assert.False(buffer.HasPending);
        Assert.Equal("draft", harness.Store.Model.Text);
        Assert.Equal(DispatchResult.Accepted, buffer.LastResult);
    }

    [Fact]
    public void CoalescedResultIsTreatedAsAccepted()
    {
        using var harness = new TestHarness();
        using var buffer = new BufferedLatest<CounterModel, CounterMsg>(harness.Store, "edit");

        buffer.Set(new CounterMsg.Edit("a", 1));
        buffer.Set(new CounterMsg.Edit("ab", 2));

        Assert.False(buffer.HasPending);
        Assert.Equal(DispatchResult.Coalesced, buffer.LastResult);

        harness.Pump();

        Assert.Equal("ab", harness.Store.Model.Text);
    }

    [Fact]
    public void SetAfterDisposeThrows()
    {
        using var harness = new TestHarness();
        var buffer = new BufferedLatest<CounterModel, CounterMsg>(harness.Store, "edit");
        buffer.Dispose();

        Assert.Throws<ObjectDisposedException>(() => buffer.Set(CounterMsg.Once));
    }
}

public sealed class BindingScopeTests
{
    [Fact]
    public void ResourcesAreDisposedInReverseOrder()
    {
        var scope = new BindingScope();
        var order = new List<int>();

        scope.Add(new ActionDisposable(() => order.Add(1)));
        scope.Add(new ActionDisposable(() => order.Add(2)));
        scope.Add(new ActionDisposable(() => order.Add(3)));

        scope.Dispose();

        Assert.Equal([3, 2, 1], order);
    }

    [Fact]
    public void AddAfterDisposeDisposesImmediately()
    {
        var scope = new BindingScope();
        scope.Dispose();

        bool disposed = false;
        scope.Add(new ActionDisposable(() => disposed = true));

        Assert.True(disposed);
        Assert.True(scope.IsDisposed);
        Assert.Equal(0, scope.Count);
    }

    [Fact]
    public void DisposeIsIdempotent()
    {
        var scope = new BindingScope();
        int disposed = 0;
        scope.Add(new ActionDisposable(() => disposed++));

        scope.Dispose();
        scope.Dispose();

        Assert.Equal(1, disposed);
    }

    [Fact]
    public void FailuresAreAggregatedAndRemainingResourcesStillDisposed()
    {
        var scope = new BindingScope();
        var order = new List<int>();

        scope.Add(new ActionDisposable(() => order.Add(1)));
        scope.Add(new ActionDisposable(() => throw new InvalidOperationException("boom")));
        scope.Add(new ActionDisposable(() => order.Add(3)));

        AggregateException error = Assert.Throws<AggregateException>(scope.Dispose);

        Assert.Single(error.InnerExceptions);
        Assert.Equal([3, 1], order);
    }

    [Fact]
    public void ErrorCallbackSuppressesThrowing()
    {
        var errors = new List<Exception>();
        var scope = new BindingScope(errors.Add);
        scope.Add(new ActionDisposable(() => throw new InvalidOperationException("boom")));

        scope.Dispose();

        Assert.Single(errors);
    }

    [Fact]
    public void ChildScopeIsDisposedBeforeEarlierResources()
    {
        var scope = new BindingScope();
        var order = new List<string>();

        scope.Add(new ActionDisposable(() => order.Add("parent-early")));
        BindingScope child = scope.CreateChild();
        child.Add(new ActionDisposable(() => order.Add("child")));
        scope.Add(new ActionDisposable(() => order.Add("parent-late")));

        scope.Dispose();

        Assert.Equal(["parent-late", "child", "parent-early"], order);
        Assert.True(child.IsDisposed);
    }
}

public sealed class ErrorBoundaryTests
{
    [Fact]
    public void FirstFailureRecoversAutomaticallyOnce()
    {
        var context = new Testing.ManualExecutionContext();
        using var boundary = new ErrorBoundary("page", "list", context);
        long recoveredGeneration = -1;

        boundary.Report(new InvalidOperationException("projection"), generation => recoveredGeneration = generation);
        context.RunPending();

        Assert.Equal(0, recoveredGeneration);
        Assert.Equal(ErrorBoundaryState.Healthy, boundary.State);
        Assert.Equal(1, boundary.Generation);
        Assert.Equal(1, boundary.RecoveryCount);
    }

    [Fact]
    public void SecondFailureInSameGenerationEntersFailed()
    {
        var context = new Testing.ManualExecutionContext();
        using var boundary = new ErrorBoundary("page", "list", context);

        boundary.Report(new InvalidOperationException("first"), _ => { });
        context.RunPending();

        boundary.Report(new InvalidOperationException("second"), _ => { });
        context.RunPending();

        Assert.Equal(ErrorBoundaryState.Failed, boundary.State);
    }

    [Fact]
    public void RecoveryFailureEntersFailed()
    {
        var context = new Testing.ManualExecutionContext();
        using var boundary = new ErrorBoundary("page", "list", context);

        boundary.Report(new InvalidOperationException("first"), _ => throw new InvalidOperationException("rebuild"));
        context.RunPending();

        Assert.Equal(ErrorBoundaryState.Failed, boundary.State);
        Assert.Contains("RecoveryFailed", boundary.LastFault!.Code);
    }

    [Fact]
    public void UserRetryStartsNewGeneration()
    {
        var context = new Testing.ManualExecutionContext();
        using var boundary = new ErrorBoundary("page", "list", context);

        boundary.Report(new InvalidOperationException("first"), _ => { });
        context.RunPending();
        boundary.Report(new InvalidOperationException("second"), _ => { });
        Assert.Equal(ErrorBoundaryState.Failed, boundary.State);

        Assert.True(boundary.TryRequestRecovery(_ => { }));
        context.RunPending();

        Assert.Equal(ErrorBoundaryState.Healthy, boundary.State);
        Assert.Equal(2, boundary.Generation);
        Assert.Equal(2, boundary.RecoveryCount);
    }

    [Fact]
    public void ReportWithoutRecoveryDelegateEntersFailed()
    {
        var context = new Testing.ManualExecutionContext();
        using var boundary = new ErrorBoundary("page", "list", context);

        boundary.Report(new InvalidOperationException("no recovery"));
        context.RunPending();

        Assert.Equal(ErrorBoundaryState.Failed, boundary.State);
    }

    [Fact]
    public void ClosedBoundaryIgnoresFailures()
    {
        var context = new Testing.ManualExecutionContext();
        var boundary = new ErrorBoundary("page", "list", context);
        boundary.Close();

        boundary.Report(new InvalidOperationException("ignored"), _ => { });
        context.RunPending();

        Assert.Equal(ErrorBoundaryState.Closed, boundary.State);
        Assert.Equal(0, boundary.RecoveryCount);
    }
}
