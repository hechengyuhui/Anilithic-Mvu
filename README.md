# Anilithic.Mvu

Elm 风格 MVU（Model–View–Update）类库：不可变 Model、封闭 Msg、同步纯 Update、一次性 Effect，配合保留实例的原生控件。

技术基准：**C# 15 / .NET 11**，Avalonia 适配层使用 **Avalonia 12.2.0 + 原版 Avalonia.Markup.Declarative 12.2.0**。设计与行为契约见 [`agents/`](agents/README.md)。

## 包与项目布局

```text
src/
  Anilithic.Mvu/              与 UI 框架无关的运行时（无 Avalonia 依赖）
  Anilithic.Mvu.Avalonia/     Avalonia 适配层（Dispatcher、视图、属性/编辑绑定、列表同步）
tests/
  Anilithic.Mvu.Tests/                核心行为与压力测试（87 项）
  Anilithic.Mvu.Avalonia.Tests/       headless 界面与列表压力测试（39 项）
  Anilithic.Mvu.Perf/                 运行时微基准与 soak（含内存/GC/UI 片段）
samples/
  Anilithic.Mvu.Sample.Desktop/       桌面示例：搜索页（编辑、列表、Effect、错误状态）
  Anilithic.Mvu.ControlsDemo/         控件演示：五类交互 + Debug 专用 AgentTools（MCP）+ `--self-check`
scripts/
  mcp-probe.ps1                       最小 MCP 客户端（initialize / tools/list / tools/call）
  demo-agent-check.ps1                控件演示的 56 项交互回归
  aot-verify.ps1                      Native AOT 发布 + 34 项自检 + GUI 冒烟
  memory-soak.ps1                     soak + hold/GC + gcdump/完整 dump/counters 采样
  pack-nuget.ps1                      构建、打包并校验 NuGet 包
docs/
  architecture.md              分层、运行时状态机与适配器契约
  adding-a-ui-adapter.md       新增 WPF / WinUI / Uno 等适配库的步骤
  agent-tools.md               AgentTools 接入、MCP 客户端配置与演示验证
  aot-verification.md          Native AOT 发布配置、自检与实测结果
  packaging.md                 NuGet 版本策略、包内容与发布步骤
  stability-performance-review.md  文档契约核对、压力测试、性能基准与残余风险
  images/                      控件演示与 AOT 运行截图
```

核心库不引用任何 UI 包；每个 UI 框架对应一个独立的 `Anilithic.Mvu.<Framework>` 适配库，复用同一套 Core 基元。新增适配库的约定见 [docs/adding-a-ui-adapter.md](docs/adding-a-ui-adapter.md)。

## NuGet 包（预览）

当前版本 **12.2.0-preview.1**，与 **Avalonia 12.2.0** 对齐：

| 包 | 用途 |
|---|---|
| `Anilithic.Mvu` | 与 UI 框架无关的运行时 |
| `Anilithic.Mvu.Avalonia` | Avalonia 适配层，依赖上面的 Core 包 |

包已构建在 `artifacts/packages/`，尚未推送到 NuGet.org。发布后可直接安装：

```bash
dotnet add package Anilithic.Mvu --version 12.2.0-preview.1
dotnet add package Anilithic.Mvu.Avalonia --version 12.2.0-preview.1
```

本地验证时使用 `--source artifacts/packages --source https://api.nuget.org/v3/index.json`。

本地构建与校验：

```powershell
powershell -ExecutionPolicy Bypass -File scripts/pack-nuget.ps1
```

产物为 `artifacts/packages/` 下的 `.nupkg` 与 `.snupkg`。版本策略、包内容和发布步骤见
[docs/packaging.md](docs/packaging.md)。

## 快速开始

### 1. 定义 Model、Msg 与纯 Update

```csharp
public sealed record CounterModel(int Count = 0, string Text = "", long Revision = 0);

public abstract record CounterMsg
{
    public sealed record Increment : CounterMsg;
    public sealed record TextEdited(string Text, long Revision) : CounterMsg;
}

public static Transition<CounterModel, CounterMsg> Update(CounterModel model, CounterMsg msg) => msg switch
{
    CounterMsg.Increment => new(model with { Count = model.Count + 1 }),
    CounterMsg.TextEdited(var text, var revision) => new(
        revision <= model.Revision ? model : model with { Text = text, Revision = revision }),
    _ => throw new ArgumentOutOfRangeException(nameof(msg))
};
```

