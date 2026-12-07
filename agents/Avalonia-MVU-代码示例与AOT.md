# C# 15 MVU：代码示例、性能与 AOT

文档版本：1.1  
技术基准：C# 15 / .NET 11、Avalonia 12.x。  
对应设计：[开发设计文档](Avalonia-MVU-扩展框架开发文档.md)。

移动端安全区域、键盘、返回、生命周期和检查点示例见[移动端交互与界面设计](Avalonia-MVU-移动端交互与设计.md)。

EffectRequest、BufferedLatest、任务额度、重试与局部恢复的完整接口见[容错与流畅度设计](Avalonia-MVU-容错与流畅度设计.md)。

本文将设计中的类型和连接方式展开为代码。Store、MvuView 与扩展方法均为目标框架接口；示例按功能展示，公共 using 和宿主样板可由项目统一提供。示例代码尚未在 C# 15 消费者中完成编译与发布验证。

## 1. 搜索页面的 Model、Msg 与 Update

消息通过 C# 15 的封闭类型层次表达。Model 保存不可变业务数据；Update 构造新 Model 和待执行 Effect。

```csharp
using System.Collections.Immutable;
using System.Net.Http;

public sealed record Item(Guid Id, string Title);

public sealed record SearchModel(
    string Query,
    ImmutableArray<Item> Items,
    Guid? SelectedId,
    bool IsLoading,
    long RequestId,
    OperationFailure? Error,
    long QueryRevision = 0)
{
    public static SearchModel Empty { get; } =
        new("", ImmutableArray<Item>.Empty, null, false, 0, null);
}

public closed record class SearchMsg
{
    public sealed record QueryEdited(string Text, long Revision) : SearchMsg;
    public sealed record SearchRequested : SearchMsg
    {
        public static SearchRequested Instance { get; } = new();
    }
    public sealed record SearchSucceeded(
        long RequestId, ImmutableArray<Item> Items) : SearchMsg;
    public sealed record SearchFailed(
        long RequestId, OperationFailure Failure) : SearchMsg;
    public sealed record SearchCancelled(
        long RequestId, CancellationReason Reason) : SearchMsg;
    public sealed record SelectionChanged(Guid? Id) : SearchMsg;
}

public interface ISearchService
{
    Task<ImmutableArray<Item>> SearchAsync(
        string query, CancellationToken cancellationToken);
}

public static class SearchFeature
{
    public static Update<SearchModel, SearchMsg> CreateUpdate(
        ISearchService service) =>
        (model, msg) => msg switch
        {
            SearchMsg.QueryEdited(var text, var revision) => new(
                revision <= model.QueryRevision
                    ? model
                    : model with { Query = text, QueryRevision = revision }),

            SearchMsg.SearchRequested => StartSearch(model, service),

            SearchMsg.SearchSucceeded(var id, var items) => new(
                id == model.RequestId
                    ? model with
                    {
                        Items = items,
                        SelectedId = null,
                        IsLoading = false,
                        Error = null
                    }
                    : model),

            SearchMsg.SearchFailed(var id, var error) => new(
                id == model.RequestId
                    ? model with { IsLoading = false, Error = error }
                    : model),

            SearchMsg.SearchCancelled(var id, _) => new(
                id == model.RequestId
                    ? model with { IsLoading = false }
                    : model),

            SearchMsg.SelectionChanged(var id) => new(
                id == model.SelectedId ? model : model with { SelectedId = id })
        };

    private static Transition<SearchModel, SearchMsg> StartSearch(
        SearchModel model, ISearchService service)
    {
        long requestId = checked(model.RequestId + 1);
        string query = model.Query;

        var next = model with
        {
            RequestId = requestId,
            IsLoading = true,
            Error = null
        };

        var effect = new EffectRequest<SearchMsg>(
            Key: "search",
            Run: async ct =>
            {
                var items = await ReadRetry.ExecuteAsync(
                    token => service.SearchAsync(query, token), ct)
                    .ConfigureAwait(false);
                return new SearchMsg.SearchSucceeded(requestId, items);
            },
            Failed: failure => new SearchMsg.SearchFailed(requestId, failure),
            Cancelled: cancellation => new SearchMsg.SearchCancelled(
                requestId, cancellation.Reason),
            Mode: EffectMode.Latest,
            Timeout: TimeSpan.FromSeconds(6));

        return new(next, effect);
    }
}
```

