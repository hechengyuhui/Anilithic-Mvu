using System.Collections.Immutable;
using System.Collections.ObjectModel;

namespace Anilithic.Mvu.Tests;

public sealed class KeyedItemsTests
{
    private sealed record Item(Guid Id, string Title);

    private static ImmutableArray<Item> Snapshot(params (Guid Id, string Title)[] rows) =>
        [.. rows.Select(row => new Item(row.Id, row.Title))];

    [Fact]
    public void UnchangedSnapshotProducesNoEdits()
    {
        ImmutableArray<Item> snapshot = Snapshot((Guid.NewGuid(), "a"), (Guid.NewGuid(), "b"));

        IReadOnlyList<CollectionEdit<Item>> edits = KeyedItems.Plan(
            snapshot, snapshot, static item => item.Id);

        Assert.Empty(edits);
    }

    [Fact]
    public void SameKeysDetectContentReplacement()
    {
        Guid id = Guid.NewGuid();
        ImmutableArray<Item> current = Snapshot((id, "old"));
        ImmutableArray<Item> next = Snapshot((id, "new"));

        IReadOnlyList<CollectionEdit<Item>> edits = KeyedItems.Plan(current, next, static item => item.Id);

        CollectionEdit<Item> edit = Assert.Single(edits);
        Assert.Equal(CollectionEditKind.Replace, edit.Kind);
        Assert.Equal(0, edit.Index);
        Assert.Equal("new", edit.Item!.Title);
    }

    [Fact]
    public void SingleRotationPlansOneMove()
    {
        Guid a = Guid.NewGuid();
        Guid b = Guid.NewGuid();
        Guid c = Guid.NewGuid();
        Guid d = Guid.NewGuid();

        ImmutableArray<Item> current = Snapshot((a, "a"), (b, "b"), (c, "c"), (d, "d"));
        ImmutableArray<Item> next = Snapshot((b, "b"), (c, "c"), (d, "d"), (a, "a"));

        IReadOnlyList<CollectionEdit<Item>> edits = KeyedItems.Plan(current, next, static item => item.Id);

        CollectionEdit<Item> edit = Assert.Single(edits);
        Assert.Equal(CollectionEditKind.Move, edit.Kind);
        Assert.Equal(0, edit.OldIndex);
        Assert.Equal(3, edit.Index);

        var target = new ObservableCollection<Item>(current);
        KeyedItems.Apply(target, edits);
        Assert.Equal([b, c, d, a], target.Select(item => item.Id));
    }

    [Fact]
    public void SingleMoveToFrontPlansOneMove()
    {
        Guid a = Guid.NewGuid();
        Guid b = Guid.NewGuid();
        Guid c = Guid.NewGuid();
        Guid d = Guid.NewGuid();

        ImmutableArray<Item> current = Snapshot((a, "a"), (b, "b"), (c, "c"), (d, "d"));
        ImmutableArray<Item> next = Snapshot((d, "d"), (a, "a"), (b, "b"), (c, "c"));

        IReadOnlyList<CollectionEdit<Item>> edits = KeyedItems.Plan(current, next, static item => item.Id);

        CollectionEdit<Item> edit = Assert.Single(edits);
        Assert.Equal(CollectionEditKind.Move, edit.Kind);
        Assert.Equal(3, edit.OldIndex);
        Assert.Equal(0, edit.Index);

        var target = new ObservableCollection<Item>(current);
        KeyedItems.Apply(target, edits);
        Assert.Equal([d, a, b, c], target.Select(item => item.Id));
    }

    [Fact]
    public void SingleMoveStillAppliesContentReplacements()
    {
        Guid a = Guid.NewGuid();
        Guid b = Guid.NewGuid();
        Guid c = Guid.NewGuid();

        ImmutableArray<Item> current = Snapshot((a, "a"), (b, "b"), (c, "c"));
        ImmutableArray<Item> next = Snapshot((b, "b2"), (c, "c2"), (a, "a2"));

        IReadOnlyList<CollectionEdit<Item>> edits = KeyedItems.Plan(current, next, static item => item.Id);

        Assert.Equal(4, edits.Count);
        Assert.Equal(CollectionEditKind.Move, edits[0].Kind);
        Assert.Equal(3, edits.Count(edit => edit.Kind == CollectionEditKind.Replace));

        var target = new ObservableCollection<Item>(current);
        KeyedItems.Apply(target, edits);
        Assert.Equal(["b2", "c2", "a2"], target.Select(item => item.Title));
    }

