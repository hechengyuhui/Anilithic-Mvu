using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Anilithic.Mvu.Avalonia.Tests;

public sealed class ViewTests
{
    private sealed class TestView(Store<FormModel, FormMsg> store) : MvuView<FormModel, FormMsg>(store)
    {
        public int BuildCount { get; private set; }

        public int AttachCount { get; private set; }

        public int DetachCount { get; private set; }

        public TextBlock? Text { get; private set; }

        protected override Control Build(BindingScope bindings)
        {
            BuildCount++;
            var text = new TextBlock();
            text.BindMvu(
                TextBlock.TextProperty,
                Store,
                static model => model.Text,
                bindings);
            Text = text;
            return text;
        }

        protected override void Attach(BindingScope scope)
        {
            AttachCount++;
        }

        protected override void Detach()
        {
            DetachCount++;
        }
    }

    [AvaloniaFact]
    public void ViewIsLazyAndBuildsInsideScope()
    {
        using var harness = new AvaloniaHarness();
        var view = new TestView(harness.Store);

        Assert.Null(view.Bindings);
        Assert.Equal(0, view.BuildCount);

        Control? child = view.Child;

        Assert.NotNull(child);
        Assert.Equal(1, view.BuildCount);
        Assert.NotNull(view.Bindings);
        Assert.Equal("", view.Text!.Text);

        harness.Send(new FormMsg.ResetText("built", 1));

        Assert.Equal("built", view.Text.Text);
        view.Dispose();
    }

    [AvaloniaFact]
    public void ReloadDisposesOldScopeAndRebuilds()
    {
        using var harness = new AvaloniaHarness();
        var view = new TestView(harness.Store);
        _ = view.Child;
        BindingScope firstScope = view.Bindings!;

        harness.Send(new FormMsg.ResetText("before", 1));

        view.Reload();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(2, view.BuildCount);
        Assert.NotSame(firstScope, view.Bindings);
        Assert.True(firstScope.IsDisposed);
        Assert.Equal("before", view.Text!.Text);

        view.Dispose();
    }

    [AvaloniaFact]
    public void DisposeIsIdempotentAndReleasesScopes()
    {
        using var harness = new AvaloniaHarness();
        var view = new TestView(harness.Store);
        _ = view.Child;
        BindingScope scope = view.Bindings!;

        view.Dispose();
        view.Dispose();

        Assert.True(view.IsDisposed);
        Assert.True(scope.IsDisposed);
        Assert.Null(view.Bindings);
    }

    [AvaloniaFact]
    public void AttachCreatesAttachmentScopeAndDetachReleasesIt()
    {
        using var harness = new AvaloniaHarness();
        var view = new TestView(harness.Store);
        var window = new Window { Content = view };

        window.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(1, view.AttachCount);
        Assert.NotNull(view.AttachmentBindings);
        BindingScope attachment = view.AttachmentBindings!;

        window.Close();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(1, view.DetachCount);
        Assert.Null(view.AttachmentBindings);
        Assert.True(attachment.IsDisposed);

        view.Dispose();
    }

    [AvaloniaFact]
    public void ReloadWhileAttachedRecreatesAttachmentScope()
    {
        using var harness = new AvaloniaHarness();
        var view = new TestView(harness.Store);
        var window = new Window { Content = view };

        window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, view.AttachCount);
        BindingScope firstAttachment = view.AttachmentBindings!;

        harness.Send(new FormMsg.ResetText("reloaded", 1));
        view.Reload();
        Dispatcher.UIThread.RunJobs();
        Dispatcher.UIThread.RunJobs();

        Assert.True(firstAttachment.IsDisposed);
        Assert.Equal(2, view.AttachCount);
        Assert.NotNull(view.AttachmentBindings);
        Assert.NotSame(firstAttachment, view.AttachmentBindings);
        Assert.Equal("reloaded", view.Text!.Text);

        window.Close();
        Dispatcher.UIThread.RunJobs();
        view.Dispose();
    }
}

public sealed class ThreadingTests
{
    [AvaloniaFact]
    public void DispatcherAdapterRunsPostedWorkOnUiThread()
    {
        var adapter = new DispatcherAdapter();
        using (adapter)
        {
            Assert.True(adapter.CheckAccess());

            bool ran = false;
            Assert.True(adapter.TryPost(() => ran = true));

            Dispatcher.UIThread.RunJobs();

            Assert.True(ran);
        }
    }

    [AvaloniaFact]
    public void AvaloniaUiWorkSharesSchedulerPerTopLevel()
    {
        var window = new Window();

        UiWorkScheduler first = AvaloniaUiWork.For(window);
        UiWorkScheduler second = AvaloniaUiWork.For(window);

        Assert.Same(first, second);

        AvaloniaUiWork.Release(window);
        window.Close();

        UiWorkScheduler third = AvaloniaUiWork.For(window);
        Assert.NotSame(first, third);
        AvaloniaUiWork.Release(window);
    }

    [AvaloniaFact]
    public void ClosingWindowReleasesUiWorkScheduler()
    {
        var window = new Window();
        UiWorkScheduler scheduler = AvaloniaUiWork.For(window);
        bool disposed = false;
        scheduler.Disposed += () => disposed = true;

        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.Close();
        Dispatcher.UIThread.RunJobs();

        Assert.True(disposed, "窗口关闭后调度器未释放");

        UiWorkScheduler next = AvaloniaUiWork.For(window);
        Assert.NotSame(scheduler, next);
        AvaloniaUiWork.Release(window);
    }

    [AvaloniaFact]
    public void StoreDrainCanRunThroughSharedScheduler()
    {
        using var harness = new AvaloniaHarness();
        var context = new Testing.ManualExecutionContext();
        var scheduler = new UiWorkScheduler(context);
        using var store = new Store<FormModel, FormMsg>(
            FormModel.Empty,
            FormUpdate.Apply,
            context,
            options: new StoreOptions { Scheduler = scheduler });

        Assert.Equal(DispatchResult.Accepted, store.TryDispatch(new FormMsg.Increment()));

        // Drain 作为 UI 工作项排队，需要执行上下文运行。
        context.RunPending();

        Assert.Equal(1, store.Model.Count);
        Assert.True(scheduler.CompletedWorkItems >= 1);
        store.Stop();
    }
}