CreateUpdate 捕获服务引用，StartSearch 构造 EffectRequest；调用服务发生在执行器取得名额后。Latest 请求取消同 key 的旧读取，ID 校验拒绝迟到结果；成功、失败、取消和超时共享一个终态位置，运行时同时观察实际任务退出。

重复的编辑版本和过期请求结果返回原 Model，可以省去状态通知。新的编辑版本即使回到相同文本也会提交，供控件确认已经处理到该版本。新请求复用原 Items 的底层存储；`with` 复制外层字段。

## 2. 执行上下文与 Store 创建

执行上下文提供线程检查、调度接纳结果及停用通知。TryPost 使用排队语义；返回 true 表示当前提交已接纳，宿主随后停止仍会通过 Unavailable 让 Store 失效。

```csharp
using Avalonia.Threading;

public interface IExecutionContext
{
    bool CheckAccess();
    bool TryPost(Action action);
    event Action? Unavailable;
}

public sealed class DispatcherAdapter : IExecutionContext, IDisposable
{
    private readonly Dispatcher _dispatcher;
    private int _stopped;
    public event Action? Unavailable;

    public DispatcherAdapter(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _dispatcher.ShutdownStarted += OnShutdown;
    }

    public bool CheckAccess() => _dispatcher.CheckAccess();

    public bool TryPost(Action action)
    {
        if (Volatile.Read(ref _stopped) != 0)
            return false;
        try
        {
            _dispatcher.Post(action, DispatcherPriority.Background);
            return true;
        }
        catch (InvalidOperationException)
        {
            Interlocked.Exchange(ref _stopped, 1);
            return false;
        }
    }

    private void OnShutdown(object? sender, EventArgs e)
    {
        Interlocked.Exchange(ref _stopped, 1);
        Unavailable?.Invoke();
    }

    public void Dispose()
    {
        _dispatcher.ShutdownStarted -= OnShutdown;
        Interlocked.Exchange(ref _stopped, 1);
    }
}

var executionContext = applicationScope.Add(
    new DispatcherAdapter(Dispatcher.UIThread));

var store = new Store<SearchModel, SearchMsg>(
    initialModel: SearchModel.Empty,
    update: SearchFeature.CreateUpdate(searchService),
    executionContext: executionContext,
    onError: error => System.Diagnostics.Trace.WriteLine(error),
    effectSupervisor: applicationEffects);
```

Store 在构造时缓存处理队列的 Action，入队使用一个“已请求处理”标记合并 Dispatcher 调用。Unavailable 的订阅者是运行时的短时停止入口，异常由边界守护；适配器在所属宿主结束时释放。

处理循环以消息条数或经过时间为批次边界。达到边界且队列仍有内容时，保留单一调度标记并重新 Post，把执行机会交回输入和布局系统。条数与时间预算属于运行时配置，依据实际设备与消息负载确定。重新排队后保持原消息顺序。

applicationEffects 是应用持有的 EffectSupervisor，统一约束物理任务数量。同步完成的任务直接检查终态，异步任务由观察器等待。Stop 关闭入口并发起 CancelAsync；超时后仍未退出的任务继续计数，直至实际完成后释放。

## 3. 先比较业务值，再格式化和写入属性

下面的绑定把值选择与格式转换分开。例如无关 Model 更新时可以比较整数，数值变化后才分配显示字符串。

Store.Subscribe 的契约是：在执行上下文内登记订阅，并同步推送当前 Model；返回的句柄负责取消订阅。每次回调异常交由 Store 隔离并报告。

