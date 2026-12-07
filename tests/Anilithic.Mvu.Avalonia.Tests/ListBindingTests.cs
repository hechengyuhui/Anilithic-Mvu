using System.Collections.Immutable;
using Avalonia.Controls;

namespace Anilithic.Mvu.Avalonia.Tests;

public sealed class ListBindingTests
{
    private static Item Row(string title) => new(Guid.NewGuid(), title);

    private static ImmutableArray<Item> Snapshot(params Item[] rows) => [.. rows];

    private static List<string> Titles(ListBox list) =>
        [.. list.Items.OfType<Item>().Select(item => item.Title)];

    [AvaloniaFact]
    public void OfferSetsItemsSourceAndPopulatesItems()
    {
        using var harness = new AvaloniaHarness();
        using var scope = new BindingScope();
        var list = new ListBox();
        var binding = scope.Add(new ListBinding<Item, Guid>(list, static item => item.Id));

        var first = Row("a");
        var second = Row("b");
        binding.Offer(Snapshot(first, second));

        Assert.Same(binding.Items, list.ItemsSource);
        Assert.Equal(["a", "b"], Titles(list));
        Assert.Equal(1, binding.SyncCount);
    }

    [AvaloniaFact]
    public void RepeatedSnapshotReferenceIsIgnored()
    {
        using var harness = new AvaloniaHarness();
        using var scope = new BindingScope();
        var list = new ListBox();
        var binding = scope.Add(new ListBinding<Item, Guid>(list, static item => item.Id));

        ImmutableArray<Item> snapshot = Snapshot(Row("a"));
        binding.Offer(snapshot);
        binding.Offer(snapshot);

        Assert.Equal(1, binding.SyncCount);
    }

    [AvaloniaFact]
    public void StructuralChangesApplyInsertMoveRemoveAndReplace()
    {
        using var harness = new AvaloniaHarness();
        using var scope = new BindingScope();
        var list = new ListBox();
        var binding = scope.Add(new ListBinding<Item, Guid>(list, static item => item.Id));

        var a = Row("a");
        var b = Row("b");
        var c = Row("c");
        binding.Offer(Snapshot(a, b, c));
        Assert.Equal(["a", "b", "c"], Titles(list));

        // 移动 + 删除 + 插入。
        var d = Row("d");
        binding.Offer(Snapshot(c, a, d));
        Assert.Equal(["c", "a", "d"], Titles(list));

        // 内容替换（同键新值）。
        var a2 = a with { Title = "a2" };
        binding.Offer(Snapshot(c, a2, d));
        Assert.Equal(["c", "a2", "d"], Titles(list));
    }

    [AvaloniaFact]
    public void ItemsSourceIdentityIsStableAcrossSnapshots()
    {
        using var harness = new AvaloniaHarness();
        using var scope = new BindingScope();
        var list = new ListBox();
        var binding = scope.Add(new ListBinding<Item, Guid>(list, static item => item.Id));

        binding.Offer(Snapshot(Row("a")));
        object? itemsSource = list.ItemsSource;

        binding.Offer(Snapshot(Row("b"), Row("c")));

        Assert.Same(itemsSource, list.ItemsSource);
        Assert.Same(binding.Items, list.ItemsSource);
    }

    [AvaloniaFact]
    public void UnchangedSelectionDoesNotScanWholeCollection()
    {
        using var harness = new AvaloniaHarness();
        var scheduler = new UiWorkScheduler(harness.Context);
        using var scope = new BindingScope();
        var list = new ListBox();
        int keyCalls = 0;

        var binding = scope.Add(new ListBinding<Item, Guid>(
            list,
            item =>
            {
                Interlocked.Increment(ref keyCalls);
                return item.Id;
            },
            scheduler: scheduler));

        Item[] rows = [.. Enumerable.Range(0, 1000).Select(index => new Item(Guid.NewGuid(), $"row-{index}"))];
        binding.Offer(Snapshot(rows));

        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (binding.Items.Count != rows.Length && DateTimeOffset.UtcNow < deadline)
        {
            harness.Pump();
            Thread.Sleep(5);
        }

        Assert.Equal(rows.Length, binding.Items.Count);
        binding.Select(rows[500].Id);
        keyCalls = 0;

        // 新快照引用但内容相同：计划走同键快路径（2n 次键比较），
        // 选中索引未变化时不应再扫描整个集合。
        Item[] sameContent = [.. rows];
        binding.Offer(Snapshot(sameContent));

        deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        long syncBefore = binding.SyncCount;
        while (binding.SyncCount == syncBefore && DateTimeOffset.UtcNow < deadline)
        {
            harness.Pump();
            Thread.Sleep(5);
        }

        Assert.Equal(1000, binding.Items.Count);
        Assert.Equal("row-500", binding.Items[500].Title);
        Assert.InRange(Volatile.Read(ref keyCalls), 2000, 2010);
        Assert.Equal(rows[500].Id, binding.SelectedKey);
        scheduler.Dispose();
    }

