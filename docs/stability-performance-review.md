# 稳定性与性能核对

本文按 [`agents/`](../agents/README.md) 中的行为契约逐项核对实现，并用压力测试与微基准验证
“可能造成不稳定或性能问题”的位置。核对对象：`Anilithic.Mvu`、`Anilithic.Mvu.Avalonia` 与演示宿主。

测得环境：.NET 11.0.0，Windows 10.0.26300，20 逻辑核心，Workstation GC（Interactive），
Release 微基准、Debug 行为测试；Native AOT 结果为 `win-x64`。

## 1. 结论

- 发现并修复 **9 处**稳定性风险（委托分配、取消源、调度器失效、窗口级泄漏、过期列表计划、
  诊断重入、停止竞态、选中写回、订阅观测），以及 **12 处**内存/GC/UI 线程相关问题
  （队列容量保留、调度器容量保留、差异计划重复分配、列表中间快照引用、逐条诊断闭包、
  选中全量扫描、过期计划停滞、诊断批次投递、单项移动退化为 O(n) 个 Move、列表切片闭包、
  操作列表容量过冲、取消计数竞态）。
- 压力测试与新增断言全部通过：核心测试 **87**（含 10 项并发/过载压力测试、4 项内存保留测试、
  5 项列表差异优化测试），Avalonia 测试 **39**（含列表压力、选中扫描、窗口释放）；
  AOT 自检 34/34；MCP 交互回归 56/56。
- 运行时快照稳定：同一 soak 在 21,248 与 48,512 次迭代时活堆均为 **2.26 MB / 26.3k 对象**；
  优化后 55,040 次迭代活堆 **1.98 MB**，没有 EffectOperation、取消源、定时器或异步状态机累积。
- 突发后内存可回落：消息队列容量 **262,144 → 64**、托管内存 **6.2 MB → 0.2 MB**；
  共享调度器 **1.2 MB → 0.2 MB**；大列表操作列表容量由 **393 KB 收缩到 240 KB**。
- 关键路径已消除框架自身分配：消息处理每条约 **24 B/op**（等于一次不可变 Model 复制），
  合并派发 **0.8 B/op**，状态通知与 UI 调度 **0 B/op**；1 万项列表 Plan **≈ 0 KB/次**。
- **单项移动/轮换从 ~9,999 个 Move 降为 1 个 Move**（1 万项计划 0.3 ms）；soak 迭代吞吐由
  约 1.7k/s 提升到约 20k/s，列表 Apply 分配从 363 MB/30s 降至以整表逆序为主的 34–41 MB/14s。
- UI 线程同步片段实测：Drain 批（32 条）**0.004 ms**、列表 Apply 切片（32 操作）**0.654 ms**、
  64 订阅通知轮 **0.001 ms**；共享 UI 切片预算 4 ms，在每项阻塞 1 ms 的极端样例下最大 **6.36 ms**
  （预算在两项之间检查，不中断已开始的工作项，与文档一致）。
- 仍存在 **10 项**属于设计约束或测量范围的残余风险，已在第 8 节列出处置建议。

## 2. 文档契约核对

