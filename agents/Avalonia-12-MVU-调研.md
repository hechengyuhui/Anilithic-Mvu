# Avalonia 12 的 MVU 框架调研

调研日期：2026 年 12 月 7 日（北京时间）。

最新综合结论：在新增多端、动画、Native AOT 与 Agent 编码要求后，请优先阅读 [桌面移动端与自维护方案](E:/杂项资料/mvu/Avalonia-12-MVU-桌面移动端与自维护方案.md)，其中包含用户指定 fork 的分支核查和实际桌面 Native AOT 发布结果。

补充约束：业务代码与界面零 XAML、尽量减少反射。针对该约束的源码核查与重新排序见 [低反射选型](Avalonia-12-MVU-低反射选型.md)。在这组优先级下，MVUish 配合显式控件创建值得先验证；Fabulous 是接受受控泛型构造时的折中候选，FuncUI 不再作为默认首选。

**选型结论：F# 的优先候选是 Avalonia.FuncUI 2.0.0 和 Fabulous.Avalonia 10.0.6；C# 的重点候选是 MVUish.Avalonia 3.0.0。** 如果只想用 C# 写界面，还应单独评估 Avalonia.Markup.Declarative、NXUI 和 NewBeeUI，但它们与严格的 Elm 风格 MVU 有明显区别。

本次核查使用项目 README、GitHub Release、当前源码文档、NuGet 包索引及已发布包的依赖清单。没有实际编译示例，也没有运行性能或 NativeAOT 对比测试。下文的“可选”“优先”等属于根据公开证据作出的选型判断。

## 当前版本基线

- Avalonia 当前稳定版为 **12.2.1**，GitHub 于 2026 年 12 月 1 日发布。
- Avalonia 12 已移除 .NET Framework 和 .NET Standard 支持，支持 .NET 8 及以上；官方推荐 .NET 10，Android/iOS 要求 .NET 10。
- Avalonia 12 修改了绑定类型、移除了多项过时 API，并调整了调度器等接口。因此，不能根据某个 Avalonia 11 库能被 NuGet 解析，就推断它能在 Avalonia 12 正常运行。
- 下表的 Avalonia 版本是**已发布包声明的最低依赖**，不是本次实测版本，也不表示库与该版本精确锁定。

