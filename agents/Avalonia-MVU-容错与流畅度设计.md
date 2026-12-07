# 容错与交互流畅度设计

文档版本：1.0  
技术基准：C# 15 / .NET 11、Avalonia 12.x。  
对应文档：[开发设计](Avalonia-MVU-扩展框架开发文档.md) · [代码示例](Avalonia-MVU-代码示例与AOT.md) · [移动端设计](Avalonia-MVU-移动端交互与设计.md)。

本文定义过载、失败、取消与恢复的运行契约。UI 线程承担短时间的状态提交和控件操作，等待、重试、诊断输出、数据准备与持久化由对应异步执行器完成。所有参数均为可配置的初始值，实际预算随设备、刷新率和负载验证。

## 1. 一致性边界与故障归属

| 边界 | 提交与失败语义 |
|---|---|
| 单条 Update | 计算完成且通过业务不变量检查后提交；失败保留原 Model |
| Model 与 Effect 接纳 | Effect 的运行名额、待执行名额和终态位置在 Model 提交前确认；接纳失败保留原 Model，并报告操作繁忙 |
| 属性与列表投影 | Model 为业务事实，投影可短暂落后；失败由所属局部界面恢复 |
| 外部写入 | 以操作 ID、幂等键、服务查询或本地事务确认结果 |
| 进程终止 | 从已完成的检查点及持久操作记录恢复；内存队列中的工作由恢复规则重新确认 |

Update 接收完整、经过边界校验的业务输入。服务结果的重复 ID、非法版本和缺失字段转换为数据失败，避免把无效列表提交后再交给界面发现。运行时也检查 Transition.Model 非空等框架契约。

业务失败存为可展示的数据；异常对象、堆栈和运行任务由诊断与执行层持有。控件树、磁盘文件和远端服务分别拥有提交边界，恢复记录明确最后成功到达的位置。

## 2. 可配置预算

| 参数 | 初始值 | 作用 |
|---|---|---|
| 单次 Store Drain | 最多 32 条或约 2 ms，先到为准 | 在消息之间归还 UI 执行权 |
| 单次列表 Apply | 最多 32 个操作或约 2 ms | 分摊原生集合通知与布局触发 |
| 同一 TopLevel 的后台 UI 工作 | 每个调度窗口约 4 ms | 多 Store 和恢复工作共享额度 |
| 普通消息容量 | 每 Store 128 条 | 限定积压内存与等待时间 |
| Effect 活动物理任务 | 每 Store 4 个、每应用 12 个 | 包括已请求取消但实际未退出的任务 |
| 待启动 Effect | 每 Store 16 个 | 限定排队工作；Latest 按 key 合并 |
| 自动局部恢复 | 每个失败代次最多 1 次 | 恢复再次失败后显示局部故障状态 |
| 只读请求重试 | 最多 3 次尝试，包含首次 | 限制重试放大 |
| 示例只读请求超时 | 单次尝试 2 秒、整个操作 6 秒 | 将等待转为明确超时结果 |
| 诊断缓冲 | 每应用 128 条详细故障，另存聚合计数 | 故障密集时保持有界开销 |
| 检查点合并 | 空闲 300 ms，连续编辑最多间隔 2 秒 | 减少磁盘工作，同时持续保存草稿 |

时间预算在一次 Update、一个 Selector 或一个控件操作之间检查，不能中断已经开始的同步调用。单次计算自身超出预算时记录慢调用，并把相应解析、排序、图像处理或差异计划迁到后台。

调度窗口指一次共享工作回调，并非每帧的硬上限。平台可能在一帧内执行多个回调，因此同时记录每帧累计占用；高刷新率设备可缩短默认时间片。交互流畅度通过实际输入延迟与帧耗时确认。

60 Hz 的帧间隔约为 16.7 ms，120 Hz 约为 8.3 ms；上述预算只是应用可控工作的一部分，仍需给平台输入、布局、绘制及系统调度留出时间。实际输入延迟、长帧比例和分配情况以设备测量为依据。

## 3. 有界消息接纳与输入合并

### 3.1 接纳结果

```csharp
public enum DispatchResult
{
    Accepted,
    Coalesced,
    Overloaded,
    Closed,
    DispatcherUnavailable
}
```