### 2. 创建 Store

```csharp
var executionContext = new DispatcherAdapter();          // Avalonia：UI 线程执行上下文
var store = new Store<CounterModel, CounterMsg>(
    initialModel: new CounterModel(),
    update: Update,
    executionContext: executionContext,
    onError: fault => logger.Log(fault),
    effectSupervisor: applicationEffects,                // 应用共用的任务额度
    options: new StoreOptions { Scheduler = scheduler }); // 与列表共享 UI 工作预算
```

`TryDispatch` / `TryDispatchLatest` 返回明确的接纳结果（`Accepted` / `Coalesced` / `Overloaded` / `Closed` / `DispatcherUnavailable`），消息由单一处理过程串行消费。

### 3. 视图与绑定

```csharp
public sealed class CounterView : MvuView<CounterModel, CounterMsg>
{
    public CounterView(Store<CounterModel, CounterMsg> store) : base(store) { }

    protected override Control Build(BindingScope bindings)
    {
        var label = new TextBlock();
        label.BindMvu(TextBlock.TextProperty, Store,
            static model => model.Count,
            static count => $"计数：{count}",
            bindings);

        var editor = new TextBox();
        var edit = bindings.Add(MvuEditBinding<TextBox, CounterModel, CounterMsg>.Attach(
            editor, TextBox.TextProperty, Store,
            new EditChannelOptions<CounterModel, CounterMsg>
            {
                ReadModelText = static model => model.Text,
                ReadModelRevision = static model => model.Revision,
                CreateEditMessage = static (text, revision) => new CounterMsg.TextEdited(text, revision),
                ReadControlText = static () => null,
                WriteControl = static _ => { },
                CoalesceKey = "text"                       // 队列满时保留最新草稿
            }));

        var button = new Button { Content = "加一" };
        button.Click += (_, _) => Store.TryDispatch(new CounterMsg.Increment());
        return new StackPanel { Children = { label, editor, button } };
    }
}
```

- `BindMvu` 先比较业务值，需要时才格式化并写入控件；无关状态更新不产生属性写入。
- `BindEditMvu` 由状态投影、原生输入监听与程序写回标记组成：写入前比较文本，用户输入与程序写回分开处理，旧版本回执不覆盖当前编辑。
- 所有绑定登记到 `BindingScope`，按逆序释放并聚合异常。

### 4. 列表按业务键同步

```csharp
var list = new ListBox { ItemTemplate = new FuncDataTemplate<Item>((item, _) => new TextBlock { Text = item.Title }, supportsRecycling: true) };
var projection = bindings.Add(new ListBinding<Item, Guid>(
    list,
    static item => item.Id,
    scheduler: scheduler,
    errorBoundary: listBoundary));

bindings.Add(Store.Subscribe(model =>
{
    projection.Offer(model.Items);                          // 不可变快照
    if (model.SelectedId is { } id) projection.Select(id);  // 按业务键恢复选中
    else projection.ClearSelection();
}));

projection.Selected += id => Store.TryDispatch(new SelectionChanged(id));
projection.Deselected += () => Store.TryDispatch(new SelectionChanged(null));
```

`ListBinding` 持有稳定的 `ObservableCollection<TItem>` 作为 ItemsSource；快照相同直接跳过，键顺序相同时走 O(n) 快路径，结构变化生成删除/移动/插入/替换操作并在 UI 预算内分片应用。

### 5. Effect、取消与错误边界

```csharp
var effect = new EffectRequest<SearchMsg>(
    Key: "search",
    Run: async ct => new SearchMsg.SearchSucceeded(requestId, await service.SearchAsync(query, ct)),
    Failed: failure => new SearchMsg.SearchFailed(requestId, failure.UserMessage),
    Cancelled: cancellation => new SearchMsg.SearchCancelled(requestId, cancellation.Reason),
    Mode: EffectMode.Latest,
    Timeout: TimeSpan.FromSeconds(6));

return new(model with { IsLoading = true, RequestId = requestId }, effect);
```