| 文档契约 | 实现与验证 | 结论 |
|---|---|---|
| Drain 委托在 Store 创建时缓存；缓存 Dispatch/Drain 以合并 UI 排队 | 原先每次调度传入方法组，产生委托分配；已改为构造函数缓存 `_drainAction` / `_drainSliceAction` / `_pumpAction` | 已修复，见 S1 |
| 单次 Drain 最多 32 条或约 2 ms | `ProcessBatch` 检查条数与 `DrainBatchSize`/`DrainTimeBudget`；`LongRunningDrainYieldsAndResumes` 与并发压力测试覆盖 | 符合 |
| 普通消息容量满返回 Overloaded；已接纳 Effect 终态可入预留位置 | 容量、合并、终态旁路测试；压力测试校验队列/预留不变量 | 符合 |
| TryDispatchLatest 只合并队尾同 key 的绝对值，命令构成边界 | `MessageQueue.TryCoalesceTail` + 顺序边界测试；200 万次合并基准 0.8 B/op | 符合 |
| 每 Store 4 活动/16 待启动/20 已接纳，应用 12；取消未退出继续计数 | 额度、替换、超时、取消计数测试；`TimeoutFlood` 验证 60 个操作只发布一次终态且额度归零 | 符合 |
| Effect 终态只发布一次（成功/失败/取消/超时竞争） | `TerminalClaimed` + 压力测试；超时后物理任务继续观察 | 符合 |
| 诊断每应用 128 条，缓冲满保留聚合计数 | `FaultReporter` 有界投递；50,000 故障洪水：投递 12,504、丢弃 37,496、Store 保持可用 | 符合 |
| 订阅：执行上下文内登记、同步推送、异常隔离、句柄释放 | 订阅/异常/释放测试；4 线程订阅 churn 后 `ActiveSubscriptions == 0` | 符合，新增可观测字段（S9） |
| Stop：原子关闭入口、清空待执行、异步取消、释放订阅、不阻塞 UI | 停止与迟到结果测试；跨线程 Stop 竞态压力测试 | 符合，补强 in-flight 提交检查（S7） |
| 列表：快照身份去重、同键 O(n) 快路径、结构变化工作列表最坏 O(n²)、按 32 操作/2 ms 分片 | 差异/应用测试；10,000 项逆序计划 55–76 ms，单项移动走 O(n) 快路径（1 个 Move）；4,000 项同步与过期计划测试 | 符合，补强计划取消（S5）与单项移动（M9） |
| 列表 Plan 不在后台读取变化的 ObservableCollection | 计划输入为 `ImmutableArray` 快照；后台计算只读不可变快照 | 符合 |
| 共享 UI 工作预算（约 4 ms/窗口） | `UiWorkScheduler` 时间片与轮转测试；100 万工作项 0 分配 | 符合 |
| Dispatcher/调度失败进入故障状态，后续入口不可用 | 上下文失效、Post 失败、共享调度器释放/拒绝测试 | 符合，见 S3 |
| 订阅通知只在 Model 引用变化时发生 | `SubscriberIsNotNotifiedWhenModelReferenceIsUnchanged` | 符合 |
| 回调中再次 Dispatch 按入队顺序处理 | 重入派发测试（2,000 连续回调）+ 并发压力测试 | 符合 |
| BindingScope 逆序释放、聚合异常、幂等 | 作用域测试 | 符合 |
| 错误边界同代次自动恢复一次，再失败进入 Failed | 边界测试；演示工作页自检 | 符合 |
| AOT 静态路径 | `IsAotCompatible`、无反射绑定、自检 34/34、`Dynamic code supported: False` | 符合 |

## 3. 发现与修复

