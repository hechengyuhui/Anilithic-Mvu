# Avalonia MVU 独立扩展框架开发设计

文档版本：1.6  
更新日期：2026 年 12 月 7 日  
文档性质：架构、接口与运行行为设计；文中代码描述目标接口，不代表已有实现。

**技术基准：C# 15 / .NET 11、Avalonia 12.x、原版 Avalonia.Markup.Declarative 12.x。**

框架采用 Elm 风格状态转换，通过强类型绑定连接保留实例的原生控件。业务状态由消息与纯 Update 管理，控件生命周期、虚拟化、输入和动画由 Avalonia 处理。

[代码示例、性能与 AOT](Avalonia-MVU-代码示例与AOT.md)展开本文接口，包含搜索页面、异步结果、属性绑定、输入、列表差异计划、回收模板、资源释放和发布配置。

[移动端交互与界面设计](Avalonia-MVU-移动端交互与设计.md)定义 Android / iOS 的自适应布局、安全区域、软键盘、返回导航、触摸手势、前后台和恢复数据，并提供对应代码。

[容错与交互流畅度设计](Avalonia-MVU-容错与流畅度设计.md)定义有界消息接纳、Effect 终态、任务额度、局部恢复、重试预算、调度失败与持久化恢复的具体契约。

## 1. 架构与职责

运行链路如下：

```text
用户操作 / 外部结果
        ↓
       Msg → Store 消息队列 → 纯 Update → Transition
                ↑                          ├─ Model → 绑定 / 集合投影 → 原生控件
                └──── 结果 Msg ← Effect 执行┘
```

| 层 | 职责 | 实现方式 |
|---|---|---|
| 业务模型 | 数据、编辑草稿、查询条件、加载结果、业务选中项 | 不可变 record 与不可变集合 |
| 状态转换 | 根据当前状态和消息计算新状态及副作用 | 同步纯 Update，返回 Transition |
| 运行时 | 消息串行化、状态提交、通知、Effect 执行与停止 | Store、执行上下文、任务取消令牌 |
| 界面适配 | 属性更新、编辑消息、列表同步、资源释放 | 显式 AvaloniaProperty、普通委托、集合投影、BindingScope |
| 界面结构 | 布局、样式、模板、控件组合 | 原版 Markup.Declarative 与 Avalonia 代码 API |
| 原生交互 | 焦点、输入法、容器回收、滚动、动画帧 | Avalonia 控件、虚拟化面板、输入与动画系统 |
| 应用宿主 | 导航、页面缓存、平台服务和生命周期入口 | 显式页面工厂、Store 所有权、平台宿主 |

界面在首次创建或开发热重载时构建。普通状态变化通过属性绑定、集合通知和局部内容切换作用于已有控件。

## 2. 技术基准与依赖

| 项目 | 设计 |
|---|---|
| 语言 | C# 15 稳定语法；通过 closed 类型层次或 union 表达封闭消息集合 |
| 运行时 | .NET 11；运行时项目和桌面宿主使用 net11.0 |
| 移动宿主 | net11.0-android、net11.0-ios；平台入口位于宿主项目 |
| UI | Avalonia 12.x；复用原生属性、模板、虚拟化、输入和动画 |
| 界面编写 | 原版 Avalonia.Markup.Declarative 12.x；业务界面使用 C# |
| 状态与通知 | 普通不可变数据、泛型委托和可释放订阅 |
| 异步 | Task、CancellationToken；服务由应用通过构造参数或委托传入 |
| 开发检查 | 应用开发配置引用上游 AgentTools，提供截图、控件树和交互检查 |

运行时项目和桌面宿主的基础配置：

```xml
<PropertyGroup>
  <TargetFramework>net11.0</TargetFramework>
  <LangVersion>15.0</LangVersion>
  <Nullable>enable</Nullable>
</PropertyGroup>
```

具体 SDK 版本由仓库 global.json 固定，兼容表记录 .NET SDK、Avalonia、Markup.Declarative、平台工作负载与目标系统版本。版本变更以这些组合的编译、生成器运行及原生运行结果为依据。

现有接口核查依据为 **Avalonia.Markup.Declarative 12.2.0**，对应提交：

```text
cbcf70e37f231ceace71e715f983516d376f1bc0
```

该包声明的 Avalonia 最低依赖为 12.1.1。C# 15 / .NET 11 与该包的源生成器、Native AOT 和各平台运行组合目前属于待验证项。上游项目为社区维护，兼容性记录分别标注设计目标和实际验证结果。

## 3. 模块与接口

