using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Diagnostics;
using Anilithic.Mvu.Testing;

namespace Anilithic.Mvu.Perf;

/// <summary>
/// 持续负载脚本：消息、订阅、同步/超时/Latest Effect、故障、共享 UI 调度与 1 万项列表同步，
/// 用于 dotnet-gcdump / dotnet-dump / dotnet-counters 采内存快照与分配率。
/// </summary>
internal static class Soak
{
    private const int ListSize = 10_000;

    private static readonly string HoldPath = Path.Combine(Path.GetTempPath(), "anilithic-mvu-soak.hold");

    public static int Run(int seconds)
    {
        TryDeleteHoldFile();
        int diagnostics = 0;
        var context = new ManualExecutionContext();
        using var supervisor = new EffectSupervisor(16);
        var store = new Store<PerfModel, PerfMsg>(
            PerfModel.Empty,
            PerfUpdate.Apply,
            context,
            onError: _ => diagnostics++,
            effectSupervisor: supervisor,
            options: new StoreOptions
            {
                MessageCapacity = 4096,
                MaxActiveEffects = 8,
                MaxPendingEffects = 32,
                MaxAcceptedOperations = 40,
                MaxTerminalReservations = 64,
                DiagnosticCapacity = 32
            });

        var subscriptions = new List<IDisposable>(64);
        for (int i = 0; i < 64; i++)
            subscriptions.Add(store.Subscribe(static _ => { }));

        using var scheduler = new UiWorkScheduler(context);
        var buffer = new KeyedPlanBuffer<PerfItem, Guid>();
        var items = BuildItems(ListSize);
        var displayed = items;
        var target = new ObservableCollection<PerfItem>(displayed);

        var syncEffect = new EffectRequest<PerfMsg>(
            "sync",
            static _ => Task.FromResult<PerfMsg>(PerfMsg.Increment.Instance),
            static _ => PerfMsg.Increment.Instance,
            static _ => PerfMsg.Increment.Instance);

        var latestEffect = new EffectRequest<PerfMsg>(
            "latest",
            static async cancellationToken =>
            {
                await Task.Delay(5_000, cancellationToken).ConfigureAwait(false);
                return PerfMsg.Increment.Instance;
            },
            static _ => PerfMsg.Increment.Instance,
            static _ => PerfMsg.Increment.Instance,
            EffectMode.Latest,
            TimeSpan.FromMilliseconds(500));

        var timeoutEffect = new EffectRequest<PerfMsg>(
            "timeout",
            static async cancellationToken =>
            {
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
                return PerfMsg.Increment.Instance;
            },
            static _ => PerfMsg.Increment.Instance,
            static _ => PerfMsg.Increment.Instance,
            EffectMode.Parallel,
            TimeSpan.FromMilliseconds(20));

        var stopwatch = Stopwatch.StartNew();
        long iterations = 0;
        long listSyncs = 0;
        long allocPump = 0;
        long allocScheduler = 0;
        long allocEffectDispatch = 0;
        long allocFaultDispatch = 0;
        long allocSnapshot = 0;
        long allocPlan = 0;
        long allocApply = 0;

        void RunChunk()
        {
            for (int i = 0; i < 128; i++)
            {
                iterations++;

                store.TryDispatch(PerfMsg.Increment.Instance);

                if ((iterations % 32) == 0)
                {
                    long beforePump = GC.GetAllocatedBytesForCurrentThread();
                    context.RunPending();
                    allocPump += GC.GetAllocatedBytesForCurrentThread() - beforePump;
                }

                if ((iterations % 64) == 0)
                {
                    long beforeScheduler = GC.GetAllocatedBytesForCurrentThread();
                    scheduler.Post(static () => true);
                    allocScheduler += GC.GetAllocatedBytesForCurrentThread() - beforeScheduler;
                }

                if ((iterations % 50) == 0)
                {
                    long beforeEffect = GC.GetAllocatedBytesForCurrentThread();
                    store.TryDispatch(new PerfMsg.RunEffect(latestEffect));
                    allocEffectDispatch += GC.GetAllocatedBytesForCurrentThread() - beforeEffect;
                }

                if ((iterations % 200) == 0)
                {
                    long beforeEffect = GC.GetAllocatedBytesForCurrentThread();
                    store.TryDispatch(new PerfMsg.RunEffect(timeoutEffect));
                    allocEffectDispatch += GC.GetAllocatedBytesForCurrentThread() - beforeEffect;
                }

                if ((iterations % 20) == 0)
                {
                    long beforeEffect = GC.GetAllocatedBytesForCurrentThread();
                    store.TryDispatch(new PerfMsg.RunEffect(syncEffect));
                    allocEffectDispatch += GC.GetAllocatedBytesForCurrentThread() - beforeEffect;
                }

                if ((iterations % 500) == 0)
                {
                    long beforeFault = GC.GetAllocatedBytesForCurrentThread();
                    store.TryDispatch(new PerfMsg.Throw());
                    allocFaultDispatch += GC.GetAllocatedBytesForCurrentThread() - beforeFault;
                }

                if ((iterations % 100) == 0)
                {
                    long beforeSnapshot = GC.GetAllocatedBytesForCurrentThread();

                    // 轮换一项，产生一次 Move/Replace；每 5000 次做一次整表逆序。
                    ImmutableArray<PerfItem> next;
                    if ((iterations % 5_000) == 0)
                    {
                        var reversed = ImmutableArray.CreateBuilder<PerfItem>(displayed.Length);
                        for (int index = displayed.Length - 1; index >= 0; index--)
                            reversed.Add(displayed[index]);

                        next = reversed.MoveToImmutable();
                    }
                    else
                    {
                        var rotated = ImmutableArray.CreateBuilder<PerfItem>(displayed.Length);
                        for (int index = 1; index < displayed.Length; index++)
                            rotated.Add(displayed[index]);

                        rotated.Add(displayed[0]);
                        next = rotated.MoveToImmutable();
                    }

                    allocSnapshot += GC.GetAllocatedBytesForCurrentThread() - beforeSnapshot;

                    long beforePlan = GC.GetAllocatedBytesForCurrentThread();
                    IReadOnlyList<CollectionEdit<PerfItem>> edits =
                        KeyedItems.Plan(displayed, next, static item => item.Id, buffer);
                    allocPlan += GC.GetAllocatedBytesForCurrentThread() - beforePlan;

                    long beforeApply = GC.GetAllocatedBytesForCurrentThread();
                    int cursor = 0;
                    while (cursor < edits.Count)
                        cursor = KeyedItems.ApplyBatch(target, edits, cursor, 512, TimeSpan.FromMilliseconds(2));
                    allocApply += GC.GetAllocatedBytesForCurrentThread() - beforeApply;

                    displayed = next;
                    listSyncs++;
                }

                if ((iterations % 4_096) == 0)
                    context.RunPending();
            }

            context.RunPending();
        }

        // 预热，让 JIT、集合扩容与工作区达到稳定状态。
        while (stopwatch.Elapsed.TotalSeconds < 2)
            RunChunk();

        Console.WriteLine($"SOAK_READY pid={Environment.ProcessId} listSyncs={listSyncs} diagnostics={diagnostics}");
        Console.Out.Flush();

        while (stopwatch.Elapsed.TotalSeconds < seconds)
        {
            if (File.Exists(HoldPath))
                Hold();

            RunChunk();
        }

        // 让超时/取消任务退出并清空队列。
        Settle();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        StoreMetrics metrics = store.Metrics;
        Console.WriteLine(
            $"SOAK_DONE iterations={iterations} listSyncs={listSyncs} diagnostics={diagnostics} " +
            $"managedMB={GC.GetTotalMemory(false) / 1024.0 / 1024.0:F1} " +
            $"gc={GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)} " +
            $"queue={metrics.QueueLength}/{metrics.QueueCapacity} active={metrics.ActiveEffects} " +
            $"pending={metrics.PendingEffects} accepted={metrics.AcceptedOperations} " +
            $"reservations={metrics.TerminalReservations} cancelled={metrics.CancelledNotExited} " +
            $"subs={metrics.ActiveSubscriptions}");
        PrintAllocations("SOAK_ALLOC");

        foreach (IDisposable subscription in subscriptions)
            subscription.Dispose();

        store.Dispose();
        TryDeleteHoldFile();
        return 0;

        void PrintAllocations(string prefix)
        {
            Console.WriteLine(
                $"{prefix} pump={allocPump:N0} snapshot={allocSnapshot:N0} plan={allocPlan:N0} " +
                $"apply={allocApply:N0} scheduler={allocScheduler:N0} effectMsg={allocEffectDispatch:N0} " +
                $"faultMsg={allocFaultDispatch:N0} iterations={iterations}");
            Console.Out.Flush();
        }

        // 外部创建 hold 文件后停止生成新工作、等待 Effect 退出并强制 GC，
        // 打印 SOAK_HELD 供 gcdump / dotnet-dump 采集稳定的活对象快照。
        void Hold()
        {
            Settle();

            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);

            StoreMetrics held = store.Metrics;
            Console.WriteLine(
                $"SOAK_HELD iterations={iterations} managedMB={GC.GetTotalMemory(false) / 1024.0 / 1024.0:F1} " +
                $"queue={held.QueueLength}/{held.QueueCapacity} active={held.ActiveEffects} " +
                $"pending={held.PendingEffects} accepted={held.AcceptedOperations} " +
                $"reservations={held.TerminalReservations} cancelled={held.CancelledNotExited} " +
                $"subs={held.ActiveSubscriptions} listSyncs={listSyncs}");
            PrintAllocations("SOAK_ALLOC");

            while (File.Exists(HoldPath))
            {
                context.RunPending();
                Thread.Sleep(50);
            }

            Console.WriteLine("SOAK_RESUMED");
            Console.Out.Flush();
        }

        void Settle()
        {
            for (int i = 0; i < 200; i++)
            {
                context.RunPending();
                if (store.Metrics.ActiveEffects == 0 && store.Metrics.PendingEffects == 0)
                    break;

                Thread.Sleep(10);
            }

            context.RunPending();
        }
    }

    private static void TryDeleteHoldFile()
    {
        try
        {
            if (File.Exists(HoldPath))
                File.Delete(HoldPath);
        }
        catch (IOException)
        {
            // 忽略临时文件竞争。
        }
    }

    private static ImmutableArray<PerfItem> BuildItems(int count)
    {
        var builder = ImmutableArray.CreateBuilder<PerfItem>(count);
        for (int i = 0; i < count; i++)
            builder.Add(new PerfItem(Guid.NewGuid(), "item-" + i));

        return builder.MoveToImmutable();
    }
}