Store 提供 `TryDispatch(msg)` 和 `TryDispatchLatest(key, msg)`。Accepted 表示进入内存队列；Coalesced 表示替换了允许合并的待处理值。业务成功仍由 Model 或明确的结果消息表示。

保存、确认、删除等命令使用 TryDispatch。容量满时返回 Overloaded，调用方保留输入并显示可恢复的繁忙状态。命令的接纳结果直接反馈给对应控件或操作状态。

文本草稿、拖动预览等绝对值使用 TryDispatchLatest。队尾为同一 key 的可合并消息时替换载荷；普通命令、终态消息和其他 key 都构成顺序边界。例如“编辑 A → 保存 → 编辑 B”始终让保存看到 A。

增量加一、追加条目、付款等消息按逐条命令处理。后台结果也不会被编辑消息覆盖。

### 3.2 满队列下的本地最新值

每个活动输入绑定可以持有一个尚未接纳的最新值。队列恢复容量时尝试一次；容量通知由满到可用的变化驱动，避免循环 Post。保存前先 Flush 输入，再提交保存命令，保持队列顺序。

下面的辅助类位于应用或绑定层。Store 的容量订阅在执行上下文中调用；onAdmissionChanged 更新局部接纳状态，繁忙时保持原始草稿，接纳恢复时清除繁忙显示。

```csharp
public sealed class BufferedLatest<TModel, TMsg> : IDisposable
    where TModel : class
{
    private readonly Store<TModel, TMsg> _store;
    private readonly string _key;
    private readonly Action<DispatchResult> _onAdmissionChanged;
    private readonly IDisposable _capacity;
    private TMsg _pending = default!;
    private bool _hasPending;
    private bool _disposed;
    private DispatchResult? _lastResult;

    public BufferedLatest(Store<TModel, TMsg> store, string key,
        Action<DispatchResult> onAdmissionChanged)
    {
        _store = store;
        _key = key;
        _onAdmissionChanged = onAdmissionChanged;
        _capacity = store.SubscribeCapacityAvailable(() => { Flush(); });
    }

    public bool HasPending => _hasPending;

    public void Set(TMsg message)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _pending = message;
        _hasPending = true;
        Flush();
    }

    public bool Flush()
    {
        if (_disposed)
            return false;
        if (!_hasPending)
            return true;

        var result = _store.TryDispatchLatest(_key, _pending);
        if (result is DispatchResult.Accepted or DispatchResult.Coalesced)
        {
            _pending = default!;
            _hasPending = false;
        }

        if (_lastResult != result)
        {
            _lastResult = result;
            _onAdmissionChanged(result);
        }
        return !_hasPending;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _capacity.Dispose();
        _pending = default!;
        _hasPending = false;
    }
}
```

所有调用发生在 UI 执行上下文。绑定销毁前由页面决定提交或保存本地草稿；主动重建先保留仍未接纳的输入。Closed 或 DispatcherUnavailable 使该视图进入停止或故障呈现，防止继续接受无法提交的操作。

## 4. Effect 的终态、取消与并发

### 4.1 一次性操作接口

一次性 Effect 返回一个终态业务消息；执行器持有终态位置并负责入队。持续事件使用有界的普通消息入口，归属独立的可释放订阅。

```csharp
public enum EffectMode { Parallel, Latest, Serial }
public enum FailureKind
{
    Validation, Transient, Timeout, Conflict, PermissionDenied,
    InvalidData, Overloaded, Unexpected
}
public enum CancellationReason { User, Replaced, Background, Stopped }

public sealed record OperationFailure(
    FailureKind Kind, string Code, string UserMessage);

public sealed record OperationCancellation(CancellationReason Reason);

public delegate Task<TMsg> Effect<TMsg>(CancellationToken cancellationToken);

public sealed record EffectRequest<TMsg>(
    string Key,
    Effect<TMsg> Run,
    Func<OperationFailure, TMsg> Failed,
    Func<OperationCancellation, TMsg> Cancelled,
    EffectMode Mode = EffectMode.Parallel,
    TimeSpan? Timeout = null);
```

Transition 的 Effect 字段使用 `EffectRequest<TMsg>?`。Failed 与 Cancelled 是短时纯映射；运行时异常原件单独进入诊断通道。