- 执行器在提交 Model 前完成接纳并预留终态位置；成功、失败、取消、超时只发布一次终态。
- `Latest` 取消同 key 的旧请求，`Serial` 保持同 key 写入顺序，`Parallel` 在 Store 与应用额度内启动。
- 超时先结束业务等待，物理任务继续被观察并占用应用额度。
- 局部失败交给 `ErrorBoundary`：同代次自动恢复一次，再次失败进入 `Failed`，由用户重试或数据版本变化开启新代次。

## 设计要点

| 关注点 | 实现 |
|---|---|
| 消息顺序 | 有界队列 + 单一处理标记；回调中发送的消息继续入队 |
| 过载 | 普通消息容量满返回 `Overloaded`；已接纳 Effect 的终态仍可入队 |
| 输入合并 | `TryDispatchLatest` 只替换队尾同 key 的绝对值消息，命令构成顺序边界 |
| 容量恢复 | `SubscribeCapacityAvailable` 驱动 `BufferedLatest` 重提本地最新值 |
| 诊断 | 有界异步故障通道；诊断回调抛异常后停止向它发送，保留最后故障与计数 |
| 调度失败 | Store 原子进入 `Faulted`，后续入口返回 `DispatcherUnavailable` |
| 停止 | 关闭入口、清空待执行工作、发起合作取消，不在 UI 线程等待任务退出 |
| UI 预算 | `UiWorkScheduler` 按宿主窗口共享时间片；Store Drain 可选的走同一预算 |
| AOT | 两个运行时库声明 `IsAotCompatible`；全部属性访问为显式 `AvaloniaProperty` 与泛型委托，无反射 |

## Agent 工具与控件演示

`Anilithic.Mvu.ControlsDemo` 用五个标签页覆盖按钮、勾选、滑块、版本化文本编辑、下拉、单选、按业务键同步的列表、Expander、Popup、指针拖拽、双击、滚轮、Latest Effect、超时、业务失败、局部错误边界与响应式布局。

Debug 构建通过 `Declarative.Avalonia.AgentTools` 在 `http://127.0.0.1:5599` 暴露进程内 MCP 检查器（截图、控件树、布局审计、真实输入驱动）；Release 构建不引用该包。

```powershell
# 终端 A：启动演示（建议配合 dotnet watch 使用热重载）
dotnet run --project samples/Anilithic.Mvu.ControlsDemo

# 终端 B：运行 56 项交互回归（需要应用处于刚启动状态）
powershell -ExecutionPolicy Bypass -File scripts/demo-agent-check.ps1
```

MCP 客户端、工具清单与已知限制见 [docs/agent-tools.md](docs/agent-tools.md)。演示截图：

| 基础交互 | 列表与选择 | 指针与手势 |
|---|---|---|
| ![基础交互](docs/images/01-basic.png) | ![列表与选择](docs/images/02-list.png) | ![指针与手势](docs/images/03-pointer.png) |

## Native AOT 验证

`Anilithic.Mvu.ControlsDemo` 的 Release 配置启用 `PublishAot` / `PublishTrimmed` / `SelfContained`。
Release 不引用 AgentTools，因此用进程内 `--self-check` 验证交互，再用普通启动验证真实窗口渲染：

```powershell
powershell -ExecutionPolicy Bypass -File scripts/aot-verify.ps1
```

实测（win-x64，2026-12-07）：发布 **0 警告**（无 IL2xxx/IL3xxx），自检 **34/34** 通过，
运行时报告 `Dynamic code supported: False`；原生可执行文件 19.65 MB，GUI 启动与截图正常。

![Native AOT 运行](docs/images/07-aot.png)

发布配置、检查项、产物规模与后续平台计划见 [docs/aot-verification.md](docs/aot-verification.md)。

## 稳定性与性能

按设计文档逐项核对并修复了 9 处稳定性风险与 12 处内存/GC/UI 线程问题，新增 10 项核心压力测试、
6 项界面压力测试、内存保留测试与 5 项列表差异优化测试：