| ID | 风险 | 处置 | 证据 |
|---|---|---|---|
| **S1** | `ScheduleDrain`/`SchedulePumpEffects` 每次使用方法组与闭包，逐条消息产生委托分配，与文档“缓存 Drain 委托”不一致 | 在构造函数缓存 `Action`/`Func<bool>`，调度器路径复用同一委托 | 逐条 dispatch+drain 分配 **80 → 24 B/op**（24 B 为一次 Model 复制），吞吐 1.3M → 2.5M ops/s |
| **S2** | 每个 Effect 都创建链接 `CancellationTokenSource`，即便 Parallel/Serial 只需要观察 Store 生命周期令牌 | 仅 `Latest` 或带 `Timeout` 的操作创建操作级取消源；取消计数与实际取消源解耦 | 同步 Effect **280 → 216 B/op**，吞吐 1.22M → 1.38M ops/s |
| **S3** | Store 使用共享 `UiWorkScheduler` 时，调度器已释放或拒绝排队会让消息永远留在队列，而 `TryDispatch` 仍返回 Accepted（静默停滞） | `UiWorkScheduler.Post` 返回接纳结果；释放时触发 `Disposed`；Store 据此进入 `Faulted`（`SchedulerUnavailable`/`SchedulerDisposed`） | 新增 2 个测试：调度器释放、拒绝工作时 `TryDispatch` 返回 `DispatcherUnavailable`，不再静默挂起 |
| **S4** | `AvaloniaUiWork` 每个窗口创建 `DispatcherAdapter` 并订阅 `Dispatcher.ShutdownStarted`；应用忘记 `Release` 时窗口级调度器与适配器无法回收 | 窗口 `Closed` 时自动释放，并延迟到页面清理之后执行，避免关闭时产生伪故障；`Release` 幂等 | 新测试：关闭窗口后 `UiWorkScheduler.Disposed` 触发，`For` 返回新实例 |
| **S5** | 大列表后台差异计划被新快照取代时仍继续计算，且完成结果可能覆盖新目标 | 计划代次 + 取消：新快照到达且尚未开始应用时取消旧计划；过期结果按代次丢弃；取消/失败后正确重启 | 新测试：4,000 项快照被逆序快照取代，最终显示最新顺序且不卡死；30 轮 500 项轮转连续同步 |
| **S6** | `ErrorBoundary.Report` 在锁内调用应用诊断回调，回调重入边界或关闭页面时存在状态竞争 | 故障对象在锁内生成，回调在锁外执行 | 现有边界测试全部通过（用户重试、恢复失败、关闭） |
| **S7** | 跨线程 `Stop` 与 Drain 并发时，已开始的 Update 仍会提交状态 | 提交前再次检查关闭/故障，必要时作废已接纳 Effect | 新测试：Update 执行中 Stop，Model 保持旧值 |
| **S8** | 每次列表同步结束都写 `SelectedIndex`，造成多余的选中事件/布局工作 | 仅索引变化时写入 | Avalonia 列表测试与压力测试通过 |
| **S9** | 订阅数量不可观测，泄漏难以验证 | `StoreMetrics` 增加 `ActiveSubscriptions` / `ActiveCapacitySubscriptions` | 订阅 churn 测试断言归零 |

## 4. 压力测试结果

新增 `tests/Anilithic.Mvu.Tests/StressTests.cs`（10 项）、`MemoryTests.cs`（4 项）、
`KeyedItemsTests` 列表差异优化测试（5 项）与 `tests/Anilithic.Mvu.Avalonia.Tests/ListStressTests.cs`（4 项）。

| 场景 | 条件 | 结果 |
|---|---|---|
| 并发投递 | 8 线程 × 3,000 条 = 24,000 条 | 全部处理，无丢失，~0.6 s；队列/额度不变量持续成立 |
| 投递中停止 | 4 线程持续投递 + 另一线程 Drain，300 ms 后 Stop | 生产者全部退出；Close 后入口返回 `Closed`；停止后 Model 稳定 |
| 同步 Effect 洪水 | 5,000 个同步终态 | 活动/待启动/已接纳/预留/取消计数全部归零 |
| 超时洪水 | 60 个 20 ms 超时、取消后退出的任务 | 每个操作恰好一次 Timeout 终态；额度与 Supervisor 归零；无拒绝 |
| 订阅 churn | 4 线程持续订阅/释放，同时 2,000 条消息 | 无异常；结束时 `ActiveSubscriptions == 0` |
| 重入派发 | 订阅回调中继续派发，累计 2,000 条 | 全部处理，队列清空 |
| 诊断洪水 | 500 次 Update 异常，诊断容量 8 | 已投递 + 已丢弃 = 总数；Store 保持可用 |
| 调度器失效 | 调度器释放 / 拒绝排队 | Store `Faulted`，入口 `DispatcherUnavailable`，不静默停滞 |
| in-flight Stop | Update 内部调用 Stop | 本条消息不提交，Model 不变 |
| 大列表同步 | 4,000 项后台计划 + 应用（分片） | 顺序正确，重复快照跳过，耗时可接受 |
| 过期计划 | 4,000 项快照被逆序快照取代 | 只显示最新快照，无卡死 |
| 过期计划失败 | 300 项重复键快照被有效快照取代 | 过期计划的异常被丢弃，最新快照正常应用 |
| 连续同步 | 30 轮 × 500 项结构变化 | 每轮顺序正确 |
| 队列容量回收 | 突发 20,000 条后 Drain | 容量 262,144 → 64，托管内存 6.2 MB → 0.2 MB |
| 队列停止回收 | 突发 20,000 条后 Stop | 队列容量回落到 64 |
| 调度器容量回收 | 突发 50,000 个工作项 | 排空后 `PeakPendingWorkItems == 0`，容量释放 |
| 有界队列指标 | 容量 128 填满 + 溢出 | `QueueCapacity ≤ 256`，溢出返回 `Overloaded` |
| 单项轮换 | 1 万项左移一位 | 1 个 Move，0.3 ms；集合顺序正确 |
| 单项移动 + 内容替换 | 1 万项范围内移动并改标题 | 1 个 Move + 按需 Replace |
| 大计划容量 | 5,000 项逆序 | 操作数组容量收缩到实际编辑数（约 240 KB） |
| 取消计数竞态 | 3 次 soak 结束后 Stop | `cancelled=0`（修复前偶发 1） |
| 长时间 soak 稳定性 | 21,248 / 48,512 次迭代 hold+GC | 活堆 2.26 MB，对象数 26.3k，无累积 |

