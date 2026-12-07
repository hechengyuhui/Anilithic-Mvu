# Avalonia 12：桌面、移动端、动画、Native AOT 与 Agent 编码选型

调研日期：2026 年 12 月 7 日，北京时间。

## 本轮确认的约束

1. 业务代码和业务界面完全不写 XAML，允许主题及依赖库内部使用 XAML。
2. 尽量减少反射，兼顾性能、可读性与维护。
3. 可以采用 F#。
4. 同时支持 Windows/macOS/Linux 桌面与 Android/iOS 移动端的开发。
5. 动画、手势、交互应能方便地用代码编写。
6. **桌面必须适配 Native AOT，移动端可以接受平台常规 AOT。**
7. 需要方便 Vibe Coding/Agent 编码与验证实际界面。
8. 评估自行维护一个轻量 MVU 层，重点参考用户指定的 [nscript-site/Avalonia.Markup.Declarative](https://github.com/nscript-site/Avalonia.Markup.Declarative)。该仓库已替代先前无法访问的知乎文章作为参考对象。

## 结论

**愿意维护一层基础设施的长期项目，建议优先验证“当前 Avalonia.Markup.Declarative 界面编写层 + 自有、范围有限的 C# MVU 状态层 + 开发专用 Agent 工具”。用户指定 fork 的 `MvuView` 可作为设计参考，但不宜原样照搬整个旧运行时。**

**希望主要依赖现成框架时，Fabulous 10 仍有跨桌面与移动端、F# DSL、动画与手势示例的优势，但本轮桌面 Native AOT 实验未通过，必须先解决该门槛。**

此前“MVUish 低反射优先”的结论仍适用于只比较核心状态更新机制的场景。纳入多端宿主、动画开发和 Agent 可观测性后，它更适合作为状态层参考或替代实现，不再天然是整套应用方案的第一名。

这里推荐的是待验证的架构方向，不是已经交付、完成多端运行验证的自研框架。

## 三个仓库/分支必须区分

| 对象 | 当前实际状态 | 与本需求的关系 |
|---|---|---|
| `AvaloniaCommunity/Avalonia.Markup.Declarative` | 上游社区仓库，当前包 12.2.0；12.x 已删除旧 MVU ComponentBase 运行时，使用 ViewBase、Avalonia 绑定及源生成 | 更适合作为现行界面编写层和开发工具基础 |
| `nscript-site/Avalonia.Markup.Declarative` 的 `master` | 默认分支仍为 11.x，项目版本 11.3.7-beta05 | 不能根据默认分支判断它的 Avalonia 12 实现 |
| 同一 fork 的 `nmarkup12` | 分支提交 `af0b6b04d33788e736cf816610644976555a8d86`，2026-04-12；对应项目版本 12.0.0.3、Avalonia 12.0.0 | 本轮重点核查的自维护参考；新增 MvuView，保留旧 ComponentBase 等机制 |

`nmarkup 12.0.0.3` 发布包记录的源提交为 `c99a65d71913bb291fe95a17f5f8c278a4b2b48a`；与分支头比较，仅项目/版本相关文件有变更，本文讨论的核心运行时相同。

上游和 fork 的 README 都明确说明项目由社区驱动、没有 Avalonia 团队的官方支持。不能因历史仓库位置或包中 Authors 字段为 Avalonia Team，就认定该 fork 获得官方维护承诺。

来源：[fork 的 12 分支](https://github.com/nscript-site/Avalonia.Markup.Declarative/tree/nmarkup12)、[fork 版本配置](https://github.com/nscript-site/Avalonia.Markup.Declarative/blob/af0b6b04d33788e736cf816610644976555a8d86/Directory.Build.props)、[nmarkup 包](https://www.nuget.org/packages/nmarkup/12.0.0.3)、[上游 12.x 重构说明](https://github.com/AvaloniaCommunity/Avalonia.Markup.Declarative/blob/cbcf70e37f231ceace71e715f983516d376f1bc0/docs/avalonia-12-release-notes.md)。

## 用户指定 fork 的价值与边界

### MvuView 路线有参考价值

新增 `MvuView` 继承 ViewBase，UpdateState 触发已登记的计算属性，后者直接执行 `Func<T>` 获取新值，再通过 AvaloniaProperty 或显式 setter 更新控件。

这条路径的优点是：

- 布局由 C# 显式创建控件，业务无 XAML。
- Lambda 是实际委托，不必解析表达式树并反射读取业务成员。
- 普通状态变化只刷新属性，不要求销毁重建整个真实控件树，有利于保留焦点、编辑状态和动画目标。
- 直接接触 Avalonia 控件，使用第三方控件、动画和手势 API 的阻力较小。

不过它当前主要是 **VU 刷新机制**：并不强制不可变 Model、消息类型、纯 Update 和受控副作用。若要获得传统 MVU 的可测试状态转移，需要另加状态层，而不是仅把一个类命名为 MvuView。

来源：[MvuView](https://github.com/nscript-site/Avalonia.Markup.Declarative/blob/af0b6b04d33788e736cf816610644976555a8d86/src/Avalonia.Markup.Declarative/MvuView.cs#L9)、[直接委托计算绑定](https://github.com/nscript-site/Avalonia.Markup.Declarative/blob/af0b6b04d33788e736cf816610644976555a8d86/src/Avalonia.Markup.Declarative/ViewPropertyComputedState.cs#L58)。

### 不应一并继承的维护负担

1. **旧 ComponentBase 仍会反射注入和扫描成员。** 它与新 MvuView 不是同一条初始化路径；如果仍使用旧模板，低反射收益不会自动出现。
2. **每次刷新会遍历本视图全部计算绑定。** 应按组件和选择器缩小更新范围，不能将其等同于自动精确依赖追踪。
3. **生命周期仍有明确欠账。** 仓库自己的 `expression-binding-report.md` 已列出 Bind/Subscribe 返回值未集中管理、强引用、DataContext 更换、OnError/OnCompleted 抛 NotImplementedException 等问题，部分在当前源码中仍可见。
4. **MvuView 自身的刷新并未提供完整的 UI Dispatcher 串行消息循环。** 静态版本号的 Interlocked 操作只解决版本增长，不能让控件访问自动线程安全；异步结果必须统一回到宿主控件所属 Dispatcher。
5. **热重载代码进入了当前 Native AOT 发布的可达路径。** 这已由本轮 IL2026 发布警告验证，需将相关代码和依赖从 Release 路径中真正切开。
6. **源码模板与 NuGet 消费者的生成器配置不同。** 模板显式 ProjectReference 源生成器；检查的 `nmarkup 12.0.0.3` 包没有 analyzers 目录，源码项目里打包生成器的项目片段也被注释。要自行发布，应明确消费者端的生成器与扩展方法交付契约。

来源：[旧 ComponentBase](https://github.com/nscript-site/Avalonia.Markup.Declarative/blob/af0b6b04d33788e736cf816610644976555a8d86/src/Avalonia.Markup.Declarative/ComponentBase.cs#L52)、[仓库自述的现有问题](https://github.com/nscript-site/Avalonia.Markup.Declarative/blob/af0b6b04d33788e736cf816610644976555a8d86/docs/expression-binding-report.md#issues-and-risks-current)、[项目打包配置](https://github.com/nscript-site/Avalonia.Markup.Declarative/blob/af0b6b04d33788e736cf816610644976555a8d86/src/Avalonia.Markup.Declarative/Avalonia.Markup.Declarative.csproj)。

## 本轮实际 Native AOT 验证

环境：Windows x64，.NET SDK 10.0.402，Native AOT 编译工具 10.0.13，机器已安装 Visual Studio C++ 工具链。实验只针对桌面，不包含移动设备。

| 验证对象 | 使用的版本与范围 | 实际结果 | 可以得出的结论 |
|---|---|---|---|
| fork 的 `src/Samples/MvuTemplate` | nmarkup12 分支头，Avalonia 12.0.0，net10.0，Release，win-x64 | **发布成功，生成原生程序；仍有 3 条 IL2026**，另有生成器 CS8785 警告 | Native AOT 有可行基础，但未达到干净适配 |
| Fabulous 的 `samples/avalonia/Mvu/CounterApp` | 10.0.6 对应源代码，Avalonia 12.1.2，FSharp.Core 10.0.100；限定桌面 TFM，Release，win-x64，PublishAot=true | 普通编译通过；**Native AOT 发布失败**，出现 FSharp.Core 的 IL3053、IL2104，以及若干生成 ToString 方法的 ILC 类型加载提示 | 当前样例与依赖组合不能直接当作已完成 Native AOT 适配 |

fork 的三条 IL2026 分别涉及：

- ComponentBase.InjectServices：反射注入。
- ComponentBase.SubscribeToNotifyPropertyChangedMembers：反射扫描成员。
- HotReloadManager.RegisterMethodWatchers：热重载反射路径。

该模板使用旧 ComponentBase、显式 DynamicDependency，以及 `TrimMode=copyused`，所以它发布成功并不能证明新 MvuView 路线、完整裁剪或任意业务界面都已验证。

两个样例没有相同的业务内容和依赖版本，因此本实验不用于性能、包体积或内存的横向排名。没有启动生成的程序验证交互，没有在 macOS/Linux 发布，没有在 Android/iOS 真机或模拟器运行，也没有验证最新 Avalonia 12.2.1。

Fabulous 第一次尝试因本机多包源与样例警告视为错误的设置而停在还原阶段；第二次仅为本次命令限定公开 NuGet 源，恢复成功并进入 Native AOT 编译，才出现上表的兼容性结果。未改全局包源，也没有关闭 AOT/裁剪警告来制造成功。

原始记录：

- [fork 发布日志](E:/杂项资料/mvu/调研验证/nmarkup-template-native-7535d4878ac8488a9070188413509f84.log)
- [fork 构建二进制日志](E:/杂项资料/mvu/调研验证/nmarkup-template-native-7535d4878ac8488a9070188413509f84.binlog)
- [Fabulous 发布日志](E:/杂项资料/mvu/调研验证/fabulous-native-publicfeed-d8d27e959ed14d7c95713943ca09abfe.log)
- [Fabulous 构建二进制日志](E:/杂项资料/mvu/调研验证/fabulous-native-publicfeed-d8d27e959ed14d7c95713943ca09abfe.binlog)

F# 并不因此被证明不能 Native AOT。它意味着当前固定依赖组合仍需兼容性工作，不能仅凭 F# 类型安全、低反射属性更新或框架运行于 Avalonia 就认为发布已通过。

## 桌面与移动端

**Fabulous 的现成证据最完整。** 统一仓库提供独立 Android/iOS 宿主和多端模板，共享 F# UI。Android 模板明确配置 RunAOTCompilation 和 AndroidEnableProfiledAot，这属于平台常规 AOT，并不等同于 PublishAot 的 Native AOT。它符合本轮用户允许移动端使用常规 AOT 的范围。

**自行维护 C# 薄层也可以复用 Avalonia 的三种宿主。** 核心应只依赖 Control 和宿主服务，不将 Window 固定为页面根节点。桌面由 Window 承载，移动端由 SingleView 等宿主承载；共享视图不依赖平台宿主类型。

状态层不会自动解决移动体验。仍需统一约定安全区域、软键盘和输入法、系统返回键、页面导航、权限、前后台生命周期、取消任务及恢复状态。桌面菜单、多窗口和移动触摸应允许采用不同的界面组合，共用业务状态与组件。

用户指定的 fork 本身主要提供通用控件编写层；本次没有找到它自己的 Android/iOS 示例或多端 CI，不应把 Avalonia 支持移动端直接等同于该 fork 已在移动端验证。

来源：[Fabulous Android 模板](https://github.com/fabulous-dev/Fabulous/blob/8187a66381ebb10c356c2fc056215febada56f0c/templates/avalonia/content/multi/NewApp.Android/NewApp.Android.fsproj)、[Fabulous iOS 模板](https://github.com/fabulous-dev/Fabulous/blob/8187a66381ebb10c356c2fc056215febada56f0c/templates/avalonia/content/multi/NewApp.iOS/NewApp.iOS.fsproj)、[Avalonia Android 发布](https://docs.avaloniaui.net/docs/deployment/android)、[Avalonia iOS 发布](https://docs.avaloniaui.net/docs/deployment/ios)。

## 动画与交互

这些方案最终使用 Avalonia 的动画和输入系统，能力上限很大程度由 Avalonia 决定；区别在于是否已有好用的封装，以及业务代码能否方便取得目标控件。

| 能力 | Fabulous | 声明式 C# + 自有薄层 |
|---|---|---|
| 属性过渡 | 已有 DoubleTransition、TransformOperationsTransition 等 F# 构建接口 | 可以直接创建 Avalonia Transition 并指定 AvaloniaProperty，适合补少量简洁辅助方法 |
| 关键帧动画 | 有 Animation、KeyFrame 等 DSL；部分 Gallery 页面仍从 XAML 加载动画样式 | 直接使用 Animation、KeyFrame、Setter，保持业务全代码 |
| Composition 动画 | 有组合动画和手势示例，复杂部分会直接操作控件/CompositionVisual | 直接使用 Avalonia Composition API，访问控件更直接，但需自行封装 |
| 点击、指针、拖动、缩放 | 有事件 DSL 和手势示例；未覆盖处需扩展或原生互操作 | 使用原生事件和 GestureRecognizer，能直接接入；负责取消、卸载与事件清理 |
| 移动交互体验 | 需要对系统返回、触摸取消、键盘等另做平台验证 | 同样需要宿主和设备验证，不由 MVU 状态层自动提供 |

建议采用“业务状态触发动画，动画引擎推进中间帧，完成后必要时发送消息”的结构。不要为每一帧动画都更新整个业务 Model 并重算所有绑定；指针拖动和滚动反馈也应按实际负载决定局部处理与状态提交频率。

业务状态刷新应保留控件实例，不用每次 UpdateState 就重新 Build 全部控件树。否则焦点、输入法组合文本、滚动位置和正在进行的动画都容易被打断。

来源：[Fabulous Transition API](https://github.com/fabulous-dev/Fabulous/blob/8187a66381ebb10c356c2fc056215febada56f0c/src/avalonia/Fabulous.Avalonia/Views/Styling/Transition.fs)、[Animation API](https://github.com/fabulous-dev/Fabulous/blob/8187a66381ebb10c356c2fc056215febada56f0c/src/avalonia/Fabulous.Avalonia/Views/Styling/Animation.fs)、[手势与 Composition 示例](https://github.com/fabulous-dev/Fabulous/blob/8187a66381ebb10c356c2fc056215febada56f0c/samples/avalonia/Gallery/Pages/GesturesPage.fs)。

## Agent 编码友好性

Agent 友好不只取决于语言语法，而在于能否可靠完成：阅读固定版本文档 → 生成代码 → 编译 → 运行 → 观察界面 → 操作控件 → 读取错误 → 修正。

### 当前上游 Markup.Declarative 有明确工具优势

上游提供独立的 `Declarative.Avalonia.AgentTools`，文档列出窗口/控件截图、控件树、布局检查、错误日志、属性来源、点击、输入、拖动和触摸合成等工具，可以支撑实际界面的反馈循环。

但它是**开发专用**能力。Release/Native AOT 应移除该包引用及调用；仅将调用包在 `#if DEBUG` 中，而仍把 Web/MCP 依赖传递进 Release，不是完整的依赖隔离。

这些工具不能直接视为已存在于用户指定 fork。旧 fork 的 ViewBase 和接口与当前上游不同，需要移植适配或使用当前上游作为基础；两者 NuGet 包 ID 不同，但实际程序集都名为 `Avalonia.Markup.Declarative.dll`，不应同时引入后期待自动拼接。

工具文档中的触摸合成也不等于已经覆盖 Android/iOS 真机的系统键盘、权限与返回导航。桌面调试和响应式尺寸验证可以很快，移动端仍需要平台自动化或设备验证。

来源：[上游 Agent 工具](https://github.com/AvaloniaCommunity/Avalonia.Markup.Declarative/blob/cbcf70e37f231ceace71e715f983516d376f1bc0/docs/agent-tools.md)、[Debug 条件依赖与架构说明](https://github.com/AvaloniaCommunity/Avalonia.Markup.Declarative/blob/cbcf70e37f231ceace71e715f983516d376f1bc0/docs/agent-tools.md#why-it-is-two-packages)。

### F# 与现成框架

Fabulous 的纯 Model/Msg/Update、明确的状态机和紧凑 DSL 对 Agent 有结构性帮助；统一仓库也提供模板、示例、AGENTS.md 以及 Headless 截图测试。代价是 F# 泛型与计算表达式的错误可能涉及更多框架类型，且旧 Fabulous 2/3 示例与 10.x 不应混用。

FuncUI 的文档已有 `llms.txt` 和文档查询 MCP。这是检索文档能力，不等同于运行中界面的截图与交互检查。它仍需结合所选诊断工具完成视觉验证。

自有 C# 薄层若要对 Agent 友好，应限制 API 种类，保留一个权威样例，明确禁止字符串反射绑定、旧 ComponentBase 和业务 XAML；把平台宿主、状态更新、视图绑定和动画函数组织成固定模式。采用 F# 域逻辑也可行，但初期不必为“可以用 F#”而引入两套界面 DSL。

来源：[FuncUI 文档索引](https://funcui.avaloniaui.net/llms.txt)、[Fabulous 仓库说明](https://github.com/fabulous-dev/Fabulous)、[Fabulous 贡献与验证约定](https://github.com/fabulous-dev/Fabulous/blob/8187a66381ebb10c356c2fc056215febada56f0c/AGENTS.md)。

## 建议的自维护范围

推荐先建立一个独立 MVU 包，尽量不修改上游界面层；只有确实需要改变生成器或基础初始化机制时才维护小范围 fork。

```mermaid
flowchart TB
    H[桌面与移动宿主] --> V[C# 声明式视图：控件只建立一次]
    V -->|Msg| S[串行 Store：Model + Update]
    S -->|新 Model| B[强类型 Selector 与属性绑定]
    B --> V
    S --> E[异步 Effect 与订阅生命周期]
    E -->|结果 Msg| S
    V --> A[Avalonia 动画与手势]
    D[开发专用 Agent 检查与操作] -.-> V
```

需要自行负责的部分应明确限定为：

1. `Store<Model, Msg>`：串行处理消息、不可变状态与纯 Update。
2. Effect/订阅：取消、异常返回消息、页面释放和前后台生命周期。
3. 强类型绑定：普通 Func 委托加明确 AvaloniaProperty；去重、反馈环路抑制与资源释放。
4. 子组件与集合：稳定键、增量更新、编辑/选中状态与虚拟化复用。
5. 少量动画、导航与平台服务适配。
6. 独立 Debug 诊断适配、固定模板和验证脚本。

应继续交给 Avalonia 的部分包括控件、布局、样式、渲染、Composition、输入系统与平台宿主基础，不重新实现一套通用控件包装层或渲染器。

不建议仅为模仿 React 而先实现全量虚拟树、自动属性发现、表达式字符串依赖推导或运行时动态构造。它们会显著扩大 Native AOT 和维护范围。若以后确实需要可变结构，先用 ContentControl、模板和稳定键局部组件解决，再依据实际场景决定是否需要完整协调器。

当前上游的源生成器主要面向 C#，包中的 analyzer 放在 `analyzers/dotnet/cs`。若 UI 选择 F#，不能假设同一套消费端 C# 源生成器会自动在 F# 项目运行；这也是自维护方向建议先采用 C# UI 的原因之一。

## 维护状况与最终取舍

| 路线 | 主要优势 | 必须承担的成本 | 本轮建议 |
|---|---|---|---|
| 当前声明式 C# 界面层 + 自有小 MVU 包 | 控件/API 直接、低反射路径可控制、动画互操作直接、可复用现行 Agent 工具 | 自己长期维护状态、效果、绑定和集合生命周期；先验证干净 Native AOT | 愿意维护基础设施时，优先做技术原型 |
| 原样使用 nmarkup12 | 已有 MvuView，代码可读；模板已能生成 Native AOT 程序 | 旧机制并存、生命周期与裁剪警告、生成器交付、Debug 工具缺口；分支最后更新 4 月 12 日，查询无 CI 运行记录 | 作为参考和实验起点，不直接当成熟基础 |
| Fabulous 10 | 跨端模板、F# MVU/组件、动画与手势示例、维护基础较强 | 本轮 Native AOT 失败；旧教程差异；部分控件/新导航接口仍需扩展 | 不想维护自研运行时时保留，但 AOT 是先决验证项 |
| MVUish 3 | 核心状态循环与响应式绑定适合参考，C#/F# 都有 API | 跨端与 Agent/动画体验要自己组合；维护者集中；仍需单独验证 Native AOT 依赖链 | 可参考状态、订阅和集合设计，不等同完整跨端工具链 |
| FuncUI 2 | Elmish 集成、F# 社区积累、已有 AOT 修复历史与文档 MCP | 反射构造、移动示例和动画开发封装的成熟度需逐项评估 | 不作为本轮第一验证对象 |

用户指定 fork 的历史贡献者列表主要继承上游，不能用它来证明该分支有同等维护人力。查询时该仓库没有 GitHub Release，Actions 接口返回 0 个运行记录；这只是本次公开证据，不排除作者在其他位置验证。

采用自维护路线的前置验收应包含：至少一个代表性业务页面、长列表与表单、动画/拖动、导航缓存、页面关闭后资源释放；Windows/macOS/Linux 的 Native AOT 发布与启动；Android/iOS 常规 Release AOT 及设备交互；Agent 能完成截图、操作与错误读取。没有完成这些验收前，应称为“原型候选”，不称为已验证的全平台方案。