- 8 线程并发投递 24,000 条消息无丢失；投递中 Stop 保持一致；
- 5,000 个同步 Effect、60 个超时操作后额度/预留/取消计数全部归零；
- 50,000 次故障洪水下诊断缓冲有界（投递 12,504 / 丢弃 37,496），Store 保持可用；
- 突发流量后队列容量 **262,144 → 64**、托管内存 **6.2 MB → 0.2 MB**；调度器 **1.2 MB → 0.2 MB**；
- 复用差异工作区后 1 万项 Plan **≈0 KB/次**；大计划后操作列表容量收缩到实际编辑数；
- 单项移动/轮换从 **9,999 个 Move 降为 1 个**（1 万项 0.3 ms），soak 吞吐约 **1.7k → 20k 迭代/s**；
- 持续 soak 活堆稳定在 **约 2 MB**（21k 与 48k 迭代相同），无 Effect/CTS/Timer/异步状态机累积；
- 逐条消息处理 **24 B/op**（仅一次 Model 复制），合并派发 **0.8 B/op**，状态通知与 UI 调度 **0 B/op**；
- UI 线程最长片段：Drain 32 条 **0.004 ms**、列表 Apply 32 操作 **0.654 ms**、64 订阅通知 **0.001 ms**；
- 列表最坏逆序计划 55–76 ms（文档已标注 O(n²)，建议分页/窗口化）。

完整核对表、压力测试条件、dump 归因与残余风险见
[稳定性与性能核对](docs/stability-performance-review.md)。

## 构建与测试

```powershell
dotnet build Anilithic.Mvu.slnx -c Release
dotnet test  tests/Anilithic.Mvu.Tests/Anilithic.Mvu.Tests.csproj
dotnet test  tests/Anilithic.Mvu.Avalonia.Tests/Anilithic.Mvu.Avalonia.Tests.csproj
dotnet run   --project tests/Anilithic.Mvu.Perf -c Release
dotnet run   --project tests/Anilithic.Mvu.Perf -c Release -- --soak 20
powershell -ExecutionPolicy Bypass -File scripts/memory-soak.ps1 -Seconds 20
dotnet run   --project samples/Anilithic.Mvu.Sample.Desktop
dotnet run   --project samples/Anilithic.Mvu.ControlsDemo
```

- 桌面示例：输入关键词后回车搜索；输入 `error` 可查看失败状态。
- 控件演示：切换五个标签页逐项验证交互；`重置演示` 按钮恢复初始状态；`--self-check` 运行 AOT 自检。
- 测试使用 xunit v3；界面测试通过 `Avalonia.Headless.XUnit` 在 headless 平台运行，串行执行以共享同一 UI 线程。
- `IsAotCompatible` 在构建时启用裁剪与 AOT 分析；本机 win-x64 的 Native AOT 发布、自检与 GUI 冒烟结果见
  [AOT 验证](docs/aot-verification.md)。

## 当前范围

已实现：核心运行时、Avalonia 桌面适配（Dispatcher、MvuView、属性/编辑绑定、列表同步、错误边界、UI 工作预算）、桌面示例、控件演示与 Debug 专用 AgentTools 集成、行为测试与交互回归脚本、win-x64 Native AOT 发布与自检。

尚未实现（设计文档中的后续项）：Android / iOS 宿主与平台交互、检查点持久化、重试辅助、其余 RID 的 Native AOT 发布验证。

## 文档

- [开发设计](agents/Avalonia-MVU-扩展框架开发文档.md)
- [容错与流畅度设计](agents/Avalonia-MVU-容错与流畅度设计.md)
- [代码示例与 AOT](agents/Avalonia-MVU-代码示例与AOT.md)
- [移动端交互与设计](agents/Avalonia-MVU-移动端交互与设计.md)
- [分层与运行时状态机](docs/architecture.md)
- [新增 UI 适配库](docs/adding-a-ui-adapter.md)
- [Agent 工具与控件演示](docs/agent-tools.md)
- [Native AOT 验证](docs/aot-verification.md)
- [稳定性与性能核对](docs/stability-performance-review.md)