### 4.2 接纳和结果位置

执行器在提交 Model 前为 Effect 取得活动或待启动名额，并预留一个终态位置。普通消息容量满时，已接纳操作仍可写入其预留位置。默认每 Store 最多 20 个已接纳操作，终态保留位置计入独立有界池；终态节点与普通消息按统一入队序号消费，Stop 等生命周期控制通过单独的停止标记生效。

每个操作通过一次性状态转换完成 Success、Failure 或 Cancelled。超时、取消和真实完成同时发生时，仅第一个成功取得终态权的分支发布；其他分支负责观察和清理。终态位置消费或确认作废后归还。

Latest 的待启动操作被新版本替换时，旧版本在运行时结束为 Replaced，名额可转交最新版本；由于业务状态已指向新请求，旧终态在代次检查后作废。Store 停止时同样释放未使用终态位置，已启动的物理任务仍由应用级执行器计数。

Effect 接纳失败时，本条 Transition 保留旧 Model，通过运行状态和操作回执报告 Overloaded；UI 保留草稿及重试入口。页面不会先进入 IsLoading，再因结果入口不足而长期悬挂。

### 4.3 Latest、Serial 与超时

| 模式 | 行为 |
|---|---|
| Latest | 相同 Store 与 key 的旧读取请求取消；待启动位置保留最新输入 |
| Serial | 同 key 写操作按接纳顺序启动；每次写入使用自己的操作 ID |
| Parallel | 在 Store 和应用共同的活动任务额度内启动 |

取消请求通过 CancelAsync 执行并观察其完成，避免用户取消按钮同步运行第三方取消回调。任务在实际退出前继续占用活动额度，包含超时后尚未退出的任务。

操作到达超时可以先发布 Timeout，让 UI 结束等待；物理任务仍被应用级执行器观察。旧页面重新打开时，未退出任务继续计入同一应用额度。新任务超过额度进入有界等待或接纳失败，保持任务数量受控。

清理观察器仅保留任务、操作标识与必要诊断信息；业务终态完成后释放对页面、失败映射和大块输入的引用。无法合作退出的外部调用由服务重建、平台中止能力或应用重启处理，运行时保持局部故障呈现。

## 5. 错误分类与有预算的重试

| 故障 | 自动处理 |
|---|---|
| 校验错误、权限拒绝、非法数据 | 直接呈现可操作的业务失败 |
| 临时连接错误及明确的临时服务错误 | 可重试的读取按策略重试 |
| 超时 | 返回独立超时状态；安全读取可在预算内再次尝试 |
| 乐观并发冲突 | 获取新版本并进入业务合并或确认流程 |
| 用户取消、被新请求替换、页面停止 | 保持各自取消原因，旧操作终态按 ID 过滤 |
| 未分类程序异常 | 隔离所属操作或界面边界，保留原异常用于诊断 |

重试仅由一个层负责，避免 HTTP 管道与 Effect 同时叠加次数。服务端 Retry-After 优先，等待超过剩余操作预算时结束本次操作。写请求采用服务认可的幂等键后才进入自动重试；否则先查询操作结果。

以下读取辅助代码重试连接错误与指定状态码。429 等需要响应头的情况由传输适配返回带 Retry-After 的明确失败类型处理。

```csharp
using System.Net;
using System.Net.Http;

public static class ReadRetry
{
    public static async Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> read,
        CancellationToken cancellationToken)
    {
        const int maxAttempts = 3;
        for (int attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var timeout = CancellationTokenSource
                .CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                return await read(timeout.Token).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
                when (attempt < maxAttempts && IsTransient(ex))
            {
                // 同一次 Effect 内等待，下次尝试仍受总超时约束。
            }
            catch (OperationCanceledException ex)
                when (!cancellationToken.IsCancellationRequested &&
                      timeout.IsCancellationRequested)
            {
                if (attempt >= maxAttempts)
                    throw new TimeoutException("读取超过单次尝试预算。", ex);
            }

            cancellationToken.ThrowIfCancellationRequested();
            double upperMs = Math.Min(1200, 150 * Math.Pow(2, attempt - 1));
            TimeSpan delay = TimeSpan.FromMilliseconds(
                Random.Shared.NextDouble() * upperMs);
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
    }

    private static bool IsTransient(HttpRequestException error) =>
        error.StatusCode is null or HttpStatusCode.RequestTimeout
            or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.GatewayTimeout;
}
```