## 5. 微基准

`tests/Anilithic.Mvu.Perf`，Release，单线程/Workstation GC：

| 场景 | 操作数 | 耗时 | 吞吐 | 分配 |
|---|---:|---:|---:|---:|
| 逐条投递 + Drain（含一次 Model 复制） | 300,000 | 102.1 ms | 2.94M ops/s | 24 B/op |
| 批量投递（128/批） | 256,000 | 48.8 ms | 5.25M ops/s | 24 B/op |
| `TryDispatchLatest` 队尾合并（2M 次） | 2,000,000 | 78.2 ms | 25.6M ops/s | 0.8 B/op |
| 状态通知（64 订阅） | 12,800,000 | 141.3 ms | 90.6M 回调/s | 0 B/op |
| 同步 Effect 终态 | 500,000 | 358.8 ms | 1.39M ops/s | 216 B/op |
| 故障洪水 + 有界诊断（容量 8） | 50,000 | 83.3 ms | 0.60M ops/s | 367.9 B/op（含异常对象） |
| 共享 UI 工作项 | 1,000,000 | 92.2 ms | 10.8M ops/s | 0 B/op |
| 列表 Plan：1 万项单项移动/轮换 | 10,000 | 0.3 ms | — | 1 个 Move，≈0 KB |
| 列表 Plan：1 万项无变化/同键替换 | 10,000 | 0.2–0.3 ms | — | 0 / 10,000 替换，≈0 KB |
| 列表 Plan：1 万项逆序（最坏路径） | 10,000 | 55–76 ms | — | 9,999 个 Move，≈0 KB |
| 列表 Apply：1 万次插入通知 | 10,000 | 1.0 ms | 9.9M ops/s | 98.2 B/op（框架事件参数） |

早期实现在同一工具下的对照：逐条 dispatch+drain **80 B/op**、同步 Effect **280 B/op**；
修复后分别为 **24 B/op**（仅 Model 复制）与 **216 B/op**。

## 6. 内存、GC 与 UI 线程专项

### 6.1 本轮修复

