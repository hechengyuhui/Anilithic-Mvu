# 分层与运行时状态机

本文描述已实现代码的分层、状态机与契约。设计目标与更完整的运行规则见 [`agents/`](../agents/README.md)。

## 1. 分层

```text
业务应用
  ├─ Model / Msg / Update / 服务 / 页面工厂 / 宿主
  ↓
Anilithic.Mvu.Avalonia（UI 适配库）
  ├─ DispatcherAdapter       IExecutionContext → Avalonia Dispatcher
  ├─ AvaloniaUiWork          TopLevel 级共享 UiWorkScheduler
  ├─ MvuView / MvuView<T…>   声明式视图 + BindingScope 生命周期
  ├─ BindMvu / BindEditMvu   属性投影、编辑通道适配
  ├─ ListBinding<T,TKey>     不可变快照 → 原生列表
  └─ MvuAvaloniaDiagnostics  适配层全局诊断入口
  ↓
Anilithic.Mvu（核心，零 UI 依赖）
  ├─ Store<TModel,TMsg>      有界队列、串行 Update、Effect 执行、诊断
  ├─ Transition / EffectRequest / EffectSupervisor
  ├─ BufferedLatest          过载时的本地最新值
  ├─ BindingScope / ErrorBoundary
  ├─ EditChannel / EditRevisionSource
  ├─ KeyedItems              按业务键差异计算与分批应用
  ├─ UiWorkScheduler         共享 UI 工作预算
  └─ ManualExecutionContext  测试用单线程执行上下文
```

核心库不出现 Avalonia 类型；UI 适配库不出现业务类型。业务应用只依赖两套公开 API 与自己的 Model/Msg。

开发期检查器（`Declarative.Avalonia.AgentTools`）只在示例应用的 Debug 配置中引用，不属于库的分层与发布依赖，接入方式见 [Agent 工具与控件演示](agent-tools.md)。

## 2. 消息处理状态机

一条消息在 `Store` 内的处理顺序：

```text
TryDispatch / TryDispatchLatest
        │  接纳（容量、Closed、Faulted）
        ▼
有界队列（同 key 队尾可合并；终态消息占用预留位置）
        │  ScheduleDrain：单一调度标记 → IExecutionContext.TryPost
        ▼
ProcessBatch（单次最多 32 条或约 2 ms）
        │
        ├─ Update(model, msg)      失败 → 保留旧 Model，上报 RuntimeFault
        ├─ 校验 Transition.Model 非空
        ├─ Effect 接纳：已接纳操作上限 / 待启动上限 → 预留终态位置
        ├─ 提交 Model（引用不同才通知订阅者）
        ├─ 通知订阅者（逐个隔离异常；订阅者 Stop 后停止后续通知）
        └─ 启动 Effect（未关闭且未故障）
```

- `_drainPosted` 保证同一 Store 只有一个排队中的处理任务；`_draining` 防止重入执行批次。
- Drain 之后若仍有工作则重新调度，保持原消息顺序。
- `DrainSlice` 是走 `UiWorkScheduler` 时的切片形式：返回 `false` 表示让出预算、由调度器稍后继续。

## 3. Effect 状态机

```text
接纳 → pending ──启动──▶ running ──终态──▶ claimed
          │                  │
          │                  ├─ Success → Completed(msg)
          │                  ├─ 异常   → Failed(OperationFailure)
          │                  ├─ 取消   → Cancelled(reason)
          │                  └─ 超时   → Failed(Timeout)，物理任务继续观察
          │
          └─ Latest 被替换 / Stop → voided（释放接纳名额与预留位置，终态作废）
```

- 接纳上限：`MaxAcceptedOperations`（默认 20）= Store 内活动 + 待启动。
- 活动上限：`MaxActiveEffects`（默认 4）与 `EffectSupervisor` 的应用级额度（默认 12）共同约束。
- 待启动上限：`MaxPendingEffects`（默认 16）。
- 终态预留位置独立计数；终态节点与普通消息按入队顺序统一消费。
- 取消使用 `CancellationTokenSource.CancelAsync()`，避免同步运行第三方取消回调；取消后的任务在实际退出前继续计入额度。
- Latest 替换：待启动的前驱直接作废；运行中的前驱标记 `voided` 并请求取消（原因 `Replaced`）。

## 4. 通知与绑定

`Store.Subscribe` 的契约：

1. 在执行上下文中登记订阅并同步推送当前 Model（不在上下文线程时通过 `TryPost` 投递，且用引用比较避免旧快照覆盖新状态）。
2. 后续回调只接收已提交的新状态；订阅者异常被隔离并上报，不影响其他订阅者。
3. 释放句柄后不再收到回调。

`BindingScope` 负责资源生命周期：逆序释放、异常聚合（配置了错误回调则逐条上报）、释放幂等、释放后 `Add` 立即释放资源、子作用域先于更早登记的资源释放。

`ErrorBoundary` 状态机：

```text
Healthy ─失败→ RecoveryQueued ─排队执行→ Recovering ─成功→ Healthy（代次 +1）
                                          └─失败→ Failed
Failed ─TryRequestRecovery→ RecoveryQueued（开启新代次）
任意状态 ─Close→ Closed
```