```csharp
using Avalonia;

public sealed class SelectedValues<TModel, TMsg, TValue, TProperty>(
    Store<TModel, TMsg> store,
    Func<TModel, TValue> select,
    Func<TValue, TProperty> convert,
    IEqualityComparer<TValue> comparer) : IObservable<TProperty>
    where TModel : class
{
    public IDisposable Subscribe(IObserver<TProperty> observer)
    {
        bool hasValue = false;
        TValue lastValue = default!;

        return store.Subscribe(model =>
        {
            TValue value = select(model);
            if (hasValue && comparer.Equals(lastValue, value))
                return;

            TProperty propertyValue = convert(value);
            observer.OnNext(propertyValue);
            lastValue = value;
            hasValue = true;
        });
    }
}

public static class MvuBindings
{
    public static TControl BindMvu<
        TControl, TModel, TMsg, TValue, TProperty>(
        this TControl control,
        AvaloniaProperty<TProperty> property,
        Store<TModel, TMsg> store,
        Func<TModel, TValue> select,
        Func<TValue, TProperty> convert,
        BindingScope scope,
        IEqualityComparer<TValue>? comparer = null)
        where TControl : AvaloniaObject
        where TModel : class
    {
        var values = new SelectedValues<TModel, TMsg, TValue, TProperty>(
            store, select, convert,
            comparer ?? EqualityComparer<TValue>.Default);

        scope.Add(control.Bind(property, values));
        return control;
    }
}
```

调用方式：

```csharp
var resultCount = new TextBlock().BindMvu(
    TextBlock.TextProperty,
    store,
    static model => model.Items.Length,
    static count => $"结果：{count}",
    scope);
```

Selector、转换函数与 native binding 在建立连接时创建。`static` Lambda 保证这些投影不意外捕获页面对象。每个订阅保存自己的最近值；转换失败保留旧缓存并交给所属错误边界；恢复建立新连接后读取最新值。正式绑定将 BoundaryId 和活动许可与作用域关联，防止故障回调随每条消息重复执行。

## 4. 编辑输入与资源释放

### 4.1 可释放作用域

作用域由 UI 执行上下文拥有。逆序释放使后建立的子连接先结束；即使某个释放动作失败，也继续清理其他资源。

```csharp
public sealed class ActionDisposable(Action action) : IDisposable
{
    private Action? _action = action;

    public void Dispose() =>
        Interlocked.Exchange(ref _action, null)?.Invoke();
}

public sealed class BindingScope : IDisposable
{
    private List<IDisposable>? _owned = new();

    public T Add<T>(T resource) where T : IDisposable
    {
        if (_owned is { } owned)
            owned.Add(resource);
        else
            resource.Dispose();
        return resource;
    }

    public void Dispose()
    {
        var owned = _owned;
        if (owned is null)
            return;

        _owned = null;
        List<Exception>? errors = null;

        for (int i = owned.Count - 1; i >= 0; i--)
        {
            try { owned[i].Dispose(); }
            catch (Exception ex) { (errors ??= new()).Add(ex); }
        }

        owned.Clear();
        if (errors is not null)
            throw new AggregateException(errors);
    }
}
```

### 4.2 原生 TextBox 接入

```csharp
using Avalonia.Controls;

public static void BindQuery(
    TextBox editor,
    Store<SearchModel, SearchMsg> store,
    BindingScope scope,
    Action<DispatchResult> onAdmissionChanged)
{
    bool applying = false;
    long submittedRevision = store.Model.QueryRevision;
    string submittedText = store.Model.Query;
    var pending = scope.Add(new BufferedLatest<SearchModel, SearchMsg>(
        store, "query", onAdmissionChanged));

    EventHandler<TextChangedEventArgs> changed = (_, _) =>
    {
        string text = editor.Text ?? "";
        if (applying || text == submittedText)
            return;

        submittedText = text;
        submittedRevision = checked(submittedRevision + 1);
        pending.Set(new SearchMsg.QueryEdited(text, submittedRevision));
    };

    editor.TextChanged += changed;
    scope.Add(new ActionDisposable(() => editor.TextChanged -= changed));

    scope.Add(store.Subscribe(model =>
    {
        if (model.QueryRevision < submittedRevision)
            return;

        submittedRevision = model.QueryRevision;
        submittedText = model.Query;
        if (string.Equals(editor.Text ?? "", model.Query,
            StringComparison.Ordinal))
            return;

        applying = true;
        try { editor.SetCurrentValue(TextBox.TextProperty, model.Query); }
        finally { applying = false; }
    }));
}
```