    [Fact]
    public void FullReverseStillUsesGeneralPlan()
    {
        Guid[] ids = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
        ImmutableArray<Item> current = Snapshot((ids[0], "a"), (ids[1], "b"), (ids[2], "c"), (ids[3], "d"));
        ImmutableArray<Item> next = Snapshot((ids[3], "d"), (ids[2], "c"), (ids[1], "b"), (ids[0], "a"));

        IReadOnlyList<CollectionEdit<Item>> edits = KeyedItems.Plan(current, next, static item => item.Id);

        Assert.True(edits.Count > 1);
        var target = new ObservableCollection<Item>(current);
        KeyedItems.Apply(target, edits);
        Assert.Equal([ids[3], ids[2], ids[1], ids[0]], target.Select(item => item.Id));
    }

    [Fact]
    public void LargePlanCapacityIsTrimmedToEditCount()
    {
        Guid[] ids = [.. Enumerable.Range(0, 5000).Select(_ => Guid.NewGuid())];
        var current = ImmutableArray.CreateBuilder<Item>(ids.Length);
        foreach (Guid id in ids)
            current.Add(new Item(id, "x"));

        ImmutableArray<Item> items = current.MoveToImmutable();
        var buffer = new KeyedPlanBuffer<Item, Guid>();

        // 整表逆序：产生约 5000 个操作，操作列表按 1.5x 增长后收缩到实际数量。
        ImmutableArray<Item> reversed = [.. items.Reverse()];
        IReadOnlyList<CollectionEdit<Item>> edits =
            KeyedItems.Plan(items, reversed, static item => item.Id, buffer);

        int retained = buffer.RetainedEditCapacity;
        Assert.True(retained >= 4_096, $"capacity={retained}");
        Assert.True(retained <= edits.Count + 1, $"capacity={retained}, edits={edits.Count}");

        buffer.Trim();
        Assert.Equal(retained, buffer.RetainedEditCapacity);
    }

    [Fact]
    public void StructuralChangeProducesRemovalInsertionAndMove()
    {
        Guid a = Guid.NewGuid();
        Guid b = Guid.NewGuid();
        Guid c = Guid.NewGuid();
        Guid d = Guid.NewGuid();

        ImmutableArray<Item> current = Snapshot((a, "a"), (b, "b"), (c, "c"));
        ImmutableArray<Item> next = Snapshot((c, "c"), (a, "a"), (d, "d"));

        IReadOnlyList<CollectionEdit<Item>> edits = KeyedItems.Plan(current, next, static item => item.Id);

        var target = new ObservableCollection<Item>(current);
        KeyedItems.Apply(target, edits);

        Assert.Equal([c, a, d], target.Select(item => item.Id));
    }

    [Fact]
    public void DuplicateKeysAreRejectedBeforeAnyChange()
    {
        Guid duplicate = Guid.NewGuid();
        ImmutableArray<Item> current = Snapshot((Guid.NewGuid(), "a"));
        ImmutableArray<Item> next = Snapshot((duplicate, "x"), (duplicate, "y"));

        Assert.Throws<ArgumentException>(() =>
            KeyedItems.Plan(current, next, static item => item.Id));
    }

    [Fact]
    public void DefaultSnapshotIsTreatedAsEmpty()
    {
        ImmutableArray<Item> current = Snapshot((Guid.NewGuid(), "a"));

        IReadOnlyList<CollectionEdit<Item>> edits = KeyedItems.Plan(
            current, default, static item => item.Id);

        CollectionEdit<Item> edit = Assert.Single(edits);
        Assert.Equal(CollectionEditKind.Remove, edit.Kind);
    }

    [Fact]
    public void CustomComparerControlsKeyIdentity()
    {
        ImmutableArray<Item> current = Snapshot((Guid.Empty, "a"));
        ImmutableArray<Item> next = Snapshot((Guid.Empty, "A"));

        IReadOnlyList<CollectionEdit<Item>> edits = KeyedItems.Plan(
            current,
            next,
            static item => item.Title,
            keyComparer: StringComparer.OrdinalIgnoreCase,
            itemComparer: EqualityComparer<Item>.Default);

        CollectionEdit<Item> edit = Assert.Single(edits);
        Assert.Equal(CollectionEditKind.Replace, edit.Kind);
        Assert.Equal("A", edit.Item!.Title);
    }

