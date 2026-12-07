# 新增 UI 适配库

核心库 `Anilithic.Mvu` 与 UI 无关。新增 WPF / WinUI / Uno / MAUI 等适配时，按本文约定建立 `Anilithic.Mvu.<Framework>`，复用 Core 基元，只实现“框架相关”的那一层。

## 1. 目录与命名约定

```text
src/
  Anilithic.Mvu/                     核心（不新增 UI 引用）
  Anilithic.Mvu.Avalonia/            现有适配库
  Anilithic.Mvu.Wpf/                 新适配库（示例）
    Threading/                       Dispatcher → IExecutionContext 适配
    Bindings/                        属性与编辑绑定
    Collections/                     列表控件 ↔ 快照同步
    Views/                           视图基类与作用域生命周期
    MvuWpfDiagnostics.cs             适配层诊断入口
```

- 程序集、包与命名空间统一为 `Anilithic.Mvu.<Framework>`（一个公开命名空间，文件用文件夹组织）。
- 适配库引用 `Anilithic.Mvu`，不引用其他适配库；共享逻辑先下沉到 Core。
- 适配库声明 `IsAotCompatible`，不得引入反射式属性访问；属性一律通过框架自身的强类型属性对象或 setter 委托访问。

## 2. 必须实现的适配点

| 适配点 | 职责 | Core 依赖 |
|---|---|---|
| 执行上下文 | `CheckAccess` / `TryPost` / `Unavailable`，排队语义 | `IExecutionContext` |
| 属性绑定 | 业务值投影 → 值比较 → 写入控件属性；失败隔离与一次重建 | `ErrorBoundary`、`BindingScope` |
| 编辑绑定 | 控件文本可观察流 → `EditChannel`；程序写回重入标记由通道负责 | `EditChannel<TModel,TMsg>`、`EditRevisionSource` |
| 列表同步 | 稳定通知集合设为 ItemsSource；`Offer` 差异计算与分片应用；按业务键恢复选中 | `KeyedItems`、`UiWorkScheduler`、`ErrorBoundary` |
| 视图基类 | 生命周期钩子（构建/重载/附着/分离/关闭）与作用域管理 | `BindingScope` |
| 共享 UI 预算 | 按宿主窗口（TopLevel / Window）提供 `UiWorkScheduler` | `UiWorkScheduler` |
| 诊断入口 | 静态 `FaultHandler` + `Report` | `RuntimeFault` |

不要在适配层重新实现队列、Effect 执行、差异算法或错误边界——这些属于 Core，多框架共享才能保持行为一致。

## 3. WPF 示例骨架

```csharp
// Threading/DispatcherAdapter.cs
public sealed class DispatcherAdapter : IExecutionContext, IDisposable
{
    private readonly Dispatcher _dispatcher;
    private int _stopped;

    public DispatcherAdapter(Dispatcher dispatcher) => _dispatcher = dispatcher;

    public event Action? Unavailable;

    public bool CheckAccess() => _dispatcher.CheckAccess();

    public bool TryPost(Action action)
    {
        if (Volatile.Read(ref _stopped) != 0)
            return false;

        try
        {
            _dispatcher.BeginInvoke(action, DispatcherPriority.Background);
            return true;
        }
        catch (InvalidOperationException)
        {
            Interlocked.Exchange(ref _stopped, 1);
            return false;
        }
    }

    public void Dispose() => Interlocked.Exchange(ref _stopped, 1);
}
```

```csharp
// Bindings/PropertyBinding.cs（要点）
// 1. 创建投影的可观察对象（或多个订阅者）。
// 2. 先连接框架绑定，再订阅 Store，使 Store 的首次推送写入控件。
// 3. 业务值比较使用调用方比较器；转换在比较之后执行。
// 4. 选择器/转换失败 → ErrorBoundary.Report(ex, _ => Rebuild())。
// 5. Rebuild：断开旧连接 → 重新连接 → 重新订阅 → 推送最新 Model。
// 6. 重建后仍失败时把异常抛给边界，使该代次进入 Failed。
```

```csharp
// Collections/ListBinding.cs（要点）
var items = new ObservableCollection<TItem>();   // 稳定实例
owner.ItemsSource = items;

void Offer(ImmutableArray<TItem> snapshot)
{
    // 快照身份去重 → 计划（大列表后台）→ 分片应用 → 恢复选中
    var edits = KeyedItems.Plan(displayed, snapshot, key, keyComparer, itemComparer);
    KeyedItems.ApplyBatch(items, edits, cursor, maxOperations, budget);
}
```

文本编辑绑定直接复用 `EditChannel`：

```csharp
var channel = new EditChannel<TModel, TMsg>(store, new EditChannelOptions<TModel, TMsg>
{
    ReadModelText = static m => m.Text,
    ReadModelRevision = static m => m.Revision,
    CreateEditMessage = static (text, revision) => new TextEdited(text, revision),
    ReadControlText = () => editor.Text,
    WriteControl = text => editor.Text = text,   // 通道内部有重入标记
    CoalesceKey = "text"
});
editor.TextChanged += (_, _) => channel.Submit(editor.Text);
```

## 4. 视图基类

视图基类只做三件事：

1. 首次构建建立临时 `BindingScope`，成功转为活动作用域，失败释放临时作用域并上报。
2. 重载/重建时先释放旧作用域，再重新构建并连接原 Store。
3. 附着 / 分离使用子作用域：附着期资源随分离释放，再次附着创建新作用域并同步当前状态。

页面关闭由拥有者释放视图并 `Stop` 它创建的 Store；子视图通过构造参数借用 Store 与 Dispatch，不拥有关闭权。

## 5. 行为清单

新适配库的测试至少覆盖：

- 初始投影写入、无关状态不重复写入、比较器生效。
- 选中器/转换抛异常 → 保留旧值 → 自动恢复一次 → 再次失败进入 `Failed`。
- 编辑：用户输入派发一次、程序写回不派发、旧版本回执不覆盖、满队列合并与 `Flush`。
- 列表：快照去重、插入/移动/删除/替换、ItemsSource 稳定、重复键报错保留旧投影、选中恢复、大快照后台计划。
- 生命周期：构建、重载、附着、分离、关闭的资源登记数量正确、释放幂等。
- 调度：`TryPost` 失败或宿主关闭时 Store 返回 `DispatcherUnavailable`。

## 6. 与 Core 的边界

| 属于 Core（共享） | 属于适配库 |
|---|---|
| Store、队列、Effect 执行与额度 | Dispatcher / 事件循环接入 |
| 差异算法与分批应用 | ItemsSource、选中、容器回收 |
| 编辑版本与重入规则 | 控件文本读写与可观察流 |
| 错误边界状态机 | 区域可视化与恢复入口 |
| UI 工作预算切片 | 宿主窗口级的调度器归属 |
| 诊断通道与故障记录 | 框架日志/调试输出接入 |
