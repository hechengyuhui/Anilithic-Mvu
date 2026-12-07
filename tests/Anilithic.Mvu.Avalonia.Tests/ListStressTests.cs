using System.Collections.Immutable;
using Anilithic.Mvu.Testing;
using Avalonia.Controls;

namespace Anilithic.Mvu.Avalonia.Tests;

public sealed class ListStressTests
{
    private static ImmutableArray<Item> Build(int count, string prefix)
    {
        var builder = ImmutableArray.CreateBuilder<Item>(count);
        for (int i = 0; i < count; i++)
        {
            builder.Add(new Item(
                Guid.Parse($"00000000-0000-0000-0000-{(i + 1):D12}"),
                $"{prefix}-{i}"));
        }

        return builder.MoveToImmutable();
    }

    private static List<string> Titles(ListBinding<Item, Guid> binding) =>
        [.. binding.Items.Select(item => item.Title)];

    private static void PumpUntil(ListBinding<Item, Guid> binding, Func<bool> condition, ManualExecutionContext context)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (!condition() && DateTimeOffset.UtcNow < deadline)
        {
            context.RunPending();
            Thread.Sleep(5);
        }
    }

    [AvaloniaFact]
    public void LargeSnapshotSyncCompletesAndRepeatedSnapshotIsSkipped()
    {
        using var harness = new AvaloniaHarness();
        var scheduler = new UiWorkScheduler(harness.Context);
        using var scope = new BindingScope();
        var list = new ListBox();
        var binding = scope.Add(new ListBinding<Item, Guid>(
            list, static item => item.Id, scheduler: scheduler));

        ImmutableArray<Item> snapshot = Build(4000, "row");
        DateTimeOffset started = DateTimeOffset.UtcNow;

        binding.Offer(snapshot);
        PumpUntil(binding, () => binding.SyncCount == 1, harness.Context);

        Assert.Equal(4000, binding.Items.Count);
        Assert.Equal("row-0", binding.Items[0].Title);
        Assert.Equal("row-3999", binding.Items[3999].Title);
        Assert.True(DateTimeOffset.UtcNow - started < TimeSpan.FromSeconds(10));

        long syncs = binding.SyncCount;
        binding.Offer(snapshot);
        harness.Context.RunPending();

        Assert.Equal(syncs, binding.SyncCount);
        scheduler.Dispose();
    }

    [AvaloniaFact]
    public void SupersededBackgroundPlanAppliesLatestSnapshot()
    {
        using var harness = new AvaloniaHarness();
        var scheduler = new UiWorkScheduler(harness.Context);
        using var scope = new BindingScope();
        var list = new ListBox();
        var binding = scope.Add(new ListBinding<Item, Guid>(
            list, static item => item.Id, scheduler: scheduler));

        ImmutableArray<Item> first = Build(4000, "old");
        ImmutableArray<Item> second = [.. first.Reverse()];

        // 第一次计划还在后台计算时提交新快照：应取消过期计划并最终显示最新快照。
        binding.Offer(first);
        binding.Offer(second);

        PumpUntil(
            binding,
            () => binding.Items.Count == second.Length && binding.Items[0].Title == "old-3999",
            harness.Context);

        Assert.Equal(second.Length, binding.Items.Count);
        Assert.Equal("old-3999", binding.Items[0].Title);
        Assert.Equal("old-0", binding.Items[^1].Title);
        scheduler.Dispose();
    }

    [AvaloniaFact]
    public void StalePlanFailureDoesNotDropLatestSnapshot()
    {
        using var harness = new AvaloniaHarness();
        var scheduler = new UiWorkScheduler(harness.Context);
        using var scope = new BindingScope();
        var list = new ListBox();
        var binding = scope.Add(new ListBinding<Item, Guid>(
            list, static item => item.Id, scheduler: scheduler));

        // 大于内联阈值，确保在后台计算；重复业务键让计划抛出 ArgumentException。
        var duplicate = ImmutableArray.CreateBuilder<Item>(300);
        for (int i = 0; i < 300; i++)
        {
            int id = i == 0 ? 1 : i; // 第一项与第二项重复
            duplicate.Add(new Item(Guid.Parse($"00000000-0000-0000-0000-{id:D12}"), $"dup-{i}"));
        }

        ImmutableArray<Item> valid = Build(300, "ok");

        binding.Offer(duplicate.MoveToImmutable());
        binding.Offer(valid);

        PumpUntil(
            binding,
            () => binding.Items.Count == valid.Length && binding.Items[0].Title == "ok-0",
            harness.Context);

        Assert.Equal(valid.Length, binding.Items.Count);
        Assert.Equal("ok-0", binding.Items[0].Title);
        scheduler.Dispose();
    }

    [AvaloniaFact]
    public void ManySequentialSnapshotsCompleteWithoutStalling()
    {
        using var harness = new AvaloniaHarness();
        var scheduler = new UiWorkScheduler(harness.Context);
        using var scope = new BindingScope();
        var list = new ListBox();
        var binding = scope.Add(new ListBinding<Item, Guid>(
            list, static item => item.Id, scheduler: scheduler));

        ImmutableArray<Item> snapshot = Build(500, "seq");
        for (int round = 0; round < 30; round++)
        {
            // 轮换顺序，触发结构变化。
            snapshot = [.. snapshot.Skip(1), snapshot[0]];
            binding.Offer(snapshot);
            PumpUntil(binding, () => binding.Items.Count == snapshot.Length && binding.Items[0].Id == snapshot[0].Id, harness.Context);
        }

        Assert.Equal(snapshot.Length, binding.Items.Count);
        Assert.Equal(snapshot[0].Title, binding.Items[0].Title);
        Assert.True(binding.SyncCount >= 30);
        scheduler.Dispose();
    }
}