    [Fact]
    public void ApplyBatchHonoursOperationLimit()
    {
        var target = new ObservableCollection<TestRow>();
        var edits = new List<CollectionEdit<TestRow>>
        {
            new(CollectionEditKind.Insert, 0, Item: new TestRow("a")),
            new(CollectionEditKind.Insert, 1, Item: new TestRow("b")),
            new(CollectionEditKind.Insert, 2, Item: new TestRow("c"))
        };

        int cursor = KeyedItems.ApplyBatch(
            target, edits, 0, maxOperations: 2, timeBudget: TimeSpan.FromSeconds(1));

        Assert.Equal(2, cursor);
        Assert.Equal(2, target.Count);

        cursor = KeyedItems.ApplyBatch(
            target, edits, cursor, maxOperations: 2, timeBudget: TimeSpan.FromSeconds(1));

        Assert.Equal(3, cursor);
        Assert.Equal(3, target.Count);
    }

    [Fact]
    public void PlanObservesCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            KeyedItems.Plan<Item, Guid>(
                ImmutableArray<Item>.Empty,
                ImmutableArray<Item>.Empty,
                static item => item.Id,
                cancellationToken: cancellation.Token));
    }

    private sealed record TestRow(string Value);
}

public sealed class UiWorkSchedulerTests
{
    [Fact]
    public void PostedWorkRunsOnExecutionContext()
    {
        var context = new Testing.ManualExecutionContext();
        using var scheduler = new UiWorkScheduler(context, TimeSpan.FromMilliseconds(2));
        int runs = 0;

        scheduler.Post(() =>
        {
            runs++;
            return true;
        });

        Assert.Equal(0, runs);
        context.RunPending();

        Assert.Equal(1, runs);
        Assert.Equal(1, scheduler.CompletedWorkItems);
        Assert.Equal(0, scheduler.PendingWorkItems);
    }

    [Fact]
    public void IncompleteWorkIsRotatedToQueueTail()
    {
        var context = new Testing.ManualExecutionContext();
        using var scheduler = new UiWorkScheduler(context, TimeSpan.FromMilliseconds(2), maxWorkItemsPerSlice: 1);
        var order = new List<string>();
        int secondRuns = 0;

        scheduler.Post(() =>
        {
            secondRuns++;
            order.Add("a");
            return secondRuns >= 2;
        });

        scheduler.Post(() =>
        {
            order.Add("b");
            return true;
        });

        context.RunPending();

        Assert.Equal(["a", "b", "a"], order);
        Assert.Equal(2, secondRuns);
    }

    [Fact]
    public void ThrowingWorkIsReportedAndDropped()
    {
        var context = new Testing.ManualExecutionContext();
        var faults = new List<Diagnostics.RuntimeFault>();
        using var scheduler = new UiWorkScheduler(context, onError: faults.Add);

        scheduler.Post(() => throw new InvalidOperationException("boom"));

        context.RunPending();

        Assert.Equal(1, scheduler.FaultCount);
        Assert.Equal(1, scheduler.CompletedWorkItems);
        context.RunPending();
        Assert.Contains(faults, fault => fault.Code == "UiWorkFailed");
    }

    [Fact]
    public void DisposedSchedulerDropsQueuedWork()
    {
        var context = new Testing.ManualExecutionContext();
        var scheduler = new UiWorkScheduler(context, TimeSpan.FromMilliseconds(2));
        int runs = 0;

        scheduler.Post(() =>
        {
            runs++;
            return true;
        });
        scheduler.Dispose();
        context.RunPending();

        Assert.Equal(0, runs);
    }

    [Fact]
    public void SchedulerPostFailureIsReported()
    {
        var context = new Testing.ManualExecutionContext { RejectPosts = true };
        using var scheduler = new UiWorkScheduler(context);

        scheduler.Post(() => true);

        Assert.Equal(1, scheduler.FaultCount);
    }
}