| ID | 问题 | 处置 | 证据 |
|---|---|---|---|
| **M1** | 突发后消息队列长期保留大数组（20 万条消息后约 6.2 MB） | 队列排空/清除时把底层容量回落到 64；`StoreMetrics.QueueCapacity` 可观测 | 容量 **262,144 → 64**，托管内存 **6.2 MB → 0.2 MB** |
| **M2** | 共享调度器突发后保留 10 万项队列容量 | 排空时 `TrimExcess` 并重置峰值；新增 `PeakPendingWorkItems` | 托管内存 **1.2 MB → 0.2 MB**，峰值归零 |
| **M3** | 每次列表同步重新分配工作列表、操作列表与键集合（1 万项逆序约 1.1 MB/次） | 新增 `KeyedPlanBuffer` 复用工作区；`ListBinding` 持有并复用 | 1 万项 Plan 分配 **768 KB–1.1 MB → ≈0 KB/次** |
| **M4** | 列表绑定保留 `_target` / `_planned` 等中间快照引用 | 消费后与同步完成后清空引用，只保留显示快照与最新目标 | 降低大列表同步期间的额外快照保留 |
| **M5** | 每条故障创建一个闭包并单独排队，故障风暴产生额外 GC 与 UI 队列项 | 故障进入有界队列，用单个缓存委托按批投递；队列满只记计数 | 5 万故障仍保持 12,504 投递 / 37,496 丢弃；每批一次 Post |
| **M6** | 每次同步结束都可能 O(n) 扫描定位选中项 | 选中索引仍指向所选业务键时直接返回；仅失效时扫描 | 1,000 项同内容同步键调用 **≈2,001 次**（2n 计划比较 + 1 次快速校验） |
| **M7** | 过期后台计划若在取消前完成，会丢弃结果但留下 `_syncing=1`，后续快照永久停滞 | `StartApply` 发现代次过期时走 `CancelPlan` 重启最新目标 | 4,000 项快照被新快照取代的测试通过 |
| **M8** | 订阅与队列容量缺少观测，难以验证回收 | `StoreMetrics` 增加 `ActiveSubscriptions`、`ActiveCapacitySubscriptions`、`QueueCapacity`；调度器增加 `PeakPendingWorkItems` | 内存测试与 churn 测试断言归零 |
| **M9** | 只移动一项（拖拽、轮换）会被通用差异算法展开成约 n 个 Move，规划 O(n²)、原生集合产生 n 次通知 | 新增 O(n) 单次移动识别：移动区间首尾交换模式直接产生 1 个 Move，再按对齐补齐内容替换 | 1 万项计划 **9,999 → 1 个编辑**，0.3 ms；soak 吞吐约 1.7k → 20k 迭代/s |
| **M10** | 每个列表 Apply 切片都创建 `Func<bool>` 闭包/委托 | 缓存 `Action` 与 `Func<bool>`，`PostApplySlices` 复用 | 消除每个切片的委托分配与闭包捕获 |
| **M11** | 大型计划后操作列表容量按 1.5x 增长（10k 逆序保留 16,384 项 / 393 KB） | 大计划完成后把容量收缩到实际编辑数；`KeyedPlanBuffer.Trim()` 供空闲时显式释放 | 操作数组 **393 KB → 240 KB**，后续同规模同步仍复用 |
| **M12** | Stop/替换在锁外发起取消时，任务可能恰好完成，导致 `CancelledNotExited` 永久 +1 | 操作增加 `Finished` 标记；取消计数与完成互锁，完成后不再计数 | 3 次 soak 结束时 `cancelled=0`（修复前偶发 1） |

### 6.2 UI 线程同步片段

`tests/Anilithic.Mvu.Perf` 用 500 次采样记录最长单段耗时（Release）：

| 片段 | 预算 | 实测最大 |
|---|---|---:|
| Drain 批（32 条消息 + 通知） | 32 条 / ~2 ms | **0.004 ms** |
| 列表 Apply 切片（32 个集合操作） | 32 操作 / ~2 ms | **0.654 ms** |
| 通知轮（64 个订阅者） | 与 Drain 共享预算 | **0.001 ms** |
| 共享 UI 切片（每项阻塞 1 ms） | 4 ms/窗口 | **6.36 ms** |

共享 UI 切片超出 4 ms 是因为预算在**工作项之间**检查，不中断已经开始的一项：
极端样例中每个工作项阻塞 1 ms，最后一个工作项会把切片推过预算。实际工作项应保持短时；
超出的部分在下一调度窗口继续，不会让单次占用无限增长。

### 6.3 仍需要注意的内存/GC/UI 点

- **集合通知本身有成本**：1 万次 `ObservableCollection` 插入约 960 KB 分配（约 98 B/次，框架事件参数），
  1 万项整表逆序约 72 B/次编辑。本框架只负责把操作数控制在切片预算内；超大列表可考虑分页/窗口化。
- **复用工作区有内存换 GC 的取舍**：1 万项列表的 `KeyedPlanBuffer` 常驻约 0.56 MB
  （工作列表 80 KB、操作列表 240 KB、键集合 242 KB），换取每次同步接近零分配。
  列表缩小、清空或页面关闭时自动/显式调用 `Trim()` 回收。