绑定将文本属性作为自己拥有的编辑通道。用户编辑后 Model 接纳原始草稿，状态回流时通常值相同，因此保持原生光标和组合输入。QueryRevision 区分排队中的多个输入，较旧回执保持当前显示，直到最新版本被提交。

本例由一个活动编辑器负责 Query，程序重置也应推进该字段的版本。多个编辑器同步同一字段时，在执行上下文中共享字段版本分配器。正式的 BindEditMvu 封装回执与写回逻辑，并将提交、失焦和外部重置的时机作为明确输入策略。

pending 在过载时保留一个最新输入；容量恢复后提交，保存前由编辑绑定的 Flush 接口确认输入已入队。队列接纳失败时 UI 显示局部繁忙或停止状态，输入原文保留。

异步到达的程序重置若与输入法组合重叠，由输入策略暂存最新目标，在组合完成后应用；明确的用户取消操作可以主动终止当前编辑。格式化与校验结果在提交点处理。

## 5. 列表差异计划与原生集合通知

ListBinding 始终保存同一个 ObservableCollection。计算操作计划时使用独立工作列表，应用计划时才修改可通知集合。键选择器和比较器为确定性的纯函数，当前投影由 ListBinding 独占写入。

```csharp
using System.Collections.ObjectModel;

public enum CollectionEditKind { Remove, Insert, Move, Replace }

public readonly record struct CollectionEdit<T>(
    CollectionEditKind Kind,
    int Index,
    int OldIndex = -1,
    T? Item = null) where T : class;

public static class KeyedItems
{
    public static IReadOnlyList<CollectionEdit<T>> Plan<T, TKey>(
        IReadOnlyList<T> current,
        ImmutableArray<T> next,
        Func<T, TKey> key,
        IEqualityComparer<TKey>? keyComparer = null,
        IEqualityComparer<T>? itemComparer = null,
        CancellationToken cancellationToken = default)
        where T : class
        where TKey : notnull
    {
        keyComparer ??= EqualityComparer<TKey>.Default;
        itemComparer ??= EqualityComparer<T>.Default;
        next = next.IsDefault ? ImmutableArray<T>.Empty : next;
        cancellationToken.ThrowIfCancellationRequested();

        // 当前投影的键已保证唯一；键顺序相同可走线性快路径。
        bool sameKeys = current.Count == next.Length;
        for (int i = 0; sameKeys && i < current.Count; i++)
        {
            if ((i & 127) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            sameKeys = keyComparer.Equals(key(current[i]), key(next[i]));
        }

        if (sameKeys)
        {
            List<CollectionEdit<T>>? replacements = null;
            for (int i = 0; i < next.Length; i++)
            {
                if ((i & 127) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                if (!itemComparer.Equals(current[i], next[i]))
                    (replacements ??= new()).Add(new(
                        CollectionEditKind.Replace, i, Item: next[i]));
            }
            return replacements is null
                ? Array.Empty<CollectionEdit<T>>() : replacements;
        }

        var nextKeys = new HashSet<TKey>(next.Length, keyComparer);
        int checkedItems = 0;
        foreach (T item in next)
        {
            if ((checkedItems++ & 127) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            if (!nextKeys.Add(key(item)))
                throw new ArgumentException("条目业务键重复。", nameof(next));
        }

        var work = new List<T>(current);
        var edits = new List<CollectionEdit<T>>();

        for (int i = work.Count - 1; i >= 0; i--)
        {
            if ((i & 127) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            if (!nextKeys.Contains(key(work[i])))
            {
                work.RemoveAt(i);
                edits.Add(new(CollectionEditKind.Remove, i));
            }
        }

        for (int i = 0; i < next.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            T desired = next[i];
            TKey desiredKey = key(desired);
            int found = i;

            while (found < work.Count &&
                !keyComparer.Equals(key(work[found]), desiredKey))
            {
                if ((found & 127) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                found++;
            }

            if (found == work.Count)
            {
                work.Insert(i, desired);
                edits.Add(new(CollectionEditKind.Insert, i, Item: desired));
                continue;
            }

            if (found != i)
            {
                T moved = work[found];
                work.RemoveAt(found);
                work.Insert(i, moved);
                edits.Add(new(CollectionEditKind.Move, i, found));
            }

            if (!itemComparer.Equals(work[i], desired))
            {
                work[i] = desired;
                edits.Add(new(CollectionEditKind.Replace, i, Item: desired));
            }
        }

        return edits;
    }

    public static int ApplyBatch<T>(
        ObservableCollection<T> target,
        IReadOnlyList<CollectionEdit<T>> edits,
        int start, int maxOperations, TimeSpan timeBudget) where T : class
    {
        if (start < 0 || start > edits.Count)
            throw new ArgumentOutOfRangeException(nameof(start));
        if (maxOperations <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxOperations));
        if (timeBudget <= TimeSpan.Zero)
            return start;

        int end = start + Math.Min(maxOperations, edits.Count - start);
        int cursor = start;
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        while (cursor < end)
        {
            var edit = edits[cursor];
            switch (edit.Kind)
            {
                case CollectionEditKind.Remove:
                    target.RemoveAt(edit.Index);
                    break;
                case CollectionEditKind.Insert:
                    target.Insert(edit.Index, edit.Item!);
                    break;
                case CollectionEditKind.Move:
                    target.Move(edit.OldIndex, edit.Index);
                    break;
                case CollectionEditKind.Replace:
                    target[edit.Index] = edit.Item!;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(edits));
            }
            cursor++;
            if (System.Diagnostics.Stopwatch.GetElapsedTime(started) >= timeBudget)
                break;
        }
        return cursor;
    }
}
```