EffectRequest.Timeout 约束整个读取，例如 6 秒。每次尝试等待真实任务完成或合作取消后才进入下一次；拒绝取消的任务停留在应用活动额度内，由外层终态与超时机制处理。

程序异常的恢复以业务状态与确定性缺陷处理为主。原封不动重复执行失败 Update 可能重复同一错误；用户或有效数据变更触发新的明确操作。

## 6. 局部界面错误边界

### 6.1 状态机

```text
Healthy → RecoveryQueued → Rebuilding → Healthy
                               └──────→ Failed
Failed → 用户重试 / 所属数据版本变化 → RecoveryQueued
任何状态 → 页面关闭 → Closed
```

边界标识包含 PageId、区域名和 Generation。错误发生后保留最后可用内容，并显示局部状态；相关编辑动作暂停，导航与其他区域继续工作。修复成功后读取最新 Model，而非重复使用失败时的旧快照。

同一失败代次自动恢复一次。新恢复动作与失败回调分开排队，避免在集合通知栈内递归重建。恢复再次失败后进入 Failed，用户重试或明确的所属数据版本变更才启动新代次。

### 6.2 恢复范围

| 出错位置 | 恢复动作 |
|---|---|
| 单个 Selector 或转换函数 | 隔离该绑定，保留旧值；重建该绑定并应用最新输入 |
| 单个条目模板 | 以条目 ID 呈现错误占位，其他条目保持可用 |
| 列表 Plan 验证失败 | 保留旧投影并标记数据错误；修正数据后生成新计划 |
| 列表 Apply 部分失败 | 停止旧计划，构造并验证新通知集合，在局部边界替换，再恢复有效选中与锚点 |
| 页面 Build 失败 | 清理临时作用域，页面壳显示恢复入口与导航 |

生成新的绑定或内容前捕获最新业务版本。提交恢复结果时同时检查 PageId、Generation 和数据版本；已经离开或换代的页面只执行清理。

清理先撤销旧作用域的活动许可，使尚未物理解绑的回调立即失效；事件解绑、控件替换和后续清理按 UI 工作预算分批执行。同步 Dispose 的释放动作保持短时、无等待，I/O 清理由异步执行器观察。

## 7. 列表与恢复工作共享 UI 预算

相同 TopLevel 内，Store Drain、列表 Apply 和恢复提交使用同一可调度工作队列。可见区域优先，多个区域轮转；单个 Store 内已接纳的业务消息保持顺序。

默认使用 Avalonia 的后台优先级安排这些短时工作，让原生输入与渲染先获得机会。UI 工作调度器在一个窗口的共享预算用尽后返回 Dispatcher，后续调度继续轮转，预算计时采用单调时钟。

差异计算输入为两个不可变快照，计算较大计划时在后台执行，绝不在后台读取仍变化的 ObservableCollection。Plan 的键选择器、比较器为线程安全纯函数，循环定期观察取消令牌。

每个列表最多保留一个应用中的目标和一个最新待处理目标。新快照覆盖尚未开始的旧目标；已开始应用的目标分块完成后直接处理最新目标，避免为所有中间快照生成计划。

Apply 每次只执行预算内的原生集合操作。程序选中变化保护仅覆盖实际修改窗口；切片之间用户操作以业务 ID 提交，Update 验证该条目是否仍存在。列表投影落后于 Model 时显示局部同步状态。

大幅替换或恢复可准备新的局部投影再切换 ItemsSource，这类显式切换记录为数据集替换或故障恢复；普通字段修改继续保留已有控件和 ItemsSource。单次原生布局或控件操作仍可能超预算，数据分页和控件模板复杂度需同时约束。

## 8. 运行时自身的失败

### 8.1 Dispatcher 拒绝工作

IExecutionContext 改用 `TryPost(Action)` 返回是否接纳。提交异常由适配器转换为调度失败。Store 原子进入 Faulted，清空调度标记，后续入口返回 DispatcherUnavailable；事件与控件清理由仍有效的宿主生命周期处理。