- **单项移动已走快路径**：拖拽/轮换只产生 1 个 Move；整表逆序仍是 O(n) 个 Move、规划 O(n²)，
  属于文档接受的边界。插入到列表头部等“非单次移动”的结构变化仍可能产生较多 Move。
- **选中索引失效时的扫描**：`Replace` 等操作可能让控件丢失选中索引，此时仍需 O(n) 定位一次；
  常见无变化/同键更新已走快速路径。
- **同步 Effect 与诊断消费者**仍在执行上下文运行；长同步工作或重 I/O 仍会阻塞帧（见下一节）。

### 6.4 运行时 dump 与分配归因

用 `dotnet-gcdump`、`dotnet-dump`、`dotnet-counters`（10.0.750501）对一个持续 soak 进程采样。
soak 覆盖：64 个订阅者、1 万项列表、同步/超时/Latest Effect、故障、共享 UI 调度与消息洪流；
脚本 `scripts/memory-soak.ps1` 会在 hold 阶段强制 GC 后采集 gcdump / full dump / counters。

**活对象稳定性**（hold + 全量 GC 后）：

| 采样点 | 活堆 | 对象数 |
|---|---:|---:|
| 21,248 次迭代 | 2,259,285 B | 26,317 |
| 48,512 次迭代 | 2,258,973 B | 26,314 |
| 优化后 55,040 次迭代 | 1,978,857 B | 24,893 |

两次相差 27,264 次迭代，托管堆与对象数几乎不变；`dumpheap -stat` 未发现
`EffectOperation`、`CancellationTokenSource`、`Timer`、`Task`/异步状态机累积（settle 后 active=0）。
live 组成主要是：`CollectionEdit<PerfItem>[]` 240 KB、`HashSet` 桶 242 KB、4 份 10k 快照 320 KB、
10k 条目对象 400 KB、队列数组 1.5 KB、64 个订阅约 5 KB。

**分配率归因**（soak 自带的分类计数，12–14 s）：

| 分类 | 分配量 | 说明 |
|---|---:|---|
| 快照创建（soak 自身） | 192–228 MB | 每 100 次迭代新建 10k 引用快照（80 KB），是分配率主项，不属于框架 |
| 列表 Apply | 34–41 MB | 主要来自整表逆序的 10k 次集合通知；单项轮换已降为 1 次 |
| 泵/消息/Effect | 10–12 MB | 约 240k–285k 条消息，约 40 B/条（含 24 B Model） |
| Plan | 1.2–1.5 MB | 工作区扩容一次后接近零 |
| 调度器 | 0.4–0.5 MB | 每 16 次迭代一个空工作项 |

进程级 counters：分配率 **16–23 MB/s**（由快照主项驱动），GC 堆在 **7–10 MB** 间锯齿，
Gen0 约 1–2 次/秒，Working Set 约 **58 MB**。

**发现的真实热点**：修复前，列表轮换一项会被通用差异算法展开成约 9,999 个 Move，
soak 的 Apply 分配达到 **363 MB/30 s**，迭代吞吐仅约 1.7k/s。加入单次移动识别后，同样操作
只产生 1 个 Move，吞吐约 **20k/s**；Apply 分配降到以整表逆序为主的 34–41 MB/14 s。

**Avalonia 演示进程**：两次 56 项交互回归后的 gcdump 分别约 3.30/3.35 MB 文件、堆 54 MB；
`ModelSubscription` 35、`ListBinding` 1、`MvuProjection` 各类型数量完全一致，没有绑定/订阅增长。
堆的主要项是渲染/截图用的 2 个约 18.6 MB `Byte[]`（Skia 帧缓冲），与框架无关。
第二次脚本运行出现 3 项“启动诊断为空”类失败，是因为第一次运行故意触发了错误边界并留下诊断，
不是内存泄漏或状态增长。

## 7. 与预算的对照