纯算法由正式 ListBinding 的后台计划与 UI 分块应用过程调用。页面通过以下目标接口提交最新快照：

```csharp
var list = new ListBox { Height = 320 };
var projection = scope.Add(new ListBinding<Item, Guid>(
    list,
    key: static item => item.Id,
    scheduler: uiWorkScheduler,
    errorBoundary: listErrorBoundary));

scope.Add(store.Subscribe(model => projection.Offer(model.Items)));
```

ListBinding 持有稳定 ObservableCollection 和已显示快照。Offer 按快照身份去重，一个应用中的目标完成后处理最新待提交目标；Plan 输入来自不可变快照，循环周期性检查取消。调度层将剩余预算传给 ApplyBatch，保存返回的操作索引并在下一次调度继续执行。

正式 ListBinding 在实际 Apply 切片和选中恢复期间设置程序更新标记，选中事件据此区分用户行为与中间状态。ItemsSource 身份保持稳定，选中 ID 的变化独立于 Items 快照处理。

Plan 是原子计算，Apply 是逐条通知；集合监听器抛出异常时投影可能已部分更新，运行时报告错误并将该投影视为失效，由视图重建或显式重新绑定恢复到当前 Model。

快照相同直接返回；键顺序相同时，Plan 是 O(n) 的内容比较。结构变化采用工作列表，最坏仍为 O(n²)。虚拟化限制已实现容器数量，集合差异计算仍面对完整数据量；大数据源通过分页、窗口化和合并更新控制规模。

## 6. 可回收条目模板

模板事件从当前 DataContext 读取业务对象。以下事件只连接到同一条目内部对象；模板外的 Store 订阅则放入随 DataContext 替换的条目作用域。

```csharp
using Avalonia.Controls.Templates;

var selectionMessages = scope.Add(
    new BufferedLatest<SearchModel, SearchMsg>(
        store, "selection", onAdmissionChanged));

list.ItemTemplate = new FuncDataTemplate<Item>((item, _) =>
{
    var text = new TextBlock();
    var select = new Button { Content = "选择" };
    var row = new StackPanel
    {
        DataContext = item,
        Children = { text, select }
    };

    void Refresh()
    {
        text.Text = row.DataContext is Item current ? current.Title : "";
    }

    row.DataContextChanged += (_, _) => Refresh();
    select.Click += (_, _) =>
    {
        if (row.DataContext is Item current)
            selectionMessages.Set(new SearchMsg.SelectionChanged(current.Id));
    };

    Refresh();
    return row;
}, supportsRecycling: true);
```

