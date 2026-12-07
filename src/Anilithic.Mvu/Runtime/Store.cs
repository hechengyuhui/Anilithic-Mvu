using System.Diagnostics;
using Anilithic.Mvu.Diagnostics;
using Anilithic.Mvu.Runtime;

namespace Anilithic.Mvu;

/// <summary>
/// Elm 风格状态运行时：串行处理消息、提交不可变状态、通知订阅者并执行一次性副作用。
/// </summary>
/// <remarks>
/// <para>
/// 消息通过 <see cref="TryDispatch"/> 与 <see cref="TryDispatchLatest"/> 进入有界队列；Drain 在
/// <see cref="IExecutionContext"/> 上运行，同一 Store 同时只有一个处理过程。纯 <see cref="Update{TModel,TMsg}"/>
/// 在提交前同步执行；副作用在提交后按额度启动，成功、失败、取消与超时映射为唯一终态消息。
/// </para>
/// <para>
/// <see cref="TryDispatch"/>、<see cref="TryDispatchLatest"/> 与 <see cref="Stop"/> 支持跨线程调用。
/// </para>
/// </remarks>
/// <typeparam name="TModel">不可变业务状态类型。</typeparam>
/// <typeparam name="TMsg">封闭消息类型。</typeparam>
public sealed class Store<TModel, TMsg> : IDisposable
    where TModel : class
{
    private readonly StoreOptions _options;
    private readonly Update<TModel, TMsg> _update;
    private readonly IExecutionContext _context;
    private readonly EffectSupervisor _supervisor;
    private readonly bool _ownsSupervisor;
    private readonly FaultReporter _faults;
    private readonly UiWorkScheduler? _scheduler;
    private readonly Action _drainAction;
    private readonly Func<bool> _drainSliceAction;
    private readonly Action _pumpAction;
    private readonly object _gate = new();
    private readonly MessageQueue<TMsg> _queue = new();
    private readonly List<EffectOperation<TMsg>> _pending = new();
    private readonly List<EffectOperation<TMsg>> _running = new();
    private readonly CancellationTokenSource _lifetime = new();
    private TModel _model;
    private ModelSubscription[] _subscribers = [];
    private CapacitySubscription[] _capacitySubscribers = [];
    private int _drainPosted;
    private int _draining;
    private int _pumping;
    private int _pumpPosted;
    private int _closed;
    private int _faulted;
    private bool _wasFull;
    private long _operationSequence;
    private int _acceptedOperations;
    private int _terminalReservations;
    private int _cancelledNotExited;
    private long _totalDispatched;
    private long _totalCoalesced;
    private long _totalOverloaded;
    private long _totalEffectRejections;
    private long _totalEffectsStarted;
    private long _totalEffectFailures;

    /// <summary>创建 Store。</summary>
    /// <param name="initialModel">初始业务状态。</param>
    /// <param name="update">同步纯状态转换。</param>
    /// <param name="executionContext">状态提交与通知所在的执行上下文。</param>
    /// <param name="onError">有界诊断消费者；可为 <see langword="null"/>。</param>
    /// <param name="effectSupervisor">应用共用的任务额度；为 <see langword="null"/> 时由本 Store 独占创建。</param>
    /// <param name="options">容量与预算配置；为 <see langword="null"/> 时使用默认值。</param>
    public Store(
        TModel initialModel,
        Update<TModel, TMsg> update,
        IExecutionContext executionContext,
        Action<RuntimeFault>? onError = null,
        EffectSupervisor? effectSupervisor = null,
        StoreOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(initialModel);
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(executionContext);

        _options = options ?? StoreOptions.Default;
        ValidateOptions(_options);
        _update = update;
        _context = executionContext;
        _ownsSupervisor = effectSupervisor is null;
        _supervisor = effectSupervisor ?? new EffectSupervisor();
        _supervisor.CapacityAvailable += OnSupervisorCapacityAvailable;
        _faults = new FaultReporter(executionContext, onError, _options.DiagnosticCapacity);
        _model = initialModel;

        // 缓存调度委托（设计文档：Drain 委托在 Store 创建时缓存），避免每条消息产生委托分配。
        _drainAction = Drain;
        _drainSliceAction = DrainSlice;
        _pumpAction = OnPumpRequested;
        _scheduler = _options.Scheduler;

        if (_scheduler is not null)
            _scheduler.Disposed += OnSchedulerDisposed;

        _context.Unavailable += OnContextUnavailable;
    }

    /// <summary>当前已提交状态。</summary>
    public TModel Model => Volatile.Read(ref _model)!;

    /// <summary>当前容量与预算配置。</summary>
    public StoreOptions Options => _options;

    /// <summary>状态提交与通知所在的执行上下文；供适配层在同一上下文登记资源。</summary>
    public IExecutionContext ExecutionContext => _context;

    /// <summary>消息入口是否已关闭。</summary>
    public bool IsClosed => Volatile.Read(ref _closed) != 0;

    /// <summary>是否因调度失败进入故障状态；后续入口返回 <see cref="DispatchResult.DispatcherUnavailable"/>。</summary>
    public bool IsFaulted => Volatile.Read(ref _faulted) != 0;

    /// <summary>最近一条运行时故障记录。</summary>
    public RuntimeFault? LastFault => _faults.Last;

    /// <summary>采样当前运行指标。</summary>
    public StoreMetrics Metrics
    {
        get
        {
            int queueLength;
            int active;
            int pending;
            int subscriptions;
            int capacitySubscriptions;
            int queueCapacity;
            lock (_gate)
            {
                queueLength = _queue.Count;
                active = _running.Count;
                pending = _pending.Count;
                subscriptions = _subscribers.Length;
                capacitySubscriptions = _capacitySubscribers.Length;
                queueCapacity = _queue.Capacity;
            }

            return new StoreMetrics(
                queueLength,
                active,
                pending,
                Volatile.Read(ref _acceptedOperations),
                Volatile.Read(ref _terminalReservations),
                Volatile.Read(ref _cancelledNotExited),
                Interlocked.Read(ref _totalDispatched),
                Interlocked.Read(ref _totalCoalesced),
                Interlocked.Read(ref _totalOverloaded),
                Interlocked.Read(ref _totalEffectRejections),
                Interlocked.Read(ref _totalEffectsStarted),
                Interlocked.Read(ref _totalEffectFailures),
                _faults.Total,
                _faults.Dropped,
                IsClosed,
                IsFaulted)
            {
                ActiveSubscriptions = subscriptions,
                ActiveCapacitySubscriptions = capacitySubscriptions,
                QueueCapacity = queueCapacity
            };
        }
    }

    /// <summary>把一条命令加入有界队列。</summary>
    /// <param name="message">消息载荷。</param>
    /// <returns>明确的接纳结果。</returns>
    public DispatchResult TryDispatch(TMsg message)
    {
        if (IsClosed)
            return DispatchResult.Closed;
        if (IsFaulted)
            return DispatchResult.DispatcherUnavailable;

        lock (_gate)
        {
            if (_closed != 0)
                return DispatchResult.Closed;
            if (_faulted != 0)
                return DispatchResult.DispatcherUnavailable;
            if (_queue.Count >= _options.MessageCapacity)
            {
                Interlocked.Increment(ref _totalOverloaded);
                return DispatchResult.Overloaded;
            }

            _queue.Enqueue(new WorkItem<TMsg>(message, false, null));
            TrackFullLocked();
        }

        Interlocked.Increment(ref _totalDispatched);
        return ScheduleDrain() ? DispatchResult.Accepted : DispatchResult.DispatcherUnavailable;
    }

    /// <summary>
    /// 提交一条绝对值消息。队尾是同一 <paramref name="key"/> 的可合并消息时替换其载荷，
    /// 普通命令、终态消息与其他 key 构成顺序边界。
    /// </summary>
    /// <param name="key">合并 key。</param>
    /// <param name="message">最新载荷。</param>
    /// <returns>接纳结果；替换成功时返回 <see cref="DispatchResult.Coalesced"/>。</returns>
    public DispatchResult TryDispatchLatest(string key, TMsg message)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);

        if (IsClosed)
            return DispatchResult.Closed;
        if (IsFaulted)
            return DispatchResult.DispatcherUnavailable;

        bool coalesced;
        lock (_gate)
        {
            if (_closed != 0)
                return DispatchResult.Closed;
            if (_faulted != 0)
                return DispatchResult.DispatcherUnavailable;

            coalesced = _queue.TryCoalesceTail(key, message);
            if (!coalesced)
            {
                if (_queue.Count >= _options.MessageCapacity)
                {
                    Interlocked.Increment(ref _totalOverloaded);
                    return DispatchResult.Overloaded;
                }

                _queue.Enqueue(new WorkItem<TMsg>(message, false, key));
                TrackFullLocked();
            }
        }

        if (coalesced)
        {
            Interlocked.Increment(ref _totalCoalesced);
            return DispatchResult.Coalesced;
        }

        Interlocked.Increment(ref _totalDispatched);
        return ScheduleDrain() ? DispatchResult.Accepted : DispatchResult.DispatcherUnavailable;
    }

    /// <summary>登记状态订阅；登记后立即推送当前 Model。</summary>
    /// <param name="observer">状态通知回调。</param>
    /// <returns>可释放句柄。释放后不再收到回调。</returns>
    public IDisposable Subscribe(Action<TModel> observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        var subscription = new ModelSubscription(observer, RemoveSubscription);

        if (IsClosed)
            return subscription;

        lock (_gate)
        {
            if (_closed != 0 || _faulted != 0)
                return subscription;

            _subscribers = [.. _subscribers, subscription];
        }

        TModel snapshot = Volatile.Read(ref _model)!;
        if (_context.CheckAccess())
        {
            DeliverInitial(subscription, snapshot);
        }
        else if (!_context.TryPost(() => DeliverInitial(subscription, snapshot)))
        {
            RemoveSubscription(subscription);
            EnterFaulted("DispatcherPostFailed", "无法登记状态订阅。", null);
        }

        return subscription;
    }

    /// <summary>登记容量恢复通知：队列由满变为可用时调用一次。</summary>
    /// <param name="onCapacityAvailable">容量恢复回调，在 Store 执行上下文中调用。</param>
    /// <returns>可释放句柄。</returns>
    public IDisposable SubscribeCapacityAvailable(Action onCapacityAvailable)
    {
        ArgumentNullException.ThrowIfNull(onCapacityAvailable);
        var subscription = new CapacitySubscription(onCapacityAvailable, RemoveCapacitySubscription);

        lock (_gate)
        {
            if (_closed != 0)
                return subscription;

            _capacitySubscribers = [.. _capacitySubscribers, subscription];
        }

        return subscription;
    }

    /// <summary>
    /// 原子关闭消息入口并撤销活动许可，随后清空待执行工作、发起合作取消并释放订阅。
    /// 不在调用线程等待任务退出或异步清理。
    /// </summary>
    public void Stop()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
            return;

        EffectOperation<TMsg>[] running;
        lock (_gate)
        {
            while (_queue.TryDequeue(out WorkItem<TMsg> item))
            {
                if (item.IsTerminal)
                    ReleaseCount(ref _terminalReservations);
            }

            foreach (EffectOperation<TMsg> operation in _pending)
                VoidOperation(operation);

            _pending.Clear();
            running = [.. _running];
            foreach (EffectOperation<TMsg> operation in running)
                VoidOperation(operation);

            _wasFull = false;
        }

        foreach (EffectOperation<TMsg> operation in running)
            RequestCancellation(operation, CancellationReason.Stopped);

        ReleaseSubscribers();
        ReleaseCapacitySubscribers();
        _ = CancelAsync();
    }

    /// <summary>
    /// 发起合作取消并观察活动任务退出，返回是否在宽限预算内全部退出。
    /// </summary>
    /// <param name="gracePeriod">等待预算；为 <see langword="null"/> 时使用 <see cref="StoreOptions.StopGracePeriod"/>。</param>
    /// <returns>所有物理任务已退出返回 <see langword="true"/>。</returns>
    public async Task<bool> CancelAsync(TimeSpan? gracePeriod = null)
    {
        TimeSpan grace = gracePeriod ?? _options.StopGracePeriod;

        try
        {
            await _lifetime.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // Store 已释放；合作取消不再可发起，直接按当前任务状态返回。
            return !HasRunningEffects();
        }
        catch (Exception ex)
        {
            _faults.Report(FaultStage.Stop, "CancellationCallbackFailed", "取消回调抛出异常。", ex);
        }

        long deadline = Stopwatch.GetTimestamp() + (long)(grace.TotalSeconds * Stopwatch.Frequency);
        while (HasRunningEffects() && Stopwatch.GetTimestamp() < deadline)
            await Task.Delay(10).ConfigureAwait(false);

        return !HasRunningEffects();
    }

    /// <summary>停止 Store 并关闭诊断通道。</summary>
    public void Dispose()
    {
        Stop();
        _context.Unavailable -= OnContextUnavailable;
        _supervisor.CapacityAvailable -= OnSupervisorCapacityAvailable;
        if (_scheduler is not null)
            _scheduler.Disposed -= OnSchedulerDisposed;
        _faults.Close();
        ReleaseSubscribers();
        ReleaseCapacitySubscribers();

        if (_ownsSupervisor)
            _supervisor.Dispose();

        _lifetime.Dispose();
    }

    private static void ValidateOptions(StoreOptions options)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MessageCapacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.DrainBatchSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxActiveEffects);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxPendingEffects);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxAcceptedOperations);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxTerminalReservations);
    }

    private void TrackFullLocked()
    {
        if (_queue.Count >= _options.MessageCapacity)
            _wasFull = true;
    }

    private bool HasQueuedWork()
    {
        lock (_gate)
        {
            return _queue.Count > 0;
        }
    }

    private bool HasRunningEffects()
    {
        lock (_gate)
        {
            return _running.Count > 0;
        }
    }

    private bool ScheduleDrain()
    {
        if (Interlocked.Exchange(ref _drainPosted, 1) != 0)
            return true;

        if (_scheduler is { } scheduler)
        {
            // 调度器拒绝工作（已释放或无法排队）时不能静默保留消息：进入故障状态。
            if (scheduler.Post(_drainSliceAction))
                return true;

            Interlocked.Exchange(ref _drainPosted, 0);
            EnterFaulted("SchedulerUnavailable", "共享 UI 调度器无法接纳消息处理。", null);
            return false;
        }

        if (_context.TryPost(_drainAction))
            return true;

        Interlocked.Exchange(ref _drainPosted, 0);
        EnterFaulted("DispatcherPostFailed", "无法向执行上下文提交消息处理。", null);
        return false;
    }

    private void Drain()
    {
        Interlocked.Exchange(ref _drainPosted, 0);
        if (IsClosed || IsFaulted)
            return;

        bool more = ProcessBatch();
        if (more || HasQueuedWork())
            ScheduleDrain();
    }

    private bool DrainSlice()
    {
        if (ProcessBatch())
            return false;

        Interlocked.Exchange(ref _drainPosted, 0);
        if (HasQueuedWork() && !IsClosed && !IsFaulted)
            ScheduleDrain();

        return true;
    }

    /// <summary>处理一批消息，返回是否仍有待处理工作且需要继续调度。</summary>
    private bool ProcessBatch()
    {
        if (Interlocked.Exchange(ref _draining, 1) != 0)
            return true;

        bool workLeft = false;
        bool capacityRestored = false;
        try
        {
            long started = Stopwatch.GetTimestamp();
            int processed = 0;
            while (processed < _options.DrainBatchSize)
            {
                WorkItem<TMsg> item;
                lock (_gate)
                {
                    if (_queue.Count == 0)
                        break;

                    _queue.TryDequeue(out item);
                    if (item.IsTerminal)
                        ReleaseCount(ref _terminalReservations);

                    if (_wasFull && _queue.Count < _options.MessageCapacity)
                    {
                        _wasFull = false;
                        capacityRestored = true;
                    }
                }

                Process(item);
                processed++;

                if (IsClosed || IsFaulted)
                    break;

                if (Stopwatch.GetElapsedTime(started) >= _options.DrainTimeBudget)
                    break;
            }

            lock (_gate)
            {
                workLeft = _queue.Count > 0;
            }
        }
        finally
        {
            Volatile.Write(ref _draining, 0);
        }

        if (capacityRestored)
            NotifyCapacityRestored();

        return workLeft && !IsClosed && !IsFaulted;
    }

    private void Process(in WorkItem<TMsg> item)
    {
        if (IsClosed || IsFaulted)
            return;

        TModel current = Volatile.Read(ref _model)!;
        Transition<TModel, TMsg> transition;
        try
        {
            transition = _update(current, item.Message);
        }
        catch (Exception ex)
        {
            _faults.Report(FaultStage.Update, "UpdateFailed", "Update 抛出异常，保留原状态。", ex);
            return;
        }

        if (transition.Model is null)
        {
            _faults.Report(FaultStage.Update, "ModelNull", "Update 返回了空 Model，本条转换终止。");
            return;
        }

        EffectOperation<TMsg>? operation = null;
        if (transition.Effect is { } request && !TryAcceptEffect(request, out operation))
        {
            _faults.Report(FaultStage.Effect, "EffectRejected", "操作额度不足，本条转换保留旧状态。");
            return;
        }

        // 接纳操作后、提交状态前再次检查活动状态：跨线程 Stop 期间已完成的计算不再提交。
        if (IsClosed || IsFaulted)
        {
            if (operation is not null)
                VoidOperation(operation);

            return;
        }

        TModel previous = Interlocked.Exchange(ref _model, transition.Model)!;
        if (!ReferenceEquals(previous, transition.Model))
            Notify(transition.Model);

        if (operation is null)
            return;

        if (IsClosed || IsFaulted)
        {
            VoidOperation(operation);
            return;
        }

        StartOperationNow(operation);
    }

    private void Notify(TModel model)
    {
        ModelSubscription[] subscribers = Volatile.Read(ref _subscribers);
        for (int i = 0; i < subscribers.Length; i++)
        {
            if (IsClosed)
                return;

            ModelSubscription subscription = subscribers[i];
            if (!subscription.IsActive)
                continue;

            try
            {
                subscription.Invoke(model);
            }
            catch (Exception ex)
            {
                _faults.Report(FaultStage.Notification, "SubscriberFailed", "状态订阅回调失败。", ex);
            }
        }
    }

    private void DeliverInitial(ModelSubscription subscription, TModel snapshot)
    {
        if (!subscription.IsActive || IsClosed)
            return;

        // 拿到快照后模型可能已被更新的通知覆盖；此时由通知负责推送新状态。
        if (!ReferenceEquals(Volatile.Read(ref _model), snapshot))
            return;

        try
        {
            subscription.Invoke(snapshot);
        }
        catch (Exception ex)
        {
            _faults.Report(FaultStage.Notification, "SubscriberFailed", "状态订阅回调失败。", ex);
        }
    }

    private void RemoveSubscription(ModelSubscription subscription)
    {
        lock (_gate)
        {
            _subscribers = RemoveEntry(_subscribers, subscription);
        }
    }

    private void RemoveCapacitySubscription(CapacitySubscription subscription)
    {
        lock (_gate)
        {
            _capacitySubscribers = RemoveEntry(_capacitySubscribers, subscription);
        }
    }

    private static TItem[] RemoveEntry<TItem>(TItem[] entries, TItem entry)
        where TItem : class
    {
        int index = Array.IndexOf(entries, entry);
        if (index < 0)
            return entries;

        var remaining = new TItem[entries.Length - 1];
        Array.Copy(entries, 0, remaining, 0, index);
        Array.Copy(entries, index + 1, remaining, index, entries.Length - index - 1);
        return remaining;
    }

    private void ReleaseSubscribers()
    {
        ModelSubscription[] subscribers;
        lock (_gate)
        {
            subscribers = _subscribers;
            _subscribers = [];
        }

        foreach (ModelSubscription subscription in subscribers)
            subscription.Detach();
    }

    private void ReleaseCapacitySubscribers()
    {
        CapacitySubscription[] subscribers;
        lock (_gate)
        {
            subscribers = _capacitySubscribers;
            _capacitySubscribers = [];
        }

        foreach (CapacitySubscription subscription in subscribers)
            subscription.Detach();
    }

    private void NotifyCapacityRestored()
    {
        CapacitySubscription[] subscribers = Volatile.Read(ref _capacitySubscribers);
        for (int i = 0; i < subscribers.Length; i++)
        {
            CapacitySubscription subscription = subscribers[i];
            if (!subscription.IsActive)
                continue;

            try
            {
                subscription.Invoke();
            }
            catch (Exception ex)
            {
                _faults.Report(FaultStage.Notification, "CapacityCallbackFailed", "容量订阅回调失败。", ex);
            }
        }
    }

    private bool TryAcceptEffect(EffectRequest<TMsg> request, out EffectOperation<TMsg>? operation)
    {
        operation = null;

        if (request.Run is null || request.Failed is null || request.Cancelled is null)
        {
            _faults.Report(FaultStage.Effect, "EffectRequestInvalid", "EffectRequest 缺少执行或映射委托。");
            return false;
        }

        if (Interlocked.Increment(ref _acceptedOperations) > _options.MaxAcceptedOperations)
        {
            Interlocked.Decrement(ref _acceptedOperations);
            Interlocked.Increment(ref _totalEffectRejections);
            return false;
        }

        if (Interlocked.Increment(ref _terminalReservations) > _options.MaxTerminalReservations)
        {
            Interlocked.Decrement(ref _terminalReservations);
            Interlocked.Decrement(ref _acceptedOperations);
            Interlocked.Increment(ref _totalEffectRejections);
            return false;
        }

        var accepted = new EffectOperation<TMsg>(Interlocked.Increment(ref _operationSequence), request);
        List<EffectOperation<TMsg>>? replacedPending = null;
        List<EffectOperation<TMsg>>? replacedRunning = null;

        lock (_gate)
        {
            if (_closed != 0 || _faulted != 0)
            {
                ReleaseAcceptance(accepted);
                ReleaseReservation(accepted);
                return false;
            }

            if (_pending.Count >= _options.MaxPendingEffects)
            {
                ReleaseAcceptance(accepted);
                ReleaseReservation(accepted);
                Interlocked.Increment(ref _totalEffectRejections);
                return false;
            }

            if (request.Mode == EffectMode.Latest)
                EvictLatestPredecessorsLocked(request.Key, ref replacedPending, ref replacedRunning);

            _pending.Add(accepted);
        }

        if (replacedPending is not null)
        {
            foreach (EffectOperation<TMsg> predecessor in replacedPending)
                VoidOperation(predecessor);
        }

        if (replacedRunning is not null)
        {
            foreach (EffectOperation<TMsg> predecessor in replacedRunning)
            {
                VoidOperation(predecessor);
                RequestCancellation(predecessor, CancellationReason.Replaced);
            }
        }

        operation = accepted;
        return true;
    }

    private void EvictLatestPredecessorsLocked(
        string key,
        ref List<EffectOperation<TMsg>>? replacedPending,
        ref List<EffectOperation<TMsg>>? replacedRunning)
    {
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            EffectOperation<TMsg> candidate = _pending[i];
            if (!string.Equals(candidate.Request.Key, key, StringComparison.Ordinal))
                continue;

            _pending.RemoveAt(i);
            (replacedPending ??= []).Add(candidate);
        }

        foreach (EffectOperation<TMsg> candidate in _running)
        {
            if (string.Equals(candidate.Request.Key, key, StringComparison.Ordinal))
                (replacedRunning ??= []).Add(candidate);
        }
    }

    private void StartOperationNow(EffectOperation<TMsg> operation)
    {
        lock (_gate)
        {
            if (_closed != 0 || _faulted != 0)
            {
                VoidOperation(operation);
                return;
            }

            if (!_pending.Remove(operation))
                return;

            // Serial 保持同 key 写入顺序：前一次写入未退出时保持待启动。
            if (operation.Request.Mode == EffectMode.Serial && HasRunningKeyLocked(operation.Request.Key))
            {
                _pending.Insert(0, operation);
                return;
            }

            if (_running.Count >= _options.MaxActiveEffects || !_supervisor.TryAcquire())
            {
                _pending.Insert(0, operation);
                return;
            }

            _running.Add(operation);
        }

        StartOperation(operation);
    }

    private void PumpEffects()
    {
        if (Interlocked.Exchange(ref _pumping, 1) != 0)
            return;

        try
        {
            while (true)
            {
                EffectOperation<TMsg>? next = null;
                lock (_gate)
                {
                    if (_closed != 0 || _faulted != 0)
                        break;

                    if (_running.Count >= _options.MaxActiveEffects)
                        break;

                    next = FindStartablePendingLocked();
                    if (next is null)
                        break;

                    _pending.Remove(next);
                    if (!_supervisor.TryAcquire())
                    {
                        _pending.Insert(0, next);
                        next = null;
                        break;
                    }

                    _running.Add(next);
                }

                if (next is not null)
                    StartOperation(next);
            }
        }
        finally
        {
            Volatile.Write(ref _pumping, 0);
        }
    }

    private EffectOperation<TMsg>? FindStartablePendingLocked()
    {
        for (int i = 0; i < _pending.Count; i++)
        {
            EffectOperation<TMsg> candidate = _pending[i];
            if (Volatile.Read(ref candidate.Voided) != 0)
                continue;

            if (candidate.Request.Mode == EffectMode.Serial && HasRunningKeyLocked(candidate.Request.Key))
                continue;

            return candidate;
        }

        return null;
    }

    private bool HasRunningKeyLocked(string key)
    {
        foreach (EffectOperation<TMsg> candidate in _running)
        {
            if (Volatile.Read(ref candidate.Voided) == 0 &&
                string.Equals(candidate.Request.Key, key, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private void StartOperation(EffectOperation<TMsg> operation)
    {
        Interlocked.Increment(ref _totalEffectsStarted);
        if (Interlocked.Exchange(ref operation.Started, 1) != 0)
            return;

        // 只有需要按操作取消的模式（Latest 替换、超时）才创建链接取消源；
        // 普通 Parallel/Serial 操作直接观察 Store 生命周期令牌，减少每次 Effect 的分配。
        CancellationTokenSource? cancellation = null;
        CancellationToken cancellationToken;

        if (operation.Request.Mode == EffectMode.Latest || operation.Request.Timeout is not null)
        {
            cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            operation.Cancellation = cancellation;
            cancellationToken = cancellation.Token;
        }
        else
        {
            cancellationToken = _lifetime.Token;
        }

        if (operation.Request.Timeout is { } timeout && timeout > TimeSpan.Zero)
            operation.TimeoutTimer = new Timer(_ => OnTimeout(operation), null, timeout, Timeout.InfiniteTimeSpan);

        Task<TMsg> task;
        try
        {
            task = operation.Request.Run(cancellationToken);
        }
        catch (Exception ex)
        {
            CompleteFailure(operation, ex);
            FinishOperation(operation);
            return;
        }

        if (task is null)
        {
            CompleteFailure(operation, new InvalidOperationException("Effect 返回了空任务。"));
            FinishOperation(operation);
            return;
        }

        if (task.IsCompletedSuccessfully)
        {
            CompleteSuccess(operation, task.Result);
            FinishOperation(operation);
            return;
        }

        if (task.IsFaulted)
        {
            Exception failure = task.Exception!.InnerExceptions.Count == 1
                ? task.Exception.InnerExceptions[0]
                : task.Exception;
            CompleteFailure(operation, failure);
            FinishOperation(operation);
            return;
        }

        if (task.IsCanceled)
        {
            CompleteCancelled(operation);
            FinishOperation(operation);
            return;
        }

        _ = ObserveAsync(operation, task);
    }

    private async Task ObserveAsync(EffectOperation<TMsg> operation, Task<TMsg> task)
    {
        try
        {
            TMsg message = await task.ConfigureAwait(false);
            CompleteSuccess(operation, message);
        }
        catch (OperationCanceledException)
        {
            CompleteCancelled(operation);
        }
        catch (Exception ex)
        {
            CompleteFailure(operation, ex);
        }
        finally
        {
            try
            {
                FinishOperation(operation);
            }
            catch (Exception ex)
            {
                _faults.Report(FaultStage.Effect, "EffectFinalizeFailed", "副作用收尾失败。", ex);
            }
        }
    }

    private void FinishOperation(EffectOperation<TMsg> operation)
    {
        lock (_gate)
        {
            _running.Remove(operation);
        }

        // 先标记已完成，再消费取消计数：与 RequestCancellation 的“已完成则不计”检查配对，
        // 避免在 Stop 快照后、取消调用前完成的操作为计数留下永久 +1。
        Interlocked.Exchange(ref operation.Finished, 1);
        if (Interlocked.Exchange(ref operation.CancelCounted, 0) != 0)
        {
            ReleaseCount(ref _cancelledNotExited);
            _supervisor.NoteCancelledTaskExited();
        }

        operation.TimeoutTimer?.Dispose();
        operation.TimeoutTimer = null;

        CancellationTokenSource? cancellation = operation.Cancellation;
        operation.Cancellation = null;
        if (cancellation is not null)
        {
            try
            {
                cancellation.Dispose();
            }
            catch (Exception ex)
            {
                _faults.Report(FaultStage.Effect, "CancellationDisposeFailed", "释放取消源失败。", ex);
            }
        }

        _supervisor.Release();

        if (_context.CheckAccess())
            PumpEffects();
        else
            SchedulePumpEffects();
    }

    private void SchedulePumpEffects()
    {
        if (Interlocked.Exchange(ref _pumpPosted, 1) != 0)
            return;

        if (_context.TryPost(_pumpAction))
            return;

        Interlocked.Exchange(ref _pumpPosted, 0);
        EnterFaulted("DispatcherPostFailed", "无法继续调度副作用。", null);
    }

    private void OnPumpRequested()
    {
        Interlocked.Exchange(ref _pumpPosted, 0);
        PumpEffects();
    }

    private void OnSchedulerDisposed()
    {
        if (IsClosed)
            return;

        EnterFaulted("SchedulerDisposed", "共享 UI 调度器已释放，Store 停止接受消息。", null);
    }

    private bool TryClaimTerminal(EffectOperation<TMsg> operation)
    {
        if (Volatile.Read(ref operation.Voided) != 0)
            return false;

        return Interlocked.Exchange(ref operation.TerminalClaimed, 1) == 0;
    }

    private void CompleteSuccess(EffectOperation<TMsg> operation, TMsg message)
    {
        if (!TryClaimTerminal(operation))
            return;

        ReleaseAcceptance(operation);
        PublishTerminalMessage(operation, message);
    }

    private void CompleteFailure(EffectOperation<TMsg> operation, Exception error)
    {
        if (!TryClaimTerminal(operation))
            return;

        ReleaseAcceptance(operation);
        Interlocked.Increment(ref _totalEffectFailures);

        OperationFailure failure = Classify(error);
        if (failure.Kind == FailureKind.Unexpected)
            _faults.Report(FaultStage.Effect, "EffectFailed", "副作用执行失败。", error);

        if (IsClosed || IsFaulted || Volatile.Read(ref operation.Voided) != 0)
        {
            ReleaseReservation(operation);
            return;
        }

        TMsg message;
        try
        {
            message = operation.Request.Failed(failure);
        }
        catch (Exception mapping)
        {
            _faults.Report(FaultStage.EffectMapping, "FailedMappingThrew", "失败映射抛出异常，终态未发布。", mapping);
            ReleaseReservation(operation);
            return;
        }

        PublishTerminalMessage(operation, message);
    }

    private void CompleteCancelled(EffectOperation<TMsg> operation)
    {
        if (!TryClaimTerminal(operation))
            return;

        ReleaseAcceptance(operation);

        if (IsClosed || IsFaulted || Volatile.Read(ref operation.Voided) != 0)
        {
            ReleaseReservation(operation);
            return;
        }

        var cancellation = new OperationCancellation(operation.Reason ?? CancellationReason.User);
        TMsg message;
        try
        {
            message = operation.Request.Cancelled(cancellation);
        }
        catch (Exception mapping)
        {
            _faults.Report(FaultStage.EffectMapping, "CancelledMappingThrew", "取消映射抛出异常，终态未发布。", mapping);
            ReleaseReservation(operation);
            return;
        }

        PublishTerminalMessage(operation, message);
    }

    private void OnTimeout(EffectOperation<TMsg> operation)
    {
        if (!TryClaimTerminal(operation))
            return;

        ReleaseAcceptance(operation);

        if (IsClosed || IsFaulted || Volatile.Read(ref operation.Voided) != 0)
        {
            ReleaseReservation(operation);
            return;
        }

        TMsg message;
        try
        {
            message = operation.Request.Failed(
                new OperationFailure(FailureKind.Timeout, "timeout", "操作超时。"));
        }
        catch (Exception mapping)
        {
            _faults.Report(FaultStage.EffectMapping, "FailedMappingThrew", "失败映射抛出异常，终态未发布。", mapping);
            ReleaseReservation(operation);
            return;
        }

        PublishTerminalMessage(operation, message);

        // 超时先结束业务等待，物理任务继续被观察并请求合作取消。
        RequestCancellation(operation, null);
    }

    private void PublishTerminalMessage(EffectOperation<TMsg> operation, TMsg message)
    {
        if (IsClosed || IsFaulted || Volatile.Read(ref operation.Voided) != 0)
        {
            ReleaseReservation(operation);
            return;
        }

        lock (_gate)
        {
            if (_closed != 0 || _faulted != 0)
            {
                ReleaseReservation(operation);
                return;
            }

            _queue.Enqueue(new WorkItem<TMsg>(message, true, null));
        }

        ScheduleDrain();
    }

    private void RequestCancellation(EffectOperation<TMsg> operation, CancellationReason? reason)
    {
        if (reason is { } value && Interlocked.Exchange(ref operation.ReasonSet, 1) == 0)
            operation.Reason = value;

        // 取消计数与实际取消源独立：没有操作级取消源时，任务仍通过 Store 生命周期令牌观察停止。
        if (Interlocked.Exchange(ref operation.CancelCounted, 1) == 0)
        {
            // Stop/替换在锁外发起取消，任务可能恰好在此之间完成；完成后的操作不再计入“取消未退出”。
            if (Volatile.Read(ref operation.Finished) != 0)
            {
                Interlocked.Exchange(ref operation.CancelCounted, 0);
                return;
            }

            Interlocked.Increment(ref _cancelledNotExited);
            _supervisor.NoteCancelRequested();
        }

        CancellationTokenSource? cancellation = operation.Cancellation;
        if (cancellation is null)
            return;

        try
        {
            _ = ObserveCancellationAsync(cancellation.CancelAsync());
        }
        catch (Exception ex)
        {
            _faults.Report(FaultStage.Effect, "CancellationFailed", "取消操作失败。", ex);
        }
    }

    private async Task ObserveCancellationAsync(Task cancellation)
    {
        try
        {
            await cancellation.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _faults.Report(FaultStage.Effect, "CancellationCallbackFailed", "取消回调抛出异常。", ex);
        }
    }

    private void VoidOperation(EffectOperation<TMsg> operation)
    {
        Interlocked.Exchange(ref operation.Voided, 1);
        ReleaseAcceptance(operation);
        ReleaseReservation(operation);
    }

    private void ReleaseAcceptance(EffectOperation<TMsg> operation)
    {
        if (Interlocked.Exchange(ref operation.AcceptanceReleased, 1) != 0)
            return;

        ReleaseCount(ref _acceptedOperations);
    }

    private void ReleaseReservation(EffectOperation<TMsg> operation)
    {
        if (Interlocked.Exchange(ref operation.ReservationReleased, 1) != 0)
            return;

        ReleaseCount(ref _terminalReservations);
    }

    private static void ReleaseCount(ref int counter)
    {
        if (Interlocked.Decrement(ref counter) < 0)
            Interlocked.Exchange(ref counter, 0);
    }

    private static OperationFailure Classify(Exception error) => error switch
    {
        TimeoutException => new(FailureKind.Timeout, "timeout", "操作超时。"),
        UnauthorizedAccessException => new(
            FailureKind.PermissionDenied, "permission-denied", "没有执行该操作的权限。"),
        InvalidDataException => new(FailureKind.InvalidData, "invalid-data", "服务返回的数据无效。"),
        IOException => new(FailureKind.Transient, "transport", "暂时无法连接服务。"),
        ArgumentException => new(FailureKind.Validation, "validation", "输入不满足业务要求。"),
        _ => new(FailureKind.Unexpected, "unexpected", "操作未能完成。")
    };

    private void EnterFaulted(string code, string message, Exception? error)
    {
        if (Interlocked.Exchange(ref _faulted, 1) != 0)
            return;

        Interlocked.Exchange(ref _drainPosted, 0);
        _faults.Report(FaultStage.Dispatch, code, message, error);

        lock (_gate)
        {
            _queue.Clear();
            foreach (EffectOperation<TMsg> operation in _pending)
                VoidOperation(operation);

            _pending.Clear();
            _wasFull = false;
        }
    }

    private void OnContextUnavailable()
    {
        if (Interlocked.Exchange(ref _faulted, 1) != 0)
            return;

        Interlocked.Exchange(ref _drainPosted, 0);
        _faults.Report(
            FaultStage.Dispatch,
            "ContextUnavailable",
            "执行上下文已停止，Store 不再接受消息。");
    }

    private void OnSupervisorCapacityAvailable()
    {
        if (IsClosed || IsFaulted)
            return;

        SchedulePumpEffects();
    }

    private sealed class ModelSubscription(
        Action<TModel> callback,
        Action<ModelSubscription> remove) : IDisposable
    {
        private Action<TModel>? _callback = callback;

        public bool IsActive => Volatile.Read(ref _callback) is not null;

        public void Invoke(TModel model) => Volatile.Read(ref _callback)?.Invoke(model);

        public void Detach() => Interlocked.Exchange(ref _callback, null);

        public void Dispose()
        {
            if (!IsActive)
                return;

            Detach();
            remove(this);
        }
    }

    private sealed class CapacitySubscription(
        Action callback,
        Action<CapacitySubscription> remove) : IDisposable
    {
        private Action? _callback = callback;

        public bool IsActive => Volatile.Read(ref _callback) is not null;

        public void Invoke() => Volatile.Read(ref _callback)?.Invoke();

        public void Detach() => Interlocked.Exchange(ref _callback, null);

        public void Dispose()
        {
            if (!IsActive)
                return;

            Detach();
            remove(this);
        }
    }
}
