using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Anilithic.Mvu.Testing;

namespace Anilithic.Mvu.Perf;

/// <summary>运行时微基准：消息循环、投影、列表差异、诊断与调度器。</summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        bool quick = args.Contains("--quick", StringComparer.OrdinalIgnoreCase);
        int scale = quick ? 1 : 10;

        int soakIndex = Array.FindIndex(args, argument =>
            string.Equals(argument, "--soak", StringComparison.OrdinalIgnoreCase));

        if (soakIndex >= 0)
        {
            int seconds = 15;
            if (soakIndex + 1 < args.Length && int.TryParse(args[soakIndex + 1], out int parsed))
                seconds = parsed;

            return Soak.Run(seconds);
        }

        Console.WriteLine("Anilithic.Mvu micro-benchmarks");
        Console.WriteLine($"Runtime : {RuntimeInformation.FrameworkDescription}");
        Console.WriteLine($"OS      : {RuntimeInformation.OSDescription}");
        Console.WriteLine($"Cores   : {Environment.ProcessorCount}");
        Console.WriteLine($"GC      : {(System.Runtime.GCSettings.IsServerGC ? "server" : "workstation")}, latency={System.Runtime.GCSettings.LatencyMode}");
        Console.WriteLine($"Scale   : {(quick ? "quick (1x)" : "full (10x)")}");
        Console.WriteLine();
        Console.WriteLine($"{"scenario",-44}{"ops",14}{"elapsed ms",12}{"ops/s",16}{"B/op",10}");

        RunDispatchPump(30_000 * scale);
        RunBurst(200 * scale, 128);
        RunCoalescing(200_000 * scale);
        RunSubscribers(64, 20_000 * scale);
        RunSyncEffects(50_000 * scale);
        RunFaultFlood(5_000 * scale);
        RunScheduler(100_000 * scale);
        RunMemoryRetention();
        RunSchedulerRetention();
        RunUiThreadBudgets();
        RunPlanScenarios();
        RunApply();

        Console.WriteLine();
        Console.WriteLine("Done.");
        return 0;
    }

    private static void RunDispatchPump(int count)
    {
        var context = new ManualExecutionContext();
        var store = new Store<PerfModel, PerfMsg>(
            PerfModel.Empty,
            PerfUpdate.Apply,
            context,
            options: new StoreOptions { MessageCapacity = 1024 });

        // 每次投递都让 Drain 跑完：模拟“用户操作 → 处理 → 下一次操作”的逐条路径。
        long allocated = 0;
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < count; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            store.TryDispatch(PerfMsg.Increment.Instance);
            context.RunPending();
            allocated += GC.GetAllocatedBytesForCurrentThread() - before;
        }

        watch.Stop();
        Report("dispatch + drain per message", count, watch.Elapsed, allocated);
        store.Dispose();
    }

    private static void RunBurst(int batches, int batchSize)
    {
        var context = new ManualExecutionContext();
        var store = new Store<PerfModel, PerfMsg>(
            PerfModel.Empty,
            PerfUpdate.Apply,
            context,
            options: new StoreOptions { MessageCapacity = batchSize + 8 });

        long allocated = 0;
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < batches; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int j = 0; j < batchSize; j++)
                store.TryDispatch(PerfMsg.Increment.Instance);

            context.RunPending();
            allocated += GC.GetAllocatedBytesForCurrentThread() - before;
        }

        watch.Stop();
        int total = batches * batchSize;
        Report($"burst dispatch (batch={batchSize})", total, watch.Elapsed, allocated);
        store.Dispose();
    }

    private static void RunCoalescing(int count)
    {
        var context = new ManualExecutionContext();
        var store = new Store<PerfModel, PerfMsg>(
            PerfModel.Empty,
            PerfUpdate.Apply,
            context,
            options: new StoreOptions { MessageCapacity = 4096 });

        long allocated = 0;
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < count; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            store.TryDispatchLatest("counter", PerfMsg.Increment.Instance);
            if ((i & 31) == 0)
                context.RunPending();
            allocated += GC.GetAllocatedBytesForCurrentThread() - before;
        }

        context.RunPending();
        watch.Stop();
        Report("TryDispatchLatest (tail coalescing)", count, watch.Elapsed, allocated);
        Console.WriteLine($"    coalesced={store.Metrics.TotalCoalesced:N0}, processed={store.Model.Count:N0}");
        store.Dispose();
    }

    private static void RunSubscribers(int subscribers, int messages)
    {
        var context = new ManualExecutionContext();
        var store = new Store<PerfModel, PerfMsg>(
            PerfModel.Empty,
            PerfUpdate.Apply,
            context,
            options: new StoreOptions { MessageCapacity = 1024 });

        long observed = 0;
        var subscriptions = new List<IDisposable>(subscribers);
        for (int i = 0; i < subscribers; i++)
            subscriptions.Add(store.Subscribe(_ => observed++));

        context.RunPending();

        var watch = Stopwatch.StartNew();
        for (int i = 0; i < messages; i++)
        {
            store.TryDispatch(PerfMsg.Increment.Instance);
            if ((i & 31) == 0)
                context.RunPending();
        }

        context.RunPending();
        watch.Stop();

        Report("state notifications", (int)(subscribers * (long)messages), watch.Elapsed, 0);
        Console.WriteLine($"    subscriptions={subscribers}, callback invocations={observed:N0}");
        foreach (IDisposable subscription in subscriptions)
            subscription.Dispose();

        store.Dispose();
    }

    private static void RunSyncEffects(int count)
    {
        var context = new ManualExecutionContext();
        using var supervisor = new EffectSupervisor();
        var store = new Store<PerfModel, PerfMsg>(
            PerfModel.Empty,
            PerfUpdate.Apply,
            context,
            effectSupervisor: supervisor,
            options: new StoreOptions { MessageCapacity = 1024 });

        var request = new EffectRequest<PerfMsg>(
            "perf",
            _ => Task.FromResult<PerfMsg>(PerfMsg.Increment.Instance),
            _ => PerfMsg.Increment.Instance,
            _ => PerfMsg.Increment.Instance,
            EffectMode.Parallel);

        var message = new PerfMsg.RunEffect(request);
        long allocated = 0;
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < count; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            store.TryDispatch(message);
            context.RunPending();
            allocated += GC.GetAllocatedBytesForCurrentThread() - before;
        }

        watch.Stop();
        Report("synchronous effect terminal", count, watch.Elapsed, allocated);
        Console.WriteLine($"    active={store.Metrics.ActiveEffects}, accepted={store.Metrics.AcceptedOperations}, reservations={store.Metrics.TerminalReservations}");
        store.Dispose();
    }

    private static void RunFaultFlood(int count)
    {
        var context = new ManualExecutionContext();
        int delivered = 0;
        var store = new Store<PerfModel, PerfMsg>(
            PerfModel.Empty,
            PerfUpdate.Apply,
            context,
            onError: _ => delivered++,
            options: new StoreOptions { MessageCapacity = 4096, DiagnosticCapacity = 8 });

        var message = new PerfMsg.Throw();
        long allocated = 0;
        var watch = Stopwatch.StartNew();

        for (int i = 0; i < count; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            store.TryDispatch(message);
            if ((i & 63) == 63)
                context.RunPending();
            allocated += GC.GetAllocatedBytesForCurrentThread() - before;
        }

        context.RunPending();
        watch.Stop();

        Report("update faults + bounded diagnostics", count, watch.Elapsed, allocated);
        Console.WriteLine($"    delivered={delivered:N0}, dropped={store.Metrics.TotalFaultsDropped:N0}, total={store.Metrics.TotalFaults:N0}");
        store.Dispose();
    }

    private static void RunMemoryRetention()
    {
        var context = new ManualExecutionContext();
        var store = new Store<PerfModel, PerfMsg>(
            PerfModel.Empty,
            PerfUpdate.Apply,
            context,
            options: new StoreOptions { MessageCapacity = 500_000 });

        for (int i = 0; i < 200_000; i++)
            store.TryDispatch(PerfMsg.Increment.Instance);

        long peakCapacity = store.Metrics.QueueCapacity;
        long peakMemory = GC.GetTotalMemory(forceFullCollection: true);

        context.RunPending();

        long drainedCapacity = store.Metrics.QueueCapacity;
        long drainedMemory = GC.GetTotalMemory(forceFullCollection: true);

        Console.WriteLine();
        Console.WriteLine($"queue burst retention: capacity {peakCapacity:N0} -> {drainedCapacity:N0}; " +
                          $"managed {(double)peakMemory / 1024 / 1024:F1} MB -> {(double)drainedMemory / 1024 / 1024:F1} MB");
        store.Dispose();
    }

    private static void RunSchedulerRetention()
    {
        var context = new ManualExecutionContext();
        var scheduler = new UiWorkScheduler(context);

        for (int i = 0; i < 100_000; i++)
            scheduler.Post(static () => true);

        int peakPending = scheduler.PeakPendingWorkItems;
        long peakMemory = GC.GetTotalMemory(forceFullCollection: true);

        context.RunPending();
        scheduler.Dispose();

        long drainedMemory = GC.GetTotalMemory(forceFullCollection: true);

        Console.WriteLine($"scheduler burst retention: peak pending {peakPending:N0}; " +
                          $"managed {(double)peakMemory / 1024 / 1024:F1} MB -> {(double)drainedMemory / 1024 / 1024:F1} MB");
        Console.WriteLine();
    }

    private static void RunScheduler(int count)
    {
        var context = new ManualExecutionContext();
        using var scheduler = new UiWorkScheduler(context, TimeSpan.FromMilliseconds(4), maxWorkItemsPerSlice: 128);

        var watch = Stopwatch.StartNew();
        for (int i = 0; i < count; i++)
            scheduler.Post(static () => true);

        context.RunPending();
        watch.Stop();

        Report("shared UI work items", count, watch.Elapsed, 0);
        Console.WriteLine($"    completed={scheduler.CompletedWorkItems:N0}, pending={scheduler.PendingWorkItems}");
    }

    private static void RunUiThreadBudgets()
    {
        Console.WriteLine();
        Console.WriteLine("UI-thread synchronous segments (max over samples):");

        // 1. Drain 批次：32 条消息。
        var context = new ManualExecutionContext();
        var store = new Store<PerfModel, PerfMsg>(
            PerfModel.Empty,
            PerfUpdate.Apply,
            context,
            options: new StoreOptions { MessageCapacity = 256, DrainBatchSize = 32 });

        double drainMax = 0;
        for (int i = 0; i < 500; i++)
        {
            for (int j = 0; j < 32; j++)
                store.TryDispatch(PerfMsg.Increment.Instance);

            var watch = Stopwatch.StartNew();
            context.RunPending(1);
            watch.Stop();
            drainMax = Math.Max(drainMax, watch.Elapsed.TotalMilliseconds);
        }

        Console.WriteLine($"  drain batch (32 messages)         max {drainMax:F3} ms");
        store.Dispose();

        // 2. 列表 Apply 切片：32 个原生集合操作。
        var target = new ObservableCollection<PerfItem>();
        var edits = new List<CollectionEdit<PerfItem>>(32);
        for (int i = 0; i < 32; i++)
            edits.Add(new CollectionEdit<PerfItem>(CollectionEditKind.Insert, i, Item: new PerfItem(Guid.NewGuid(), "x")));

        double applyMax = 0;
        for (int i = 0; i < 500; i++)
        {
            target.Clear();
            var watch = Stopwatch.StartNew();
            _ = KeyedItems.ApplyBatch(target, edits, 0, 32, TimeSpan.FromMilliseconds(2));
            watch.Stop();
            applyMax = Math.Max(applyMax, watch.Elapsed.TotalMilliseconds);
        }

        Console.WriteLine($"  list apply slice (32 operations)  max {applyMax:F3} ms");

        // 3. 通知轮次：64 个订阅者。
        var notifyContext = new ManualExecutionContext();
        var notifyStore = new Store<PerfModel, PerfMsg>(
            PerfModel.Empty,
            PerfUpdate.Apply,
            notifyContext,
            options: new StoreOptions { MessageCapacity = 64 });

        var subscriptions = new List<IDisposable>();
        for (int i = 0; i < 64; i++)
            subscriptions.Add(notifyStore.Subscribe(static _ => { }));

        notifyContext.RunPending();

        double notifyMax = 0;
        for (int i = 0; i < 500; i++)
        {
            notifyStore.TryDispatch(PerfMsg.Increment.Instance);
            var watch = Stopwatch.StartNew();
            notifyContext.RunPending(1);
            watch.Stop();
            notifyMax = Math.Max(notifyMax, watch.Elapsed.TotalMilliseconds);
        }

        Console.WriteLine($"  notification round (64 subscribers) max {notifyMax:F3} ms");

        foreach (IDisposable subscription in subscriptions)
            subscription.Dispose();

        notifyStore.Dispose();

        // 4. 共享 UI 调度切片：预算 4 ms，工作项每次阻塞 1 ms。
        var sliceContext = new ManualExecutionContext();
        var scheduler = new UiWorkScheduler(sliceContext, TimeSpan.FromMilliseconds(4), maxWorkItemsPerSlice: 32);
        for (int i = 0; i < 24; i++)
            scheduler.Post(static () =>
            {
                Thread.Sleep(1);
                return true;
            });

        double sliceMax = 0;
        while (scheduler.PendingWorkItems > 0)
        {
            var watch = Stopwatch.StartNew();
            sliceContext.RunPending(1);
            watch.Stop();
            sliceMax = Math.Max(sliceMax, watch.Elapsed.TotalMilliseconds);
        }

        Console.WriteLine($"  shared UI slice (budget 4 ms)     max {sliceMax:F3} ms");
        scheduler.Dispose();
        Console.WriteLine();
    }

    private static void RunPlanScenarios()
    {
        foreach (int size in new[] { 1_000, 10_000 })
        {
            ImmutableArray<PerfItem> items = BuildItems(size);
            var currentList = new List<PerfItem>(items);

            MeasurePlan($"plan identical ({size})", currentList, items);

            var sameKeysChanged = ImmutableArray.CreateBuilder<PerfItem>(size);
            foreach (PerfItem item in items)
                sameKeysChanged.Add(item with { Title = item.Title + "!" });

            MeasurePlan($"plan same keys, replace ({size})", currentList, sameKeysChanged.MoveToImmutable());

            var moved = ImmutableArray.CreateBuilder<PerfItem>(size);
            moved.Add(items[size - 1]);
            for (int i = 0; i < size - 1; i++)
                moved.Add(items[i]);

            MeasurePlan($"plan move last → first ({size})", currentList, moved.MoveToImmutable());

            var rotated = ImmutableArray.CreateBuilder<PerfItem>(size);
            for (int i = 1; i < size; i++)
                rotated.Add(items[i]);

            rotated.Add(items[0]);
            MeasurePlan($"plan rotate one ({size})", currentList, rotated.MoveToImmutable());

            var reversed = ImmutableArray.CreateBuilder<PerfItem>(size);
            for (int i = size - 1; i >= 0; i--)
                reversed.Add(items[i]);

            MeasurePlan($"plan reverse ({size})", currentList, reversed.MoveToImmutable());
        }
    }

    private static void MeasurePlan(string name, IReadOnlyList<PerfItem> current, ImmutableArray<PerfItem> next)
    {
        // 使用复用工作区（ListBinding 的实际用法），并预热一次避免 JIT 与首次扩容计入测量。
        var buffer = new KeyedPlanBuffer<PerfItem, Guid>();
        _ = KeyedItems.Plan(current, next, static item => item.Id, buffer);

        long before = GC.GetAllocatedBytesForCurrentThread();
        var watch = Stopwatch.StartNew();
        IReadOnlyList<CollectionEdit<PerfItem>> edits = KeyedItems.Plan(
            current, next, static item => item.Id, buffer);
        watch.Stop();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Report(name, next.Length, watch.Elapsed, allocated);
        Console.WriteLine($"    edits={edits.Count:N0}, plan allocated={allocated / 1024.0:F1} KB");
    }

    private static void RunApply()
    {
        const int size = 10_000;
        ImmutableArray<PerfItem> items = BuildItems(size);
        var target = new ObservableCollection<PerfItem>();
        var edits = new List<CollectionEdit<PerfItem>>(size);
        for (int i = 0; i < size; i++)
            edits.Add(new CollectionEdit<PerfItem>(CollectionEditKind.Insert, i, Item: items[i]));

        long before = GC.GetAllocatedBytesForCurrentThread();
        var watch = Stopwatch.StartNew();
        int cursor = 0;
        while (cursor < edits.Count)
            cursor = KeyedItems.ApplyBatch(target, edits, cursor, 512, TimeSpan.FromSeconds(5));

        watch.Stop();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Report("apply 10k inserts (notifications)", size, watch.Elapsed, allocated);
        Console.WriteLine($"    count={target.Count:N0}, apply allocated={allocated / 1024.0:F1} KB");
    }

    private static ImmutableArray<PerfItem> BuildItems(int size)
    {
        var builder = ImmutableArray.CreateBuilder<PerfItem>(size);
        for (int i = 0; i < size; i++)
            builder.Add(new PerfItem(Guid.NewGuid(), "item-" + i));

        return builder.MoveToImmutable();
    }

    private static void Report(string name, int operations, TimeSpan elapsed, long allocatedBytes)
    {
        double opsPerSecond = elapsed.TotalSeconds > 0 ? operations / elapsed.TotalSeconds : 0;
        double bytesPerOperation = operations > 0 ? (double)allocatedBytes / operations : 0;
        Console.WriteLine($"{name,-44}{operations,14:N0}{elapsed.TotalMilliseconds,12:F1}{opsPerSecond,16:N0}{bytesPerOperation,10:F1}");
    }
}

internal sealed record PerfModel(int Count)
{
    public static PerfModel Empty { get; } = new(0);
}

internal abstract record PerfMsg
{
    public sealed record Increment : PerfMsg
    {
        public static Increment Instance { get; } = new();
    }

    public sealed record RunEffect(EffectRequest<PerfMsg> Request) : PerfMsg;

    public sealed record Throw : PerfMsg;
}

internal static class PerfUpdate
{
    public static Transition<PerfModel, PerfMsg> Apply(PerfModel model, PerfMsg message) =>
        message switch
        {
            PerfMsg.Increment => new(model with { Count = model.Count + 1 }),
            PerfMsg.RunEffect run => new(model, run.Request),
            PerfMsg.Throw => throw new InvalidOperationException("perf fault"),
            _ => throw new ArgumentOutOfRangeException(nameof(message))
        };
}

internal sealed record PerfItem(Guid Id, string Title);