```text
src/
  AppMvu.Core/
    Store.cs
    Transition.cs
    Effect.cs
    EffectSupervisor.cs
    RuntimeFault.cs
    IExecutionContext.cs
  AppMvu.Avalonia/
    MvuView.cs
    BindingScope.cs
    BindingExtensions.cs
    ListBinding.cs
    DispatcherAdapter.cs
    UiWorkScheduler.cs
    ErrorBoundary.cs
samples/
  Shared/
  Desktop/
  Android/
  iOS/
tests/
  Core/
  Avalonia/
```

| 模块 | 主要接口及依赖 |
|---|---|
| AppMvu.Core | Store、Update、Transition、EffectRequest、任务额度与终态管理、执行上下文、故障数据；使用 .NET 类型 |
| AppMvu.Avalonia | MvuView、属性与编辑绑定、ListBinding、BindingScope、共享 UI 工作调度与局部错误边界；引用 Core、Avalonia 和 Markup.Declarative |
| 应用 | 定义 Model、Msg、Update、服务实现与页面；创建 Store 并明确其归属 |

```mermaid
flowchart TD
    APP[业务应用] --> AV[AppMvu.Avalonia]
    AV --> CORE[AppMvu.Core]
    AV --> AMD[原版 Markup.Declarative]
    AMD --> AVALONIA[Avalonia]
    APP -.开发配置.-> TOOLS[上游 AgentTools]
```

核心状态转换接口采用以下形状：

```csharp
public delegate Task<TMsg> Effect<TMsg>(
    CancellationToken cancellationToken);

public readonly record struct Transition<TModel, TMsg>(
    TModel Model,
    EffectRequest<TMsg>? Effect = null)
    where TModel : class;

public delegate Transition<TModel, TMsg> Update<TModel, TMsg>(
    TModel model,
    TMsg message)
    where TModel : class;
```

Store 持有当前 Model、Update、执行上下文、消息队列、状态订阅与运行任务。对外提供当前状态读取、TryDispatch、TryDispatchLatest、可释放的 Subscribe 和 Stop。EffectRequest 指定操作 key、运行委托、失败与取消消息映射、执行模式和超时，类型见容错设计。

当前状态通过 Model 属性读取；构造参数对应 initialModel、update、executionContext 与 onError，并接受应用共用的 EffectSupervisor 和预算配置。onError 由有界诊断消费者调用。MvuView 的派生页面通过 `Build(BindingScope)` 创建根 Control，框架管理该次构建对应的作用域。

TryDispatch 与 Stop 支持跨线程调用；Stop 先关闭入口，控件相关清理交给 UI 执行上下文。状态读取与订阅登记在 Store 执行上下文中进行。Avalonia 适配将该上下文连接到宿主所属 Dispatcher。

Subscribe 在该上下文内登记回调并推送当前 Model，返回可释放句柄。属性绑定据此完成初始同步，后续回调接收已提交的新状态。执行上下文的 TryPost 返回调度是否被接纳，并始终使用排队语义；生命周期停用通知使已排队工作也能被标记失效。

## 4. Model、Msg 与 Update

### 4.1 不可变业务数据

Model 默认使用 sealed record class。集合及嵌套成员遵循相同的不可变约定；`with` 复制外层字段，未变化的不可变分支共享引用。

Model 表达业务数据和状态，控件实例、运行任务和取消令牌由对应运行时对象持有。时间、随机值、平台结果等外部输入通过消息载荷或显式参数进入状态转换。

### 4.2 C# 15 消息与状态转换示例

```csharp
public sealed record Model(int Count, string Query);

public closed record class Msg
{
    public sealed record Increment : Msg;
    public sealed record QueryEdited(string Text) : Msg;
}

public static Transition<Model, Msg> Update(Model model, Msg msg)
{
    var next = msg switch
    {
        Msg.Increment => model with { Count = model.Count + 1 },
        Msg.QueryEdited(var text) when model.Query == text => model,
        Msg.QueryEdited(var text) => model with { Query = text }
    };

    return new(next);
}
```

每个功能模块拥有自己的状态、消息和 Update；父模块将子消息交给对应子 Update，并把子状态与 Effect 组合回父级 Transition。

消息分支按封闭类型逐项处理。新增消息时，由编译器的穷尽性诊断指出需要更新的转换函数。消息可使用 sealed record 派生类型，独立消息类型的组合也可以使用 union。

C# 15 默认 union 通过 `object?` 保存内容，值类型 case 存在装箱成本。消息表示采用明确的载荷类型；频繁重复的无载荷消息可以共享不可变实例，具体分配情况纳入性能观测。

