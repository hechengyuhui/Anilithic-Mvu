using System.Collections.Immutable;
using System.Collections.ObjectModel;
using Anilithic.Mvu.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;

namespace Anilithic.Mvu.Avalonia;

/// <summary>
/// 把不可变条目快照连接到原生列表，按业务键计算删除、移动、插入与替换。
/// </summary>
/// <remarks>
/// <para>
/// 绑定持有稳定的 <see cref="ObservableCollection{T}"/> 并把它设置为控件的 ItemsSource；
/// 后续快照通过集合通知传播，控件身份与 ItemsSource 身份保持不变。
/// </para>
/// <para>
/// 同步分两步：先按业务键计算操作计划（较大计划在线程池完成），再在 UI 执行上下文中按共享预算分片应用。
/// 每个列表保留一个应用中的目标和一个最新待处理目标，新快照覆盖尚未开始的旧目标。
/// </para>
/// </remarks>
/// <typeparam name="TItem">条目类型。</typeparam>
/// <typeparam name="TKey">业务键类型。</typeparam>
public sealed class ListBinding<TItem, TKey> : IDisposable
    where TItem : class
    where TKey : notnull
{
    /// <summary>超过该条目数时把差异计算放到后台。</summary>
    public const int InlinePlanThreshold = 256;

    /// <summary>单次应用切片最多执行的原生集合操作数量。</summary>
    public const int MaxApplyOperationsPerSlice = 32;

    private static readonly TimeSpan ApplySliceBudget = TimeSpan.FromMilliseconds(2);

    private readonly ItemsControl _owner;
    private readonly SelectingItemsControl? _selection;
    private readonly Func<TItem, TKey> _key;
    private readonly IEqualityComparer<TKey> _keyComparer;
    private readonly IEqualityComparer<TItem> _itemComparer;
    private readonly UiWorkScheduler? _scheduler;
    private readonly ErrorBoundary? _boundary;
    private readonly ObservableCollection<TItem> _items = [];
    private readonly KeyedPlanBuffer<TItem, TKey> _planBuffer;
    private readonly Action _applySlicesAction;
    private readonly Func<bool> _applySlicesWork;
    private readonly object _gate = new();
    private ImmutableArray<TItem> _displayed = [];
    private ImmutableArray<TItem> _target = [];
    private ImmutableArray<TItem> _planned = [];
    private ImmutableArray<TItem> _lastOffered = [];
    private bool _hasTarget;
    private IReadOnlyList<CollectionEdit<TItem>>? _edits;
    private int _cursor;
    private int _syncing;
    private int _applying;
    private int _invalidated;
    private int _disposed;
    private TKey? _selectedKey;
    private bool _hasSelectedKey;
    private long _syncCount;

    /// <summary>创建列表绑定并设置控件的 ItemsSource。</summary>
    /// <param name="owner">承载条目的列表控件。</param>
    /// <param name="key">业务键选择器；整个生命周期内必须保持一致。</param>
    /// <param name="keyComparer">业务键比较器；为 <see langword="null"/> 时使用默认比较器。</param>
    /// <param name="itemComparer">条目比较器；为 <see langword="null"/> 时使用默认比较器。</param>
    /// <param name="scheduler">共享 UI 工作调度器；为 <see langword="null"/> 时直接使用 Dispatcher。</param>
    /// <param name="errorBoundary">局部错误边界；为 <see langword="null"/> 时故障进入 <see cref="MvuAvaloniaDiagnostics"/>。</param>
    public ListBinding(
        ItemsControl owner,
        Func<TItem, TKey> key,
        IEqualityComparer<TKey>? keyComparer = null,
        IEqualityComparer<TItem>? itemComparer = null,
        UiWorkScheduler? scheduler = null,
        ErrorBoundary? errorBoundary = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(key);

        _owner = owner;
        _key = key;
        _keyComparer = keyComparer ?? EqualityComparer<TKey>.Default;
        _itemComparer = itemComparer ?? EqualityComparer<TItem>.Default;
        _planBuffer = new KeyedPlanBuffer<TItem, TKey>(_keyComparer, _itemComparer);
        _applySlicesAction = ApplySlices;
        _applySlicesWork = ApplySlicesWork;
        _scheduler = scheduler;
        _boundary = errorBoundary;

        _owner.ItemsSource = _items;
        if (_owner is SelectingItemsControl selection)
        {
            _selection = selection;
            selection.SelectionChanged += OnSelectionChanged;
        }
    }

    /// <summary>稳定的通知集合，始终作为控件 ItemsSource。</summary>
    public ObservableCollection<TItem> Items => _items;

    /// <summary>已完成同步的次数。</summary>
    public long SyncCount => Interlocked.Read(ref _syncCount);

    /// <summary>是否正在应用集合操作或恢复选中项。</summary>
    public bool IsApplying => Volatile.Read(ref _applying) != 0;

    /// <summary>投影是否因部分失败而失效，等待恢复重建。</summary>
    public bool IsInvalidated => Volatile.Read(ref _invalidated) != 0;

    /// <summary>收缩内部差异工作区；列表长期空闲、关闭或明显缩小时调用，释放峰值容量。</summary>
    public void TrimPlanBuffer() => _planBuffer.Trim();

    /// <summary>是否存在业务选中项。</summary>
    public bool HasSelection
    {
        get
        {
            lock (_gate)
            {
                return _hasSelectedKey;
            }
        }
    }

    /// <summary>业务选中键；没有选中项时抛出 <see cref="InvalidOperationException"/>。</summary>
    public TKey SelectedKey
    {
        get
        {
            lock (_gate)
            {
                if (!_hasSelectedKey)
                    throw new InvalidOperationException("当前没有业务选中项。");

                return _selectedKey!;
            }
        }
    }

    /// <summary>设置业务选中项并在需要时立即恢复控件选中。</summary>
    /// <param name="key">业务键。</param>
    public void Select(TKey key)
    {
        lock (_gate)
        {
            _selectedKey = key;
            _hasSelectedKey = true;
        }

        if (!IsApplying)
            RestoreSelection();
    }

    /// <summary>清除业务选中项。</summary>
    public void ClearSelection()
    {
        lock (_gate)
        {
            _selectedKey = default;
            _hasSelectedKey = false;
        }

        if (!IsApplying)
            RestoreSelection();
    }

    /// <summary>用户在控件中选中条目时触发；参数为业务键。</summary>
    public event Action<TKey>? Selected;

    /// <summary>用户在控件中清空选中时触发。</summary>
    public event Action? Deselected;

    /// <summary>提交最新条目快照。相同快照引用直接跳过。</summary>
    /// <param name="snapshot">最新不可变快照。</param>
    public void Offer(ImmutableArray<TItem> snapshot)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        if (snapshot.IsDefault)
            snapshot = [];

        CancellationTokenSource? stalePlan = null;

        lock (_gate)
        {
            _lastOffered = snapshot;

            if (!_hasTarget && _displayed == snapshot)
                return;

            if (_hasTarget && _target == snapshot)
                return;

            _target = snapshot;
            _hasTarget = true;

            // 差异尚未开始应用时，放弃过期计划，避免为大快照做无用的后台计算。
            if (_syncing != 0 && _edits is null)
                stalePlan = _planCancellation;
        }

        stalePlan?.Cancel();
        BeginSync();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        if (_selection is not null)
            _selection.SelectionChanged -= OnSelectionChanged;

        CancellationTokenSource? cancellation = _planCancellation;
        _planCancellation = null;
        cancellation?.Cancel();
        cancellation?.Dispose();

        lock (_gate)
        {
            _hasTarget = false;
            _edits = null;
            _planGeneration++;
        }
    }

    private CancellationTokenSource? _planCancellation;
    private long _planGeneration;

    private void BeginSync()
    {
        if (Interlocked.Exchange(ref _syncing, 1) != 0)
            return;

        ImmutableArray<TItem> snapshot;
        ImmutableArray<TItem> displayed;
        long generation;
        lock (_gate)
        {
            if (_disposed != 0 || !_hasTarget)
            {
                Interlocked.Exchange(ref _syncing, 0);
                return;
            }

            snapshot = _target;
            displayed = _displayed;
            _hasTarget = false;
            _target = default;
            _planned = snapshot;
            generation = ++_planGeneration;
        }

        // 上一轮的取消源已经没有用途。
        CancellationTokenSource? previous = _planCancellation;
        _planCancellation = null;
        previous?.Dispose();

        if (snapshot == displayed)
        {
            Interlocked.Exchange(ref _syncing, 0);
            CompleteSync(snapshot);
            return;
        }

        if (snapshot.Length <= InlinePlanThreshold)
        {
            PlanAndStartApply(displayed, snapshot, CancellationToken.None, generation, inline: true);
            return;
        }

        var cancellation = new CancellationTokenSource();
        _planCancellation = cancellation;
        CancellationToken token = cancellation.Token;
        _ = Task.Run(
            () => PlanAndStartApply(displayed, snapshot, token, generation, inline: false),
            CancellationToken.None);
    }

    private void PlanAndStartApply(
        ImmutableArray<TItem> displayed,
        ImmutableArray<TItem> snapshot,
        CancellationToken cancellationToken,
        long generation,
        bool inline)
    {
        IReadOnlyList<CollectionEdit<TItem>> edits;
        try
        {
            edits = KeyedItems.Plan(displayed, snapshot, _key, _planBuffer, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            if (!inline)
                PostToUi(CancelPlan);

            return;
        }
        catch (Exception ex)
        {
            if (inline)
                Fail(ex, generation);
            else
                PostToUi(() => Fail(ex, generation));

            return;
        }

        if (inline)
        {
            StartApply(edits, generation);
            return;
        }

        PostToUi(() => StartApply(edits, generation));
    }

    private void StartApply(IReadOnlyList<CollectionEdit<TItem>> edits, long generation)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        bool stale;
        lock (_gate)
        {
            stale = generation != _planGeneration;
            if (!stale)
            {
                _edits = edits;
                _cursor = 0;
            }
        }

        // 过期计划（完成时仍未观察到取消）不能留下 _syncing=1，否则后续快照会永久停滞。
        if (stale)
        {
            CancelPlan();
            return;
        }

        DisposePlanCancellation();
        ApplySlices();
    }

    private void CancelPlan()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        Interlocked.Exchange(ref _syncing, 0);
        DisposePlanCancellation();

        bool hasPending;
        lock (_gate)
        {
            hasPending = _hasTarget;
        }

        if (hasPending)
            BeginSync();
    }

    private void DisposePlanCancellation()
    {
        CancellationTokenSource? cancellation = _planCancellation;
        _planCancellation = null;
        cancellation?.Dispose();
    }

    private void ApplySlices()
    {
        Volatile.Write(ref _applying, 1);

        bool complete;
        try
        {
            IReadOnlyList<CollectionEdit<TItem>> edits;
            int cursor;
            lock (_gate)
            {
                edits = _edits ?? [];
                cursor = _cursor;
            }

            int next = KeyedItems.ApplyBatch(
                _items, edits, cursor, MaxApplyOperationsPerSlice, ApplySliceBudget);

            lock (_gate)
            {
                _cursor = next;
                complete = next >= edits.Count;
            }
        }
        catch (Exception ex)
        {
            Volatile.Write(ref _applying, 0);
            PartiallyFailed(ex);
            return;
        }

        Volatile.Write(ref _applying, 0);

        if (!complete)
        {
            PostApplySlices();
            return;
        }

        ImmutableArray<TItem> planned;
        lock (_gate)
        {
            planned = _planned;
            _edits = null;
        }

        CompleteSync(planned);
    }

    private void CompleteSync(ImmutableArray<TItem> snapshot)
    {
        lock (_gate)
        {
            _displayed = snapshot;
            // 目标已提交，释放计划阶段保留的中间快照引用。
            _planned = default;
        }

        Interlocked.Increment(ref _syncCount);
        Interlocked.Exchange(ref _syncing, 0);
        Interlocked.Exchange(ref _invalidated, 0);

        RestoreSelection();

        bool hasPending;
        lock (_gate)
        {
            hasPending = _hasTarget;
        }

        if (hasPending)
            BeginSync();
    }

    private void PartiallyFailed(Exception error)
    {
        Interlocked.Exchange(ref _syncing, 0);
        Interlocked.Exchange(ref _invalidated, 1);
        DisposePlanCancellation();
        lock (_gate)
        {
            _edits = null;
            _hasTarget = false;
            _planGeneration++;
        }

        if (_boundary is not null)
        {
            _boundary.Report(error, _ => RebuildFromLatest());
            return;
        }

        MvuAvaloniaDiagnostics.Report(FaultStage.Collections, "ListApplyFailed", "列表集合应用失败。", error);
    }

    private void Fail(Exception error, long generation)
    {
        bool stale;
        lock (_gate)
        {
            stale = generation != _planGeneration;
        }

        // 过期计划的失败不影响当前目标，只需让最新快照重新开始。
        if (stale)
        {
            CancelPlan();
            return;
        }

        Interlocked.Exchange(ref _syncing, 0);
        DisposePlanCancellation();
        lock (_gate)
        {
            _edits = null;
            _hasTarget = false;
        }

        if (_boundary is not null)
        {
            _boundary.Report(error, _ => RebuildFromLatest());
            return;
        }

        MvuAvaloniaDiagnostics.Report(FaultStage.Collections, "ListSyncFailed", "列表同步失败。", error);
    }

    private void RebuildFromLatest()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        ImmutableArray<TItem> snapshot;
        long generation;
        CancellationTokenSource? stalePlan;
        lock (_gate)
        {
            snapshot = _lastOffered;
            _hasTarget = false;
            _target = default;
            _planned = default;
            _edits = null;
            generation = ++_planGeneration;
            stalePlan = _planCancellation;
            _planCancellation = null;
        }

        stalePlan?.Cancel();
        stalePlan?.Dispose();

        if (snapshot.IsDefault)
            snapshot = [];

        var keys = new HashSet<TKey>(snapshot.Length, _keyComparer);
        foreach (TItem item in snapshot)
        {
            if (!keys.Add(_key(item)))
            {
                Fail(new ArgumentException("条目业务键重复。", nameof(snapshot)), generation);
                return;
            }
        }

        Volatile.Write(ref _applying, 1);
        try
        {
            _items.Clear();
            foreach (TItem item in snapshot)
                _items.Add(item);
        }
        finally
        {
            Volatile.Write(ref _applying, 0);
        }

        lock (_gate)
        {
            _displayed = snapshot;
            _planned = default;
            _target = default;
        }

        Interlocked.Increment(ref _syncCount);
        Interlocked.Exchange(ref _invalidated, 0);
        RestoreSelection();

        bool hasPending;
        lock (_gate)
        {
            hasPending = _hasTarget;
        }

        if (hasPending)
            BeginSync();
    }

    private void PostToUi(Action action)
    {
        if (_scheduler is { } scheduler)
        {
            scheduler.Post(() =>
            {
                action();
                return true;
            });

            return;
        }

        Dispatcher.UIThread.Post(action, DispatcherPriority.Background);
    }

    private bool ApplySlicesWork()
    {
        ApplySlices();
        return true;
    }

    // 列表分片是最热的重排路径，缓存委托避免每个切片创建闭包/委托。
    private void PostApplySlices()
    {
        if (_scheduler is { } scheduler)
        {
            scheduler.Post(_applySlicesWork);
            return;
        }

        Dispatcher.UIThread.Post(_applySlicesAction, DispatcherPriority.Background);
    }

    private void RestoreSelection()
    {
        if (_selection is null || Volatile.Read(ref _disposed) != 0)
            return;

        TKey key = default!;
        bool hasKey;
        lock (_gate)
        {
            key = _selectedKey!;
            hasKey = _hasSelectedKey;
        }

        // 常见路径：选中项未变化时不必扫描整个集合。
        int current = _selection.SelectedIndex;
        if (!hasKey)
        {
            if (current == -1)
                return;
        }
        else if (current >= 0 && current < _items.Count &&
                 _keyComparer.Equals(_key(_items[current]), key))
        {
            return;
        }

        int index = hasKey ? IndexOfKey(key) : -1;

        Volatile.Write(ref _applying, 1);
        try
        {
            if (_selection.SelectedIndex != index)
                _selection.SelectedIndex = index;
        }
        catch (Exception ex)
        {
            MvuAvaloniaDiagnostics.Report(
                FaultStage.Collections, "SelectionRestoreFailed", "恢复业务选中项失败。", ex);
        }
        finally
        {
            Volatile.Write(ref _applying, 0);
        }
    }

    private int IndexOfKey(TKey key)
    {
        for (int i = 0; i < _items.Count; i++)
        {
            if (_keyComparer.Equals(_key(_items[i]), key))
                return i;
        }

        return -1;
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (Volatile.Read(ref _applying) != 0)
            return;

        TKey key = default!;
        bool hasKey = false;

        if (_selection is not null)
        {
            int index = _selection.SelectedIndex;
            if (index >= 0 && index < _items.Count)
            {
                key = _key(_items[index]);
                hasKey = true;
            }
        }

        lock (_gate)
        {
            _selectedKey = key;
            _hasSelectedKey = hasKey;
        }

        try
        {
            if (hasKey)
                Selected?.Invoke(key);
            else
                Deselected?.Invoke();
        }
        catch (Exception ex)
        {
            MvuAvaloniaDiagnostics.Report(
                FaultStage.Collections, "SelectionHandlerFailed", "选中变化回调失败。", ex);
        }
    }
}