回收后回调读取当前条目，而非最初传入的 item。条目内部事件对象随条目控件一起存活，避免把每个回收容器都登记到页面级集合并长期保留。若条目订阅外部状态，则在上下文切换时 Dispose 旧作用域、创建新作用域。

## 7. 原生动画与页面所有权

```csharp
using Avalonia.Animation;

var panel = new Border
{
    Transitions = new Transitions
    {
        new DoubleTransition
        {
            Property = Visual.OpacityProperty,
            Duration = TimeSpan.FromMilliseconds(160)
        }
    }
};

panel.BindMvu(
    Visual.OpacityProperty,
    store,
    static model => model.IsLoading,
    static loading => loading ? 0.55 : 1.0,
    scope);
```

Model 只保存 IsLoading。绑定在业务值改变时设置目标透明度，Transitions 计算中间帧。

页面拥有者释放视图并停止自己创建的 Store：

```csharp
var page = new SearchView(store);
window.Content = page;
window.Closed += (_, _) =>
{
    try { page.Dispose(); }
    finally { store.Stop(); }
};
```

SearchView 继承设计中的 MvuView，在 `Build(BindingScope)` 中创建控件与连接。MvuView 通过 `base(ViewInitializationStrategy.Lazy)` 延迟构建，在 OnBeforeReload 释放旧作用域，永久关闭时 Dispose 当前作用域。临时 Detach 仅处理附着期资源；页面缓存继续持有 Store。

## 8. 性能处理约定

| 位置 | 实现处理 |
|---|---|
| 普通消息 | 缓存 Dispatch 和 Drain 委托，以单一标记合并 UI 排队；同步执行纯 Update |
| 无状态变化 | 返回原 Model；保持本条 Effect 的执行语义 |
| 显示文本 | 先比较原始值，再格式化，最后写入控件 |
| 同步成功的 Effect | 通过预留位置发布一次终态；异步任务在实际完成后释放额度 |
| 无载荷消息 | 共享不可变消息实例，携带数据的消息按操作创建 |
| 列表 | 比较快照身份、键顺序快路径、增量集合通知、有限视口 |
| 批量更新 | 合并为一条业务消息，在局部 Builder 中完成后发布一次不可变快照 |
| 高频编辑状态 | 用稳定 ID 索引条目草稿，避免每次按键重建整个列表 |
| 动画 | 业务状态设置目标值，原生系统推进帧 |
| 内存释放 | 清理完成任务、失效条目订阅、事件和旧视图作用域 |

高频草稿可使用持久化字典，与稳定顺序分开保存：

```csharp
public sealed record EditorModel(
    ImmutableArray<Guid> Order,
    ImmutableDictionary<Guid, string> Drafts);

public static EditorModel EditDraft(
    EditorModel model, Guid id, string text)
{
    if (model.Drafts.TryGetValue(id, out var previous) && previous == text)
        return model;

    return model with { Drafts = model.Drafts.SetItem(id, text) };
}
```

业务 Model 的结构共享降低复制量；界面仍应按行或字段订阅，避免每次草稿变化全量生成新的显示列表。多个 Selector 会各自执行，必要时将昂贵派生数据缓存到明确的功能状态中。

性能记录分别覆盖 Update 耗时、消息排队、Selector 次数、属性写入、列表操作数、分配、活动任务与容器数量。同步代码可用 `GC.GetAllocatedBytesForCurrentThread()` 观察当前线程分配差值；异步跨线程和总体 GC 行为使用运行时诊断工具。记录包含设备、构建模式、列表规模、消息频率和比较基线。

## 9. Native AOT 的静态调用路径