### 4.3 状态归属

| 状态 | 持有者与更新方式 |
|---|---|
| 业务数据、查询条件、提交与加载状态 | Model；由 Msg 与 Update 更新 |
| 跨页面或条目回收保留的编辑草稿、业务选中 ID | Model 或应用拥有的持久状态；以稳定业务 ID 关联 |
| 焦点、光标、选区、输入法组合过程、指针捕获 | 原生控件；应用通过明确的交互命令请求调整 |
| 滚动偏移、可见容器、动画中间帧 | 原生控件和渲染系统；页面恢复信息由应用按需保存 |

## 5. Store 消息执行与 Effect

### 5.1 消息队列

TryDispatch 将消息加入有界线程安全队列，返回明确的接纳结果。队列排空任务具有单一执行标记，保证同一 Store 同时只有一个处理过程；回调中发送的消息继续入队。TryDispatchLatest 仅合并队尾连续同 key 的绝对值消息，普通命令构成顺序边界。

Drain 委托在 Store 创建时缓存。同一批消息合并为一次 Dispatcher 调度；默认每批最多 32 条或约 2 ms，先到为准。Store、列表和局部恢复共享 TopLevel 的后台 UI 工作预算。同步操作之间检查预算，长时间的单次业务计算通过后台准备数据处理。

单条消息的处理顺序：

1. 读取当前 Model，调用同步纯 Update。
2. 获得 Transition，校验状态与 Effect 接纳条件，为操作预留终态位置，再提交新 Model。
3. 当新旧 Model 的引用不同时通知订阅者。
4. 将本条 EffectRequest 交给执行器，按任务额度立即启动或进入有界等待。
5. 继续处理后续消息；执行器将成功、失败或取消映射为唯一终态消息，通过预留位置入队。

返回原 Model 表示业务状态未变化，本条 Effect 仍照常执行。状态变化判断使用引用身份，绑定层再对选中值进行比较。

调用订阅者后以及启动 Effect 前检查 Store 的活动状态。订阅者关闭页面并调用 Stop 时，本条消息的剩余通知和待启动 Effect 随之结束。Effect 委托的同步异常和任务异常统一映射与报告；结果映射自身失败则进入运行时错误边界。

初始 Model 由 Store 构造参数提供。应用在页面绑定完成后发送初始化消息；初始化标记由页面拥有者维护，页面再次显示或热重载时复用现有状态。

### 5.2 异步与取消

Effect 是等待运行并返回终态消息的委托，闭包捕获本次操作所需的不可变输入和应用传入的服务。网络、文件和平台调用在 Effect 执行期间发生；失败和取消由 EffectRequest 中的短时映射生成消息。

每个 Store 持有生命周期取消源，应用共用 EffectSupervisor 管理总任务额度。每个操作按 key 与操作 ID 管理子取消源，完成后释放。Latest 合并可替换读取，Serial 保持同 key 写入顺序；请求 ID 同时写入 Model 和结果消息，Update 只接纳当前请求对应的结果。

计时器和系统事件以订阅句柄连接 Dispatch，句柄由 Store 拥有者或视图 BindingScope 管理。业务条件变化时由拥有者建立、替换或释放订阅。

Effect 默认从执行上下文启动，启动委托本身保持短时。CPU 密集工作通过显式后台任务运行，平台 UI 调用通过宿主 Dispatcher 执行；最终结果交由执行器统一派发。每 Store 默认 4 个活动任务、16 个等待任务，应用默认共 12 个活动任务，取消但未退出的任务继续计数。