来源：[Avalonia 12.2.1 发布记录](https://github.com/AvaloniaUI/Avalonia/releases/tag/12.2.1)、[Avalonia 12 破坏性变更](https://docs.avaloniaui.net/docs/avalonia12-breaking-changes)。

## 候选对比

| 方案 | 当前包版本 | 主要语言 | 发布包的 Avalonia 依赖下限 | 包目标框架 | 更新方式与定位 | 选型判断 |
|---|---|---|---|---|---|---|
| Avalonia.FuncUI + Avalonia.FuncUI.Elmish | 2.0.0 / 2.0.0 | F# | 12.1.0 | net8.0 | F# DSL、虚拟视图树与差分；Elmish 提供 Model/Msg/Update/Cmd | F#、Elm 架构、希望直接使用 Elmish 时优先评估 |
| Fabulous.Avalonia | 10.0.6 | F# | 12.1.2 | net10.0 | 声明式 Widget DSL、协调与差分；框架提供 MVU 与组件机制 | 希望采用较完整的声明式应用框架时优先评估 |
| MVUish.Avalonia | 3.0.0 | C#、F# | 12.0.5 | net10.0 | 不可变 Model、消息与 Update；View 初始化一次，Rx 模型流直接更新控件属性 | C# 希望保持消息驱动状态管理时重点验证 |
| Elmish.Avalonia.Glue | 0.2.1 | F# 状态逻辑，可结合 C# 界面层 | 12.0.0 | net10.0 | Elmish + AXAML，通过 ViewModel 投影或不可变视图记录连接 | 保留 AXAML/设计器的候选；项目标为孵化阶段 |
| NewBeeUI | 12.0.0.1 | C# | 12.0.0 | net10.0 | C# 界面 DSL、Lambda 属性绑定、UpdateState；作者称更准确是 VU，Model 可选 | 小工具、中文资料、简化界面开发可试；不强制纯 Update 架构 |
| Avalonia.Markup.Declarative | 12.2.0 | C# | 12.1.1 | net8.0 / net9.0 / net10.0 | C# 编写控件树、编译绑定、组件或 MVVM；不自带完整 MVU 状态循环 | 适合“用 C# 写界面”的需求；README 明确标为社区概念验证项目 |
| MartletUI | 0.1.0 | C# | 12.2.1 | net10.0 | SwiftUI/Compose 风格 State + Body、协调器与生成器 | 明确为实验项目，适合关注与原型验证 |

依赖证据分别见：[FuncUI](https://www.nuget.org/packages/Avalonia.FuncUI/2.0.0#dependencies-body-tab)、[FuncUI.Elmish](https://www.nuget.org/packages/Avalonia.FuncUI.Elmish/2.0.0#dependencies-body-tab)、[Fabulous](https://www.nuget.org/packages/Fabulous.Avalonia/10.0.6#dependencies-body-tab)、[MVUish](https://www.nuget.org/packages/MVUish.Avalonia/3.0.0#dependencies-body-tab)、[Glue](https://www.nuget.org/packages/Elmish.Avalonia.Glue/0.2.1#dependencies-body-tab)、[NewBeeUI](https://www.nuget.org/packages/newbeeui/12.0.0.1#dependencies-body-tab)、[Markup.Declarative](https://www.nuget.org/packages/Avalonia.Markup.Declarative/12.2.0#dependencies-body-tab)、[MartletUI](https://www.nuget.org/packages/MartletUI/0.1.0#dependencies-body-tab)。

## 如何区分这些方案

**Elm 风格 MVU**：事件产生消息，Update 根据消息和旧 Model 返回新 Model 及命令，View 根据 Model 描述界面。FuncUI + Elmish 和 Fabulous 是这条路线的主要候选。

**响应式 MVU**：保留 Model、消息和 Update，但不在每次更新后重新生成虚拟视图描述，而是把 Model 流投影到控件属性。MVUish 是这条路线；它将自身也称为 Model-Update-Observable。

**Elmish + 静态 AXAML**：业务和 UI 状态由 Elmish 驱动，视图仍使用 AXAML 和 Avalonia 绑定。Glue 属于这条路线，适合希望保留设计器和现有视图的团队。

**声明式界面层或组件状态方案**：解决界面如何书写、局部状态如何触发刷新，不一定要求不可变 Model、消息联合和纯 Update。Markup.Declarative、NXUI、NewBeeUI、MartletUI 需要按各自机制评估。

MVU 并不要求必须有虚拟树。反过来，界面代码长得像 React，也不说明已经具备完整 MVU 架构。

## Avalonia.FuncUI 2.0：Elmish 路线的主要候选

FuncUI 的核心包括虚拟视图树、View DSL 和组件模型。项目明确说明 2.0 面向 Avalonia 12；当前发布包依赖 Avalonia 12.1.0。

有两种主要用法：

- 使用 `Avalonia.FuncUI.Elmish`，建立显式的 Model、Msg、Update、View 和 Cmd；2.0.0 适配包依赖 Elmish 5.0.2。
- 使用 `Component` 和 `useState`、`useEffect` 等机制管理组件状态。这种写法不要求把所有交互都放入全局 Elmish 循环。

它适合熟悉 F#、判别联合和不可变数据的团队，也适合希望单独测试状态转移逻辑的应用。项目维护者列有多位共同维护人员，已有控件目录和 Elmish 示例。

需要关注的事项：

- 从 1.x 升级到 2.0 涉及 Avalonia 12 的 API 变更，旧示例需要逐项核对。
- DataGrid 的 DSL 绑定已经从核心包移出，需要额外引用 `AvaloniaCommunity.FuncUI.Bindings.DataGrid`，本次查询到该包版本为 12.0.0。
- 新增控件和第三方控件的 DSL 覆盖需要逐项检查。2.0 发布说明提到开始添加新 TableView 的绑定，不应据此认定所有新控件功能均已覆盖。
- 纯 F# DSL 与 AXAML 设计预览的工作方式不同，应以本项目实际采用的编辑器和调试流程验证开发体验。

来源：[项目说明与示例](https://github.com/fsprojects/Avalonia.FuncUI)、[2.0 发布说明](https://github.com/fsprojects/Avalonia.FuncUI/releases/tag/v2.0.0)、[当前入门文档](https://funcui.avaloniaui.net/)、[组件 Hooks](https://github.com/fsprojects/Avalonia.FuncUI/blob/master/docs/components/hooks.md)、[DataGrid 绑定包](https://www.nuget.org/packages/AvaloniaCommunity.FuncUI.Bindings.DataGrid/12.0.0)。

## Fabulous 10：统一维护的声明式应用框架

Fabulous 同时维护 .NET MAUI 与 Avalonia 后端。核心、两个后端、扩展、模板、示例、测试与文档目前都位于 `fabulous-dev/Fabulous`，维护中的包统一采用 10.0.x 版本线。

**原 `Fabulous.Avalonia` 仓库归档不代表 Avalonia 支持停止。** 旧仓库 README 明确指向统一仓库。当前 `Fabulous.Avalonia 10.0.6` 于北京时间 2026 年 12 月 7 日发布，包依赖 Avalonia 12.1.2。

Fabulous 使用 F# Widget DSL 描述界面，通过比较前后描述更新已有控件。官方当前教程覆盖 MVU 状态、组件、导航示例、控件 Gallery、无界面 UI 测试和发布流程。统一仓库的 CI 说明包含 Avalonia Headless 测试及截图产物。

它适合希望使用一套较完整声明式开发方式的 F# 团队，也适合同时研究 Avalonia 和 MAUI 后端的团队。但这两个后端的控件与平台 API 仍有差异，共用核心不代表界面代码可以完全直接互换。

需要关注的事项：

- 老文章常使用 Fabulous 2 或 3 预发布版本；新项目应从 10.0.x 文档、模板和示例起步。
- 2.x 到当前版本的命令 API、线程行为和宿主配置有迁移差异，不能只替换包版本。
- 桌面项目应优先查看专用桌面模板，避免因采用多平台模板而引入不需要的 Android/iOS 工作负载要求。
- 当前版本要求 .NET 10；若项目必须停留在 .NET 8，FuncUI 的包目标框架更合适。
- 第三方控件的扩展覆盖、复杂导航与目标平台宿主仍需使用实际场景验证。

来源：[统一仓库](https://github.com/fabulous-dev/Fabulous)、[旧仓库迁移说明](https://github.com/fabulous-dev/Fabulous.Avalonia)、[10.0.6 发布记录](https://github.com/fabulous-dev/Fabulous/releases/tag/10.0.6)、[Avalonia 教程源文档](https://github.com/fabulous-dev/Fabulous/blob/main/docs/tutorials/avalonia.md)、[迁移指南](https://github.com/fabulous-dev/Fabulous/blob/main/docs/guides/migration.md)。

## MVUish 3.0：C# 值得重点验证的响应式方案

MVUish 的设计是保留可测试的状态更新逻辑，同时直接使用 Avalonia 控件。它为 C# 提供独立的适配 API，隐藏多数 F# 类型细节；不过 NuGet 依赖仍包含 FSharp.Core 和 FSharp.Control.Reactive。

View 接收 `IObservable<Model>` 和 dispatch，并在初始化时建立控件及绑定。后续状态变化直接传播到属性。与使用虚拟树的框架相比，它没有树差分阶段，但仍有状态分配、流投影、集合同步和 Avalonia 布局渲染成本。

项目目前提供命令、按键管理的订阅、父子模块组合、生命周期释放、调度器注入，以及保留 ItemsSource 集合实例并应用增量变化的集合绑定。3.0 的主要破坏性变化与 Dispatcher 绑定有关；2.0 则重点补充了订阅与程序生命周期管理。

它适合 C# 团队希望采用消息驱动、不可变状态，又要方便接入现有控件的场景。相较 FuncUI 和 Fabulous，公开使用规模较小，宜用真实复杂界面做试点后再决定。

重点验证事项：

- 高频 Model 更新下，各订阅投影是否进行了合适的去重和释放。
- 列表使用稳定键，检查选中项、滚动位置、编辑状态及虚拟化回收后的表现。
- 多窗口、视图缓存、离开和重新进入页面时，订阅及更新循环是否符合预期。
- 命令中的异步代码不等于自动移到后台。README 明确说明更新循环及命令启动在绑定的渲染线程运行，CPU 密集处理应显式放到后台。
- 生成模板所引用的版本也应核对；当前 README 的模板段落仍提到 `2.*`，采用 3.0 时不能只按旧模板说明推断依赖版本。

来源：[README、架构、集合与线程规则](https://github.com/AngelMunoz/MVUish.Avalonia)、[3.0 发布说明](https://github.com/AngelMunoz/MVUish.Avalonia/releases/tag/v3.0.0)、[2.0 发布说明](https://github.com/AngelMunoz/MVUish.Avalonia/releases/tag/v2.0.0)。

## 其他有实际意义的路线

**Elmish.Avalonia.Glue 0.2.1** 保留 AXAML、Avalonia 绑定、设计预览与 DevTools。它提供 Projection 和 ElmView 两种连接方式，分别面向 CLR ViewModel 投影与不可变 F# 视图记录。当前 README 明确采用 .NET 10、Avalonia 12.0.0 和 Elmish 5.0.2；NuGet 标注主包处于孵化阶段，部分附加包为实验性。适合已有 AXAML 视图且想引入 Elmish 的试点，不宜直接给予与成熟主线方案相同的成熟度评价。[项目与文档入口](https://github.com/adz/Elmish.Avalonia.Glue)。

**NewBeeUI 12.0.0.1** 有中文说明，使用 `UpdateState()` 重新计算 Lambda 绑定，作者明确表示更准确是 VU，Model 可选。它还涉及 nmarkup、nstyles 等配套依赖。对于小型工具和简化上手有吸引力；若目标是严格的消息、不可变状态和纯 Update，需要另外约束应用结构。README 声明支持 NativeAOT，本次未验证该声明在实际项目及其控件组合下的表现。[项目说明](https://github.com/nscript-site/NewBeeUI)。

**Avalonia.Markup.Declarative 12.2.0** 是编译绑定和源生成器驱动的 C# 界面编写层，当前 README 展示组件局部 ObservableObject 和经典 MVVM 两种写法。它不自动提供 Elm 风格的 Model/Msg/Update/Cmd 循环。README 开头明确说明项目由社区驱动、没有 Avalonia 团队的官方支持，并将自身定位为概念验证；其版本为稳定版本号不等于官方生产支持承诺。[项目说明](https://github.com/AvaloniaCommunity/Avalonia.Markup.Declarative)。

**NXUI 12.0.0** 的包说明定位为面向 C#、F# 的 Avalonia 声明式 UI 构建器。MVUish 的示例和模板采用它来简化控件创建；应把“视图如何书写”和“状态循环由谁提供”作为两个问题评估。[NuGet 包](https://www.nuget.org/packages/NXUI/12.0.0)、[仓库](https://github.com/wieslawsoltes/NXUI)。

**MartletUI 0.1.0** 采用 SwiftUI/Compose 风格的 `[State]` 与 `Body`，已发布包直接依赖 Avalonia 12.2.1。项目明确标注实验性；README 说明 macOS 已支持，Windows/Linux 尚未以当前框架版本验证，移动端与浏览器宿主仍在规划中。它适合作为新方向观察对象，尚不足以成为保守选型的默认建议。[项目说明](https://github.com/eloam/MartletUI)。

## 搜索结果中还会遇到，但不宜直接当作 Avalonia 12 主选项的项目

| 项目 | 本次核实的当前包 | 已发布依赖证据 | 判断 |
|---|---|---|---|
| ReactiveElmish.Avalonia | 1.5.0 | Avalonia 11.0.5、Avalonia.ReactiveUI 11.0.5、Elmish 4.x 范围 | 可研究静态视图与 Elmish Store 架构，但未获得当前已发布包适配 Avalonia 12 的证据 |
| Nuri.Avalonia | 0.4.0 | Avalonia / Desktop / Fluent 11.3.12 | C# React 风格 MVU 项目仍有活动，但当前包没有直接体现 Avalonia 12 适配 |
| AvaloniaReactorUI | 0.1.23-beta | Avalonia 0.10.12，net6.0 | 仓库最后推送在 2022 年；不宜与当前 Avalonia 12 方案并列推荐 |
| Vide.UI.Avalonia | 0.0.34 | Avalonia 11.0.0，net7.0 | 声明式 F# 方向的补充材料，当前包不是 Avalonia 12 基线 |
| Fantastic.Avalonia | 12.1.0.1 | Avalonia 12.1.0，但精确依赖 Fabulous 3.0.0-pre22 | 确有 Avalonia 12 包；新项目应先比较统一维护的 Fabulous 10，再判断是否有采用该分支的具体理由 |

这里的“缺乏 Avalonia 12 已发布适配证据”不等于已经证明不能通过自行修改或重新编译运行。

来源：[ReactiveElmish.Avalonia](https://www.nuget.org/packages/ReactiveElmish.Avalonia/1.5.0#dependencies-body-tab)、[Nuri.Avalonia](https://www.nuget.org/packages/Nuri.Avalonia/0.4.0#dependencies-body-tab)、[AvaloniaReactorUI](https://www.nuget.org/packages/AvaloniaReactorUI/0.1.23-beta#dependencies-body-tab)、[AvaloniaReactorUI 仓库](https://github.com/adospace/reactorui-avalonia)、[Vide.UI.Avalonia](https://www.nuget.org/packages/Vide.UI.Avalonia/0.0.34#dependencies-body-tab)、[Fantastic.Avalonia](https://www.nuget.org/packages/Fantastic.Avalonia/12.1.0.1#dependencies-body-tab)。

## 按项目约束选择

| 项目约束或偏好 | 建议优先验证 | 理由 |
|---|---|---|
| F# + 显式 Elmish 架构 | FuncUI 2.0 + FuncUI.Elmish 2.0 | 与 Elmish 5 的结合直接，Model/Msg/Update 清晰 |
| F# + 希望采用较完整的声明式应用开发方式 | Fabulous.Avalonia 10 | 核心、后端、模板、扩展、示例与测试统一维护 |
| C# + 不可变状态 + 消息更新 | MVUish.Avalonia 3.0 | 有 C# API，直接接入 Avalonia 控件与响应式绑定 |
| 需要留在 .NET 8 | FuncUI 2.0 | 发布包目标框架为 net8.0；当前 Fabulous 与 MVUish 包均为 net10.0 |
| 必须保留 AXAML 和设计器 | 试点 Glue；或评估自行桥接状态层与既有视图 | 该需求不必采用纯代码 View DSL；Glue 目前仍需考虑孵化成熟度 |
| C# + 主要目标是减少 XAML | 评估 Markup.Declarative / NXUI / NewBeeUI | 先解决界面编写方式，再决定是否确实需要完整 MVU |
| 追求 SwiftUI/Compose 式 C# 组件体验 | 观察或试用 MartletUI | 风格贴近目标，但仍实验性，目标平台验证有限 |

## 落地验证重点

不能仅根据“有无虚拟树”给出统一性能排名。FuncUI 和 Fabulous 的差分机制会复用已有控件，并不意味着每条消息都销毁重建整个真实界面。MVUish 没有虚拟树比较，但仍需为响应式投影、集合增量和布局付出成本。

如果继续做技术验证，建议固定 Avalonia 12.2.1 和同一 .NET 版本，用相同业务场景比较：带稳定 ID 的可编辑长列表、输入与表单校验、异步加载和取消、页面切换与缓存、至少一种实际需要的第三方控件、关闭视图后的资源释放。记录交互延迟、分配、控件状态保持及代码复杂度，才能形成针对项目的结论。

本轮调研足以确认上述版本及路线差异；**最新 12.2.1 的实际兼容性、性能优劣、NativeAOT 发布以及具体平台表现仍需通过原型验证。**