| 路径 | AOT 处理 |
|---|---|
| Model / Msg / Update | 使用编译期已知类型和模式匹配，普通委托直接调用 |
| 控件创建 | 显式构造或类型明确的工厂委托 |
| 属性连接 | AvaloniaProperty、泛型 Selector 与转换函数 |
| 服务 | 构造参数或显式工厂装配，调用具体接口契约 |
| 数据序列化 | 使用应用定义的 DTO 和源生成 JsonTypeInfo |
| 必要的 Type 适配 | 成员保留要求通过注解从调用点传递到反射入口 |
| 开发工具 | 条件包引用限定到开发配置，发布依赖图单独检查 |

工厂和属性访问保持静态可达：

```csharp
Func<Control> createPage = () => new SearchView(store);
Func<SearchModel, bool> selectLoading = static model => model.IsLoading;
```

这些路径在运行时使用普通委托，而非生成新的 IL。闭包对象可能分配，但不因此要求动态代码生成。泛型值类型实例可能增加 AOT 原生代码体积，热路径优先使用结构简单的状态与消息表示，并根据发布结果衡量。

若外部接口确实要求 Type 构造，可将成员要求写在边界并沿调用链传递：

```csharp
using System.Diagnostics.CodeAnalysis;

public static Control CreateExternalControl(
    [DynamicallyAccessedMembers(
        DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
    Type controlType)
{
    if (!typeof(Control).IsAssignableFrom(controlType))
        throw new ArgumentException("类型必须是 Control。", nameof(controlType));

    return (Control)Activator.CreateInstance(controlType)!;
}

Control text = CreateExternalControl(typeof(TextBlock));
```

该注解仅描述构造器保留要求。调用方提供运行时任意类型名时，还需明确类型集合及成员来源；实际动态代码生成不能通过成员保留注解获得 Native AOT 支持。

## 10. AOT 安全的数据服务与 JSON

搜索结果使用应用拥有的 DTO，序列化元数据在编译期生成。HttpClient 由宿主创建并复用；请求使用 JsonTypeInfo 重载。

```csharp
using System.Net.Http.Json;
using System.Text.Json.Serialization;

public sealed record ItemDto(Guid Id, string Title);

[JsonSerializable(typeof(ItemDto[]))]
internal partial class AppJsonContext : JsonSerializerContext { }

public sealed class SearchService(HttpClient client) : ISearchService
{
    public async Task<ImmutableArray<Item>> SearchAsync(
        string query, CancellationToken cancellationToken)
    {
        string uri = "items?q=" + Uri.EscapeDataString(query);
        ItemDto[] rows = await client.GetFromJsonAsync(
            uri, AppJsonContext.Default.ItemDtoArray, cancellationToken)
            .ConfigureAwait(false) ?? Array.Empty<ItemDto>();

        var items = ImmutableArray.CreateBuilder<Item>(rows.Length);
        var ids = new HashSet<Guid>(rows.Length);
        foreach (ItemDto row in rows)
        {
            if (row is null || row.Title is null || !ids.Add(row.Id))
                throw new InvalidDataException("结果条目缺少数据或业务键重复。");
            items.Add(new Item(row.Id, row.Title));
        }
        return items.MoveToImmutable();
    }
}
```

Builder 容量与添加数量都等于 rows.Length，因此 MoveToImmutable 可以转移其底层数组。过滤、去重或提前跳过条目会改变数量，此时使用 ToImmutable，或先确定最终数量再构建。

DTO 与业务 Model 分别组织。服务在返回结果前验证条目和业务键唯一性；JSON 格式异常与数据校验异常分类为 InvalidData，网络与超时按操作策略分类。执行器调用 Failed 映射形成 SearchFailed，原始异常进入异步诊断通道。

## 11. AOT 配置与诊断处理

### 11.1 运行时库

Core 与 Avalonia 适配库启用兼容性分析。IsAotCompatible 同时启用裁剪、动态代码和单文件相关分析，并声明库的兼容性意图；实际兼容性仍由消费者验证。