    [AvaloniaFact]
    public void DuplicateBusinessKeysAreReportedAndKeepOldProjection()
    {
        using var harness = new AvaloniaHarness();
        using var scope = new BindingScope();
        using var boundary = new ErrorBoundary("page", "list", harness.Context);
        var list = new ListBox();
        var binding = scope.Add(new ListBinding<Item, Guid>(
            list, static item => item.Id, errorBoundary: boundary));

        binding.Offer(Snapshot(Row("a")));

        Guid duplicate = Guid.NewGuid();
        binding.Offer(Snapshot(new Item(duplicate, "x"), new Item(duplicate, "y")));
        harness.Pump();

        Assert.Equal(["a"], Titles(list));
        Assert.Contains("BoundaryFailed", boundary.LastFault!.Code);
    }

    [AvaloniaFact]
    public void BusinessSelectionIsRestoredAfterSync()
    {
        using var harness = new AvaloniaHarness();
        using var scope = new BindingScope();
        var list = new ListBox();
        var binding = scope.Add(new ListBinding<Item, Guid>(list, static item => item.Id));

        var a = Row("a");
        var b = Row("b");
        binding.Offer(Snapshot(a, b));

        binding.Select(b.Id);
        Assert.Equal(1, list.SelectedIndex);

        // 重新排序后按业务键恢复选中。
        binding.Offer(Snapshot(b, a));

        Assert.Equal(0, list.SelectedIndex);
        Assert.Equal(b.Id, binding.SelectedKey);
    }

    [AvaloniaFact]
    public void UserSelectionRaisesCallbackAndUpdatesSelectedKey()
    {
        using var harness = new AvaloniaHarness();
        using var scope = new BindingScope();
        var list = new ListBox();
        var binding = scope.Add(new ListBinding<Item, Guid>(list, static item => item.Id));

        var a = Row("a");
        var b = Row("b");
        binding.Offer(Snapshot(a, b));

        Guid? observed = null;
        binding.Selected += key => observed = key;

        list.SelectedIndex = 1;

        Assert.Equal(b.Id, observed);
        Assert.Equal(b.Id, binding.SelectedKey);
    }

    [AvaloniaFact]
    public void RemovingSelectedItemClearsSelection()
    {
        using var harness = new AvaloniaHarness();
        using var scope = new BindingScope();
        var list = new ListBox();
        var binding = scope.Add(new ListBinding<Item, Guid>(list, static item => item.Id));

        var a = Row("a");
        var b = Row("b");
        binding.Offer(Snapshot(a, b));
        binding.Select(b.Id);

        binding.Offer(Snapshot(a));

        Assert.Equal(-1, list.SelectedIndex);
    }

    [AvaloniaFact]
    public void LargeSnapshotUsesBackgroundPlanAndCompletes()
    {
        using var harness = new AvaloniaHarness();
        var scheduler = new UiWorkScheduler(harness.Context);
        using var scope = new BindingScope();
        var list = new ListBox();
        var binding = scope.Add(new ListBinding<Item, Guid>(
            list, static item => item.Id, scheduler: scheduler));

        Item[] rows = [.. Enumerable.Range(0, ListBinding<Item, Guid>.InlinePlanThreshold + 20)
            .Select(index => new Item(Guid.NewGuid(), $"row-{index}"))];

        binding.Offer(Snapshot(rows));

        // 后台计划完成后通过调度器在 UI 上下文应用。
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (binding.SyncCount == 0 && DateTimeOffset.UtcNow < deadline)
        {
            harness.Pump();
            Thread.Sleep(5);
        }

        Assert.Equal(rows.Length, binding.Items.Count);
        Assert.Equal("row-0", binding.Items[0].Title);
    }

    [AvaloniaFact]
    public void DisposeStopsApplyingSnapshots()
    {
        using var harness = new AvaloniaHarness();
        var scope = new BindingScope();
        var list = new ListBox();
        var binding = new ListBinding<Item, Guid>(list, static item => item.Id);

        binding.Offer(Snapshot(Row("a")));
        binding.Dispose();
        binding.Offer(Snapshot(Row("b")));

        Assert.Equal(["a"], Titles(list));
        scope.Dispose();
    }
}