同一失败代次最多自动恢复一次；恢复期间再次失败由边界判定为 `Failed`。恢复动作在同一执行上下文中排队执行，不在集合通知栈内递归重建。

## 5. 编辑通道

```text
用户输入 → Submit(text)
             ├─ 与已发送文本相同 → 忽略
             ├─ 分配版本（EditRevisionSource，可多编辑器共享）
             ├─ 有 CoalesceKey → BufferedLatest（满队列保留最新值）
             └─ 否则 TryDispatch
状态回流 → OnModel
             ├─ revision < 已发送版本 → 忽略（旧回执）
             ├─ 对齐已发送文本/版本
             └─ 控件文本不同 → 程序写回（重入标记内，不产生编辑消息）
```

- 文本相同不写控件，保持光标、选区与输入法组合状态。
- 程序重置由业务发送明确消息并推进版本；绑定据版本对齐。
- 保存前调用 `Flush()`，保证编辑消息先于保存命令入队。

## 6. 列表同步

`ListBinding<TItem,TKey>.Offer(ImmutableArray<TItem>)`：

1. 快照引用相同 → 跳过；已有待处理目标 → 只保留最新目标。
2. 当前显示快照与目标相同 → 只恢复选中。
3. 差异计算：`KeyedItems.Plan`（键顺序相同走 O(n) 快路径；结构变化用工作列表；重复键在写入前报错）。条目数超过 256 时在线程池计算并观察取消。
4. 应用：`KeyedItems.ApplyBatch` 每次最多 32 个操作或约 2 ms，可经 `UiWorkScheduler` 分片。
5. 完成后 `_displayed = 目标`，按业务键恢复选中，若有新目标则继续。

差异计算使用 `KeyedPlanBuffer` 复用工作列表、操作列表与键集合；内存占用随最大列表规模保留，
换取同步期间不再重复分配。只移动一项（拖拽、轮换）会走 O(n) 快速路径，只产生一个 Move；
整表逆序等结构变化仍可能产生 O(n) 个操作。列表长期空闲、关闭或明显缩小时可调用
`ListBinding.TrimPlanBuffer()` 回收工作区。消息队列与 UI 队列在排空后把底层容量回落到较小值，
避免突发流量长期占用内存。

部分应用失败时标记投影失效，并由错误边界以“清空 + 重建”的显式数据集替换恢复。

## 7. 故障与诊断

- `RuntimeFault` 记录单调序号、时间、阶段、错误码、消息与原始异常。
- 诊断投递走有界异步通道（默认 128 条）：缓冲满只保留计数；诊断回调抛异常后停止向它发送并保留最后故障。
- Store 入口在 `Faulted` 时返回 `DispatcherUnavailable`；执行上下文 `Unavailable` 同样使 Store 失效。
- `MvuAvaloniaDiagnostics.FaultHandler` 是绑定、列表与视图的默认诊断入口（未配置 `ErrorBoundary` 时）。

## 8. 预算

| 参数 | 默认值 | 位置 |
|---|---|---|
| 单次 Drain | 32 条 / 2 ms | `StoreOptions.DrainBatchSize` / `DrainTimeBudget` |
| 普通消息容量 | 128 | `StoreOptions.MessageCapacity` |
| 活动 Effect | 4（Store）/ 12（应用） | `StoreOptions.MaxActiveEffects` / `EffectSupervisor` |
| 待启动 Effect | 16 | `StoreOptions.MaxPendingEffects` |
| 已接纳操作 | 20 | `StoreOptions.MaxAcceptedOperations` |
| 诊断缓冲 | 128 | `StoreOptions.DiagnosticCapacity` |
| 列表 Apply 切片 | 32 操作 / 2 ms | `ListBinding.MaxApplyOperationsPerSlice` |
| 共享 UI 窗口 | 4 ms | `UiWorkScheduler.SliceBudget` |
| 停止宽限 | 200 ms | `StoreOptions.StopGracePeriod` |

## 9. 测试策略

- 核心测试使用 `ManualExecutionContext`：消息、Effect 回执与诊断投递都由测试显式驱动，断言确定。
- 界面测试使用 Avalonia headless：真实控件、真实 `AvaloniaProperty` 与 `ObservableCollection` 通知。
- 覆盖行为：消息顺序、引用不变不通知、容量与合并、终态旁路、Latest/Serial、超时与取消、额度拒绝、停止后迟到结果、订阅者异常隔离、调度失败、编辑回执、列表增删移改与选中恢复、错误边界代次、UI 预算切片。
- 压力与基准：并发投递、投递中停止、Effect/超时洪水、订阅 churn、诊断洪水、大列表与过期计划；微基准见
  `tests/Anilithic.Mvu.Perf`，核对结论见 [稳定性与性能核对](stability-performance-review.md)。
- AOT 冒烟：`Anilithic.Mvu.ControlsDemo --self-check` 在 Native AOT Release 产物中重跑控件级交互与渲染断言，见 [Native AOT 验证](aot-verification.md)。