```xml
<PropertyGroup>
  <TargetFramework>net11.0</TargetFramework>
  <LangVersion>15.0</LangVersion>
  <Nullable>enable</Nullable>
  <IsAotCompatible>true</IsAotCompatible>
  <WarningsAsErrors>$(WarningsAsErrors);IL2026;IL3050;IL2067;IL2070;IL2072;IL2075;IL2091</WarningsAsErrors>
</PropertyGroup>
```

### 11.2 桌面消费者

下面配置用于独立桌面宿主项目。移动宿主使用相应 SDK 的 Release/AOT 设置，发布参数与桌面分别维护。

```xml
<PropertyGroup>
  <TargetFramework>net11.0</TargetFramework>
  <LangVersion>15.0</LangVersion>
  <IsAotCompatible>true</IsAotCompatible>
  <JsonSerializerIsReflectionEnabledByDefault>false</JsonSerializerIsReflectionEnabledByDefault>
</PropertyGroup>

<PropertyGroup Condition="'$(Configuration)' == 'Release'">
  <PublishAot>true</PublishAot>
  <PublishTrimmed>true</PublishTrimmed>
  <SelfContained>true</SelfContained>
  <TrimmerSingleWarn>false</TrimmerSingleWarn>
  <ILLinkTreatWarningsAsErrors>true</ILLinkTreatWarningsAsErrors>
</PropertyGroup>
```

开发工具的 PackageReference 使用 Debug 条件；源代码中的条件编译与包引用条件保持一致。发布时以具体 RID 生成产物，目标包括 win-x64、win-arm64、linux-x64、linux-arm64、osx-arm64 等，依照各平台工具链和依赖支持分别记录。

Native AOT 产物按目标操作系统和架构构建。Windows 使用相应 C++ 工具链与 Windows SDK；Linux 使用 clang 及目标系统依赖；macOS 使用 Xcode 工具链。保留原生调试符号作为诊断产物。全球化、字体、Skia 和平台原生库按实际界面使用保留，中文显示与输入属于消费者行为检查。

### 11.3 诊断到实现的映射

| 诊断 / 情况 | 处理方式 |
|---|---|
| IL2026 | 追踪裁剪不安全入口，改用静态接口、源生成元数据或具有可描述成员要求的适配 |
| IL3050 | 定位动态代码入口，以编译期已知类型和生成代码替代 |
| IL2067、IL2070、IL2072、IL2075、IL2091 | 将所需 DynamicallyAccessedMembers 从入口沿参数、泛型参数和返回值完整传递 |
| 依赖未声明 AOT 元数据 | 结合依赖代码路径与消费者发布判断；缺少声明和实际不兼容分别记录 |
| 反射构造 / 成员访问 | 确定类型集合和准确保留成员，验证调用链中的注解流 |
| 源生成器 | 在编译阶段运行，检查生成后的运行时代码及分析诊断 |
| 运行时绑定 | 使用显式属性和泛型委托，核查第三方控件及绑定路径的保留要求 |

诊断以具体调用链和保留成员闭合为完成条件。RequiresUnreferencedCode / RequiresDynamicCode 表达调用限制，会把问题传播到调用方；这类标记本身不是修复。兼容性证据包含完整分析和发布输出，保持相关诊断可见。

## 12. 示例验证口径

代码与设计的对应检查包括：过期搜索结果保持现有 Model、无关状态不重新格式化计数、输入回流保持光标、重复键在集合写入前报错、移动保留键身份、回收事件使用当前条目、Stop 后结果无业务影响。

性能记录区分快照未变、键顺序不变、单项内容变更、插入删除与大量重排；分别统计计算成本与原生集合通知成本。AOT 消费者覆盖控件创建、泛型绑定、模板回收、JSON、取消、中文输入与原生依赖加载。

参考：[.NET Native AOT](https://learn.microsoft.com/dotnet/core/deploying/native-aot/)、[裁剪警告处理](https://learn.microsoft.com/dotnet/core/deploying/trimming/fixing-warnings)、[System.Text.Json 源生成](https://learn.microsoft.com/dotnet/standard/serialization/system-text-json/source-generation)。