线程安全的停止标记和任务取消可独立于 Dispatcher 触发。停止后不再访问控件；页面恢复需由新的有效宿主重新创建连接。

### 8.2 诊断回调与日志

错误通过有界诊断通道异步交给应用，UI 回调只登记故障标识和局部显示状态。相同边界、阶段和错误码在一个窗口内聚合计数，首次记录详细异常，其余记录发生次数。详细诊断缓冲满时保留聚合计数，业务消息与终态通道继续独立处理。

应用诊断回调抛出异常时，守护适配记录独立计数和一个有限的最后失败引用，停止向该回调连续发送，转入宿主默认诊断入口。默认入口也发生异常时保留内存状态供读取，避免递归调用报错逻辑。

同步磁盘日志、全 Model 序列化、消息全文和堆栈格式化放在诊断消费者。运行时使用单调序号与时间戳关联故障，UI 仅展示可理解的短消息。

### 8.3 Stop 与关闭

Stop 首先关闭入口并撤销活动许可，然后清空待执行工作、发起异步取消、释放订阅。它不在 UI 线程等待任务退出或磁盘刷新。

应用关闭观察可使用约 200 ms 的可配置宽限预算；到期后把剩余任务留给应用级观察器并记录未退出数量。旧 Store 的结果依据实例代次作废。原生进程崩溃、栈溢出等进程级故障由持久化恢复与外部诊断处理。

## 9. 移动检查点与重要操作

检查点协调器持有一个最新待保存快照、一个正在写入的快照和已保存版本。Offer 比较会话与单调版本号，保留最新值；后台单消费者完成序列化、文件写入和版本推进。

持续编辑时按 300 ms 空闲窗口合并，达到 2 秒最大间隔则保存当前最新版本。检查点工作量设置大小上限，超过上限时将大块业务数据交给数据存储，仅保存恢复所需引用。

存储保留两个交替槽位及各自的临时文件。写入下一槽位前完成序列化与有效性检查；写入、刷新并替换成功后推进已保存版本。启动时检查两个槽位的格式、会话、版本和完整性，选择最新的有效记录。磁盘满或写入失败保留上一份有效记录和最新内存草稿，局部展示保存状态。

两槽与单消费者防止旧写入覆盖新状态，并提供损坏回退。系统突然断电时的持久性仍由目标文件系统与刷新保证决定；需要事务语义的重要操作使用本地事务记录或服务端确认。

付款、上传确认等重要写入保存 OperationId 和业务幂等键。超时标记为结果待确认，恢复后先查询结果，确认未执行后才重新提交。检查点不把进行中的 Task 当作已完成业务。

## 10. 可验证的行为

| 注入条件 | 运行结果 | 流畅度观察 |
|---|---|---|
| 连续绝对值输入超过处理速度 | 最新草稿保留，命令顺序边界保持 | 输入响应、最大队列长度与合并次数 |
| 普通队列填满时请求完成 | 终态进入预留位置，加载状态可结束 | 终态等待与内存上限 |
| 读取超时并拒绝取消 | UI 呈现超时，物理任务继续计入全局额度 | 活动任务数受限，界面仍可操作 |
| 反复使同一绑定失败 | 自动恢复一次后局部 Failed | 错误通知与重建次数受限 |
| 列表大幅重排期间继续输入 | 后台准备、分块 Apply、待处理目标合并 | 长帧、输入到提交延迟、布局开销 |
| 日志消费者阻塞或抛出异常 | 诊断隔离，保留聚合计数 | UI 不同步等待诊断 I/O |
| Dispatcher 关闭时任务返回 | Store 进入关闭或故障状态，旧结果作废 | 无持续 Post 或异常循环 |
| 检查点乱序、磁盘满或槽位损坏 | 保留最新内存草稿，回退有效持久版本 | 保存工作不阻塞编辑 |
| 写入超时后应用重启 | 按 OperationId 查询结果再决定提交 | 既有页面可恢复并说明待确认状态 |

观测同时记录设备、刷新率、列表规模、任务并发、构建模式和注入条件。预算超限以单次不可中断工作、积压等待和原生布局分别归因，避免把所有问题归到 GC 或框架调度。