[搜索示例](Avalonia-MVU-代码示例与AOT.md#1-搜索页面的-modelmsg-与-update)展示服务捕获、请求 ID、过期结果丢弃和网络失败消息。任务集合在完成时移除记录，同步完成任务直接观察结果，异步任务由观察器等待并清理。

### 5.3 停止与错误

Stop 原子关闭消息入口并撤销活动许可，后续消息返回 Closed。队列清理与控件解绑交给相应执行上下文，CancelAsync 发起合作取消；UI 线程继续响应，实际任务退出由应用级观察器处理。

| 错误位置 | 处理语义 |
|---|---|
| Update 抛出异常 | 保留旧状态，本条转换终止，错误回调记录消息与异常 |
| 某个绑定或订阅回调抛出异常 | 保留已提交状态，隔离所属局部边界；继续其他订阅与可运行 Effect |
| 预期的业务请求失败 | 执行器调用 Failed 映射并发布终态，由 Update 形成错误状态 |
| 超时或合作取消 | 区分 Timeout 与取消原因，发布一次终态；物理任务继续被观察直到退出 |
| 结果映射、调度或诊断入口失败 | 按所属运行边界进入故障状态，保留最后状态与可读取诊断 |

普通队列满时仍为已接纳 Effect 保留终态位置。接纳、过载、重试、关闭宽限与调度失效的完整规则见[容错与流畅度设计](Avalonia-MVU-容错与流畅度设计.md)。

## 6. 属性绑定与编辑输入

### 6.1 属性投影

属性绑定以普通委托选取 Model 的值，通过明确的 AvaloniaProperty 或 CLR setter 写入控件：

```text
Model → Func<Model, TValue> → 值比较 → 控件属性
```

目标调用形式：

```csharp
new TextBlock()
    .BindMvu(TextBlock.TextProperty, store,
        static model => model.Count,
        static count => count.ToString(), bindings);

new TextBox()
    .BindEditMvu(TextBox.TextProperty, store,
        model => model.Query,
        text => new Msg.QueryEdited(text ?? ""), bindings);
```

绑定登记、初值读取和首次属性写入在同一执行上下文中串行完成。每个绑定保存最近选中值，默认使用 `EqualityComparer<TValue>.Default` 比较，也允许调用方提供专用比较器。值发生变化时写入控件。

每次状态通知会执行对应 Selector；集合比较采用所选比较器的语义。投影复杂时通过功能模块拆分、稳定引用和缓存派生结果控制计算成本。

BindMvu 的投影重载将业务值选择与属性值转换分开：先比较业务值，再格式化或转换，仅在需要时发布属性值。属性通知通过泛型 IObservable 和 Avalonia 原生 Bind 连接，返回的解绑句柄交给 BindingScope。具体代码见[投影绑定示例](Avalonia-MVU-代码示例与AOT.md#3-先比较业务值再格式化和写入属性)。

每个绑定产生可释放句柄，由 BindingScope 登记。释放时撤销该句柄建立的属性连接、状态订阅和事件处理器。属性访问路径由类型和委托确定，上游常量属性、布局和样式接口按原有语义使用。

### 6.2 编辑绑定

编辑绑定由状态投影、原生输入监听和程序写回标记组成：

1. 控件报告用户编辑后的文本，适配层比较当前业务值并构造编辑消息。
2. Update 保存业务草稿，新的状态通过属性投影回到控件。
3. 写回前比较控件实际值；值相同时保持当前文本、光标和选区。
4. 程序写回期间设置重入标记，其引起的属性通知与用户输入分别处理。

异步排队的编辑通过字段版本识别回执：控件记录最新已发送版本，早于该版本的状态回流保持当前编辑显示，最新版本提交后再对齐 Model。字段版本在 UI 执行上下文内分配，多编辑器共享同一字段的分配器；程序重置也推进版本。

满队列时每个活动编辑绑定保留一个未接纳的最新值，容量恢复后重新提交；保存前先 Flush 编辑消息，再接纳保存命令。合并保持命令顺序边界，过载状态由对应输入或操作区域展示。

文本输入依赖原生文本控件及输入法支持。组合输入期间保留原生中间状态；格式化、数字转换和规范化在应用指定的提交点执行，例如输入法提交完成后的确认操作或失焦。

业务主动重置输入时发送明确消息，绑定应用新值；需要恢复光标或选区时由该操作携带恢复意图。普通业务草稿更新保持控件现有编辑状态。

### 6.3 属性与动画协作

每个属性连接明确业务基值和动画值的来源。单向绑定设置目标属性的基值，原生 Transition 或动画系统生成中间值；双向输入监听连接实际可编辑属性。动画帧产生的属性变化由动画系统处理。

## 7. 视图与资源生命周期

MvuView 继承上游非泛型 ViewBase，采用显式 Lazy 初始化。页面工厂先准备 Store、服务和参数，再构建视图。

BindingScope 持有属性绑定、输入事件、条目上下文订阅和视图拥有的异步资源。它按登记的释放动作清理资源，Dispose 具有幂等性。页面 Store 与每棵视图树分别拥有生命周期。

视图资源分为存在期资源和附着期资源：属性绑定、DataContext 监听随视图存在；依赖可视树的监听或任务在 Attach 时登记到子作用域，Detach 时释放该子作用域。再次 Attach 创建新的附着期作用域，并同步当前业务状态。

BindingScope 按逆序释放资源，释放异常聚合后报告，保持后续资源清理。代码见[作用域与原生输入](Avalonia-MVU-代码示例与AOT.md#4-编辑输入与资源释放)。

错误边界恢复或大量资源关闭时，先撤销旧回调的活动许可，再分批完成 UI 解绑。同步释放动作保持短时，异步资源由执行器观察，错误报告进入有界诊断队列。

| 场景 | 运行行为 |
|---|---|
| 首次构建 | 建立临时 BindingScope，创建控件并连接当前状态，成功后转为活动作用域 |
| 构建失败 | 释放临时作用域，报告错误，保留已有 Store |
| 普通状态变化 | 更新属性或集合投影，保留未切换内容的控件实例 |
| 暂时 Detach | 保留页面 Store；按该监听声明的活动范围暂停视图活动资源 |
| 再次 Attach | 恢复活动资源并同步当前 Model；复用页面初始化状态 |
| 热重载 | OnBeforeReload 释放旧视图作用域，上游 Reload 重建视图并连接原 Store |
| 永久关闭 | 释放视图作用域；创建 Store 的拥有者调用 Stop |
| 条目回收 | 解除旧条目订阅和引用，连接新的 DataContext |

应用导航通过页面实例或显式工厂组织。缓存页面持有自己的 Store；子视图通过构造参数借用 Store 和 Dispatch，关闭权保留在创建者。

可重建样式随新根控件创建，宿主级样式由宿主作用域登记和移除。模板应用、布局、焦点以及容器生成遵循 Avalonia 生命周期。

## 8. 列表同步、虚拟化与回收

### 8.1 集合投影对象

AppMvu.Avalonia 的 ListBinding 连接不可变条目快照与原生列表。它持有稳定的 `ObservableCollection<TItem>`，创建时将集合设置为控件 ItemsSource；后续快照通过该集合的通知传播。

绑定参数包含 Store、条目 Selector、快照比较器、稳定 Key Selector、条目比较器和 BindingScope。默认按条目值比较；Key 的比较器在整个绑定生命周期保持一致。

快照比较与条目比较分别执行。引用型不可变集合通过引用身份识别未变化快照；ImmutableArray 等值类型由对应强类型比较器判断是否共享同一底层存储。快照相同则直接结束本次集合投影。

业务 Model 保存不可变快照，集合投影保存界面侧的通知集合。用户操作通过消息返回 Model；集合投影的内容由快照同步过程写入。

### 8.2 按稳定键同步

每次收到新快照时，ListBinding 按以下步骤同步：

1. 读取快照并检查键唯一性；重复键作为绑定错误报告，本次同步保持旧投影。
2. 在工作列表中计算操作序列，从末尾向前删除新快照中已不存在的键。
3. 按新快照的顺序逐项处理：当前位置键相同则保留；键位于后方则移动；新键则插入。
4. 对保留键比较条目内容，内容变化时记录 Replace。
5. 在 UI 执行上下文中按计算顺序调用通知集合的 Remove、Move、Insert 和索引替换。
6. 同步结束后恢复业务选中项，并将更新后的键索引保存为当前投影索引。

操作计算使用快照、键集合和工作列表，验证与计算完成后进入集合写入。原生集合通知逐项发生；同步期间的选中变化由适配层的程序更新标记识别，避免把中间选中状态回传为用户操作。

该算法直接表达删除、移动、插入和替换。快照存储相同则跳过计算；键序列相同时走 O(n) 快路径，生成必要的 Replace；结构变化使用工作列表，查找及移动存在最坏 O(n²) 成本。当前投影键唯一的条件下，相同键序列继承该唯一性；其他快照在操作计划生成前完成重复键校验。

Plan 返回值类型操作列表，Apply 在 UI 上依次应用。若原生集合监听器在 Apply 中抛出异常，投影可能已部分更新，此时报告错误并标记失效，通过重新绑定或重建视图恢复到当前 Model。实现见[列表差异计划与通知](Avalonia-MVU-代码示例与AOT.md#5-列表差异计划与原生集合通知)。

较大 Plan 使用缓存的已显示不可变快照在后台计算；Apply 按共享 UI 预算切片。每个列表保留一个应用中的目标及一个最新待处理目标，后续快照合并到最新目标。恢复以局部列表边界为单位，每个失败代次自动尝试一次，再次失败显示明确的局部恢复入口。

### 8.3 原生容器与业务状态

模板采用支持回收的原生数据模板，例如 `FuncDataTemplate<TItem>` 的回收配置。容器是否保持、何时释放或复用于另一条目，由列表控件和虚拟化面板决定。

条目控件在 DataContext 改变时释放旧条目作用域，登记当前条目状态。事件处理器从当前 DataContext 读取业务 ID；共享页面 Store 由页面拥有者维护。

[回收模板示例](Avalonia-MVU-代码示例与AOT.md#6-可回收条目模板)使用 FuncDataTemplate 的 supportsRecycling 配置，条目内事件读取当前上下文，外部订阅由条目作用域释放。

编辑草稿和业务选中项按稳定 ID 保存在 Model。容器重新出现时从对应条目状态恢复显示。列表同步后按选中 ID 找到当前投影项；条目已删除时由业务 Update 决定新的选中状态。

滚动由原生 ScrollViewer 管理。页面缓存可以保留原控件及其偏移；需要重建后恢复时，应用记录滚动偏移或控件支持的锚点信息，在布局就绪后通过公开 API 恢复。

### 8.4 虚拟化条件

列表采用支持目标行为的原生控件、虚拟化面板和有限视口。模板、滚动宿主和布局约束共同决定容器实现范围；观测记录实际条目数、可见范围和已实现容器数量。

局部数据变化以集合通知更新原生列表。整体数据集切换仍复用投影集合，按新的业务键序列同步；业务选中与滚动恢复按对应页面规则处理。

## 9. 动画、手势与平台交互

### 9.1 动画

属性目标变化使用 Avalonia Transitions；关键帧使用 Animation；合成动画使用 Composition。动画目标控件在状态更新期间保持身份，中间帧由 Avalonia 推进。

应用需要观察完成或取消时，将动画关联操作 ID，完成回调派发对应 Msg。视图作用域登记显式动画的取消与解绑动作；页面隐藏、重新显示、回收或永久关闭分别执行所属操作的生命周期规则。

### 9.2 连续手势

指针捕获、拖动反馈和手势识别使用原生事件与 GestureRecognizer。局部视觉反馈直接由控件处理；影响业务的位移、选中或排序结果转换为消息。

业务需要持续进度时，按交互节奏合并并发送进度消息，结束时提交最终值。业务取消和原生捕获丢失都转换为明确的终止行为。

### 9.3 平台宿主

共享视图以 Control 为根，由桌面 Window 或移动宿主承载。宿主将前后台、返回和页面关闭事件映射到应用生命周期；应用据此管理 Store、页面缓存和视图活动资源。

权限、文件选择、剪贴板等操作由应用服务调用平台 API，并通过 Effect 形成结果消息。平台入口管理安全区域和系统键盘，控件继续使用原生输入与布局处理。

### 9.4 移动端交互与布局

移动宿主通过 ISingleViewApplicationLifetime 承载共享 Control。应用壳拥有主导航和平台状态，业务页面按导航条目持有 Store。布局宽度变化、软键盘开合和旋转通过原生布局调整呈现，页面业务身份保持稳定。

| 交互与设计 | 连接方式 |
|---|---|
| 小屏、横屏、平板与分屏 | 根据可用逻辑宽度调整单列、双列和导航位置，保留选中 ID 与草稿 |
| 触控与字号 | 主要操作采用完整触摸命中区域，文字支持系统放大与换行，内容高度随排版调整 |
| 边到边显示与安全区域 | 壳层通过 IInsetsManager 接收边距变化；自动与手动 Padding 由一个策略统一计算 |
| 软键盘 | 使用 InputPaneAwareDecorator 和原生 InputPane 信息处理遮挡，表单滚动到当前字段 |
| 输入法 | 编辑版本区分回执，组合输入由原生文本控件维护，确认后执行提交与格式化 |
| 返回、浮层和页面栈 | 同步判断 BackRequested.Handled，带导航版本派发消息，完成后更新页面栈 |
| 交互式返回 | 原生转场持有进度，完成提交一次导航消息，取消恢复当前页面 |
| 滚动、滑动与拖动 | 原生控件确定手势拥有者，持续反馈局部处理，业务结果按 ID 提交 |
| 后台与恢复 | 暂停可见性资源，保留有效 Store；冷启动从版本化检查点创建新状态 |
| 权限、系统选择器与外部链接 | 操作 ID 关联结果，链接解析为静态已知路由，读取文件使用平台授权对象 |
| 可访问性 | 维护语义名称、焦点顺序、大字体和减少动态效果设置 |

安全区域、键盘和生命周期连接的公共 API 按 Avalonia 12.2.1 核查，所选实际包组合继续通过兼容性记录确认。具体实现与 Android / iOS 行为差异见[移动端设计文档](Avalonia-MVU-移动端交互与设计.md)。

## 10. 运行成本与可观测行为

状态转换、通知投影、集合同步和原生渲染分别观测：

| 路径 | 观测内容 | 设计措施 |
|---|---|---|
| 消息处理 | 队列等待、Update 耗时、消息分配 | 串行执行、明确载荷、共享无载荷消息 |
| Model 更新 | 新对象数量、集合复制 | 浅复制、不可变结构共享、批量 Builder |
| 属性投影 | Selector 次数、属性写入次数 | 缓存选中值、值比较、功能状态拆分 |
| 集合同步 | 差异数量、重排耗时、集合事件 | 稳定快照、同键序列快路径、按业务键同步、稳定 ItemsSource |
| 原生控件 | 布局耗时、容器数量、动画帧 | 原生虚拟化、局部更新、原生动画 |
| 资源 | 活动订阅、事件处理器、运行任务 | BindingScope、Store 所有权、完成与取消清理 |

记录性能结果时同时记录设备、构建配置、数据规模和消息负载。运行期间的错误通过 Store 错误回调交给应用日志；截图、控件树和交互检查由开发配置中的上游 AgentTools 提供。

错误回调由有界异步诊断消费者调用，重复故障按边界与错误码聚合；日志格式化和写盘与 UI 执行解耦。队列长度、终态等待、活动任务数、取消未退出数及局部恢复次数同时进入观测。

高频草稿可用不可变字典按业务 ID 存储，显示顺序单独保留；批量变更通过局部 Builder 一次性生成快照。数据分页或窗口化约束全量差异计算的规模，原生虚拟化约束控件数量，两者分别记录成本。实现示例见[性能处理约定](Avalonia-MVU-代码示例与AOT.md#8-性能处理约定)。

只读操作以明确的尝试次数、异步退避和总超时限制重试。重要写入持久保存操作 ID 与幂等键，超时后先确认结果。检查点用最新值合并、单写入者和两个交替槽位维护有效版本。具体接口与参数见[容错与流畅度设计](Avalonia-MVU-容错与流畅度设计.md)。

## 11. Native AOT 与裁剪设计

### 11.1 静态可达路径

控件通过显式 new 或工厂委托构造，属性通过明确 AvaloniaProperty 和泛型委托访问，服务通过构造参数或工厂装配。Model 和 Msg 的具体类型由代码引用，Update 使用模式匹配和普通调用。

源生成器在构建期间执行；生成的运行时代码需要满足相同的静态可达条件。第三方适配若使用 Type，成员保留要求通过 DynamicallyAccessedMembers 沿参数和返回值传递；注解说明需要保留什么成员，实际动态代码入口仍须改为编译期生成或静态实现。

### 11.2 库与应用配置

两个运行时库声明 IsAotCompatible，开启裁剪、AOT 和单文件分析。桌面宿主在 Release 配置中启用 PublishAot、PublishTrimmed 和 SelfContained，并输出完整的依赖诊断。关键 IL 分析诊断在构建中作为错误，发布诊断通过 ILLinkTreatWarningsAsErrors 处理。

JSON 使用应用定义的 DTO、JsonSerializerContext 和 JsonTypeInfo 重载；宿主关闭默认反射序列化入口，使遗漏在普通运行时也可被发现。HttpClient 由宿主复用，源生成元数据在应用范围复用。

移动宿主使用平台 SDK 支持的 Release/AOT 模式；桌面 Native AOT 设置位于桌面项目或按 TFM 限定的配置中。开发工具通过 Debug 条件包引用接入，发布依赖图与运行时代码一起检查。

完整配置、JSON 服务和 Type 适配代码见[代码示例的 AOT 部分](Avalonia-MVU-代码示例与AOT.md#9-native-aot-的静态调用路径)。

### 11.3 原生依赖与诊断

发布按目标系统和架构选择 RID，并配置对应编译工具链。字体、全球化数据、Skia 和平台原生库依据实际功能保留，中文输入和文本显示通过原生产物验证。原生调试符号作为配套产物保存。

兼容性问题按调用链定位：IL2026 对应裁剪不安全入口，IL3050 对应动态代码要求，IL2067、IL2070、IL2072、IL2075 和 IL2091 对应成员要求传递。修复记录包含具体入口、静态替代或保留成员，以及消费者发布结果。限制声明与兼容性修复分别记录，诊断保持可见。

## 12. 行为契约与兼容性

| 场景 | 必须满足的行为 |
|---|---|
| 连续消息与回调中再次 Dispatch | 按入队顺序处理，Update 串行执行 |
| 返回旧 Model 并携带 Effect | 状态订阅保持静默，Effect 正常执行 |
| 相同文本写回 | 现有光标、选区和输入法组合状态保持 |
| 无关 Model 更新 | 控件身份与 ItemsSource 身份保持 |
| 列表插入、移动、编辑与回收 | 条目操作始终对应当前业务 ID，草稿从 Model 恢复 |
| 页面重显与热重载 | 复用 Store，状态同步到新控件，资源登记数量正确 |
| Store 停止与迟到结果 | 后续消息无状态影响，任务被观察并清理 |
| 普通队列达到容量 | 命令明确返回过载，输入保留最新值，已接纳任务终态仍可入队 |
| 连续绑定失败 | 每代最多自动恢复一次，失败局限于所属区域 |
| 外部任务忽略取消 | 任务继续占用应用额度，UI 展示超时且保持可用 |
| Dispatcher 或错误回调失败 | 停止不可用入口，诊断隔离，避免异常或重试循环 |
| 检查点乱序、写入失败与损坏 | 有效版本可回退，最新内存草稿保持，保存状态可见 |
| 动画完成、取消与回收 | 生命周期动作完整，业务回调对应当前操作 ID |
| 移动端安全区域与软键盘 | 正文、当前字段和操作入口可达，最终边距避免重复叠加 |
| 预测性返回与边缘返回 | 完成时提交一次导航变化，取消保留页面、草稿和焦点 |
| 旋转、分屏与平板布局 | 页面 Store 身份保持，内容按可用空间重新布局 |
| 移动端后台与冷启动 | 可见性资源按生命周期处理，检查点按版本恢复，旧会话结果被识别 |
| TalkBack / VoiceOver | 控件语义、阅读顺序和弹层焦点与实际页面一致 |
| C# 15 消息扩展 | 编译器能指出未覆盖分支 |
| Native AOT 与移动发布 | 生成器、绑定和运行时在对应发布产物中行为一致 |

兼容表按目标平台记录编译、裁剪/AOT 分析、发布、启动和交互结果。桌面目标使用各自 Native AOT 产物，移动目标使用平台支持的 Release/AOT 模式和设备结果。

这些行为以包含输入、异步加载、列表编辑和页面切换的业务样例表达。状态规则由核心级行为检查覆盖，原生生命周期、中文输入、模板回收和动画由界面及设备场景覆盖。

## 13. 上游接入与参考

自有类型位于独立命名空间和程序集。上游通过正式包引用，扩展连接使用公开 API 和受保护的生命周期钩子；构造通过显式 new、工厂委托与参数传递完成。

业务动态属性使用自有强类型绑定，上游负责控件构建、布局、样式与开发热重载。兼容记录保存所用公共接口、版本组合及运行结果，便于依赖升级时复核。

- [上游项目与定位](https://github.com/AvaloniaCommunity/Avalonia.Markup.Declarative)
- [已核查版本的 ViewBase](https://github.com/AvaloniaCommunity/Avalonia.Markup.Declarative/blob/cbcf70e37f231ceace71e715f983516d376f1bc0/src/Avalonia.Markup.Declarative/ViewBase.cs)
- [上游绑定入口](https://github.com/AvaloniaCommunity/Avalonia.Markup.Declarative/blob/cbcf70e37f231ceace71e715f983516d376f1bc0/src/Avalonia.Markup.Declarative/ControlPropertyExtensions.cs)
- [上游 AgentTools](https://github.com/AvaloniaCommunity/Avalonia.Markup.Declarative/blob/cbcf70e37f231ceace71e715f983516d376f1bc0/docs/agent-tools.md)
- [Avalonia Native AOT](https://docs.avaloniaui.net/docs/deployment/native-aot)
- [C# 15：联合类型与封闭继承层次](https://learn.microsoft.com/dotnet/csharp/whats-new/csharp-15)
- [C# union 的表示与装箱规则](https://learn.microsoft.com/dotnet/csharp/language-reference/builtin-types/union)
- [C# record 与 with 的浅复制语义](https://learn.microsoft.com/dotnet/csharp/language-reference/builtin-types/record)
- [.NET Native AOT 与兼容性分析](https://learn.microsoft.com/dotnet/core/deploying/native-aot/)
- [裁剪警告处理](https://learn.microsoft.com/dotnet/core/deploying/trimming/fixing-warnings)
- [System.Text.Json 源生成](https://learn.microsoft.com/dotnet/standard/serialization/system-text-json/source-generation)