| 预算（文档） | 实测参考 | 判断 |
|---|---|---|
| 单次 Drain 32 条 / 2 ms | 32 条最大 **0.004 ms** | 余量充足 |
| 列表 Apply 32 操作 / 2 ms | 32 操作最大 **0.654 ms** | 余量充足 |
| 共享 UI 窗口约 4 ms | 10.8M 项/s；1 ms/项极端样例 6.36 ms | 符合“项之间检查预算”的设计，单项需短时 |
| 诊断 128 条 | 容量 8 时 50k 故障丢弃 37,496 条，仅保留计数 | 符合有界设计 |
| 普通队列 128 | 容量/合并/终态旁路测试；突发后容量回落 64 | 符合 |
| Effect 并发 4/16/20、应用 12 | 配额测试与超时洪水 | 符合 |

## 8. 残余风险与建议

| 风险 | 说明 | 建议 |
|---|---|---|
| **同步 Effect 占用 UI 线程** | `Run` 的同步部分在 Drain 中执行；文档要求“启动委托保持短时” | 长耗时工作放到异步任务首行之后；CPU 密集工作显式 `Task.Run` |
| **诊断消费者在 UI 上下文执行** | `onError` 在 Store 执行上下文调用；重 I/O 会阻塞帧 | 应用侧只登记故障并异步写日志/磁盘（文档已要求） |
| **列表最坏 O(n²)** | 1 万项完全逆序计划 55–76 ms；单项移动已降为 1 个编辑，但头部插入等结构变化仍可能产生较多 Move；超大列表仍有成本 | 数据分页/窗口化；批量更新合并为一条消息；避免每次按键全量新快照 |
| **集合通知分配** | 1 万次插入约 98 B/次的框架事件参数，属于 `ObservableCollection` 成本；整表逆序约 72 B/次编辑 | 控制单次同步规模；超大列表使用分页/窗口化 |
| **计划工作区常驻内存** | 1 万项列表约 0.56 MB 复用工作区，换取每次同步接近零分配 | 列表缩小、空闲或页面关闭时调用 `ListBinding.TrimPlanBuffer()`；小列表可接受 |
| **Effect 接纳失败对调用方不可见** | `TryDispatch` 只表示消息入队；Effect 额度不足时 Model 保留旧值并上报 `EffectRejected` 故障/指标 | 应用从 Model（如 `IsLoading`/操作状态）呈现繁忙；需要更强回执时可订阅诊断或增加显式状态字段 |
| **终态预留池（默认 20）** | 突发大量操作、终态尚未消费时，会先于其他额度拒绝新操作（压力测试中观察到） | 突发型页面按峰值调大 `MaxTerminalReservations`，或用 Latest 合并读取 |
| 每窗口调度器生命周期 | 已自动随窗口关闭释放；Store 在调度器释放时会进入 Faulted | 页面关闭顺序保持“视图 Dispose → Store.Stop → 释放窗口资源” |
| 订阅集合为写时复制 | 每次订阅/释放复制数组；数千绑定同时 churn 时是 O(n) 成本 | 按功能拆分订阅、避免频繁重建整页绑定 |
| 单机测量 | 20 核工作站，未覆盖低端设备/移动端 | 按设计文档记录设备、刷新率与数据规模后再定预算 |

## 9. 复现

```powershell
# 行为与压力测试
dotnet test tests/Anilithic.Mvu.Tests/Anilithic.Mvu.Tests.csproj
dotnet test tests/Anilithic.Mvu.Avalonia.Tests/Anilithic.Mvu.Avalonia.Tests.csproj

# 微基准（Release）
dotnet run --project tests/Anilithic.Mvu.Perf -c Release
dotnet run --project tests/Anilithic.Mvu.Perf -c Release -- --quick

# 演示交互 + AOT 自检
powershell -ExecutionPolicy Bypass -File scripts/demo-agent-check.ps1
powershell -ExecutionPolicy Bypass -File scripts/aot-verify.ps1

# 运行时 dump：soak + hold + GC + gcdump/full dump/counters
powershell -ExecutionPolicy Bypass -File scripts/memory-soak.ps1 -Seconds 20
```

相关实现：`src/Anilithic.Mvu/Runtime/Store.cs`、`Threading/UiWorkScheduler.cs`、`Bindings/ErrorBoundary.cs`、
`src/Anilithic.Mvu.Avalonia/Collections/ListBinding.cs`、`AvaloniaUiWork.cs`。
