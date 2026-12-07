# Avalonia 12：零业务 XAML、低反射选型

核查日期：2026 年 12 月 7 日，北京时间。

后续新增了桌面/移动端、动画、Native AOT 和 Agent 编码约束，并指定 nscript-site fork 作为参考。综合建议及实际 Native AOT 发布结果见 [桌面移动端与自维护方案](E:/杂项资料/mvu/Avalonia-12-MVU-桌面移动端与自维护方案.md)。本文件保留对低反射机制的独立核查结论。

用户约束：业务代码与业务界面完全不用 XAML，允许 Avalonia 主题及依赖库内部使用 XAML；尽量减少反射，然后考虑性能、代码可读性和维护状况。

**结论：优先验证 MVUish.Avalonia 3.0 + 显式创建控件 + 强类型 Observable 绑定。如果接受 F#，并愿意接受控件创建时的泛型 Activator，Fabulous.Avalonia 10 是维护和声明式可读性更有优势的折中候选。FuncUI 不再是这组约束下的默认首选。**

这是源码与发布包实现核查，不是横向性能测试，也不是整个 Avalonia 及所有传递依赖的零反射认证。

## 范围与证据

- FuncUI：当前主分支与 2.0.0 包源码提交 `e2757a4216e2b215a862a35af6bddc5efb0f71b4`。
- Fabulous：10.0.6 包源码提交 `8187a66381ebb10c356c2fc056215febada56f0c`，并检查已发布的 `Fabulous.Avalonia.dll` 和 `Fabulous.Core.dll` 的元数据及调用指令。
- MVUish：当前主分支 `88c3f307194b0eddedaffacefaa7a2c9c124786c`，3.0 功能更新提交 `ecdab9baa87b040dee5a9f6e9a6bf0eb579a57f9`。
- Markup.Declarative：当前主分支 `cbcf70e37f231ceace71e715f983516d376f1bc0`，结合 Avalonia 12.2.1 的实际表达式绑定实现。
- NXUI：检查 12.0.0 已发布程序集的构造调用，用于界定 MVUish 示例依赖与其核心的区别。

没有编译运行各框架应用，没有实测启动时间、消息延迟、内存分配或 NativeAOT 发布结果。

## 重新排序

| 方案 | 零业务 XAML | 反射核查结果 | 性能相关结构 | 维护判断 | 在本需求中的位置 |
|---|---|---|---|---|---|
| MVUish 3.0 + 原生强类型控件 API | 可以 | 所查核心更新与 Observable 绑定代码未发现显式成员反射；可由应用直接 new 控件，避免字符串属性绑定 | View 初始化一次；仍有 Rx 投影、调度、状态分配及集合差分成本 | 近期有功能更新和通过的 CI，但当前贡献者列表集中于一人 | 反射优先时的第一验证对象 |
| Fabulous.Avalonia 10.0.6 | 可以 | 常用属性更新走 AvaloniaProperty；默认泛型构造最终调用 Activator.CreateInstance<T>；另有显式工厂入口 | 创建 Widget 描述并差分，复用已有控件；组件拆分与虚拟化影响很大 | 多位贡献者，近期核心修复、发布及通过的 CI | 接受 F# 与受控构造成本时，综合折中候选 |
| FuncUI 2.0 | 可以 | 默认控件创建使用 Activator.CreateInstance(Type[, args])；部分 CLR 属性重置反射查属性 | 视图描述、属性和子节点差分；控件创建与属性更新需分开评估 | 多位历史贡献者，已适配 12；主分支近期节奏慢于 Fabulous | 降低优先级 |
| Markup.Declarative 12.2.0 | 可以 | 常见表达式绑定进入 Avalonia 的运行时解析；普通 CLR 属性访问器调用 PropertyInfo.GetValue/SetValue | 没有因源生成器自动消除所有运行时绑定成本 | 仍有更新，但 README 明确称社区概念验证、无官方支持 | 不作为低反射 MVU 的默认方案 |
| NewBeeUI / MartletUI 等 | 可以 | 本轮没有完成相同深度的核心与传递依赖核查，不能给出低反射保证 | 机制与成熟度各异，不能直接按“MVU”名称比较 | 前者小型生态，后者明确实验性 | 暂不进入主候选 |

## 反射具体发生在哪里

### MVUish：直接绑定模型流，界面写法由调用方决定

核心 `Program.runWithLifecycle` 使用 `BehaviorSubject<Model>` 发布状态，`BindStream` 则将 Observable 直接交给 AvaloniaProperty 绑定。模型投影可以使用普通委托，如 `model.Select(m => m.Count)`，不需要根据字符串查找 Model 的成员。

可以采用这样的应用层组合：

- 用 `new TextBlock()`、`new Button()` 等显式构造控件。
- 用 `TextBlock.TextProperty` 等已知属性对象连接 Observable。
- 用普通 Lambda 从 Model 提取值，而不是 `Binding("Count")` 或表达式树属性解析。
- 对长期不变的投影使用适当去重，并明确释放订阅。

这里的“低反射”是可控制的应用路径与所查核心实现的结论，不表示 Rx、FSharp.Core、Avalonia、主题和全部控件内部完全没有反射。

**MVUish 示例采用 NXUI，不代表必须使用 NXUI。** 核心包依赖没有强制要求 NXUI；其 View 类型是泛型。NXUI 12.0.0 发布程序集的默认泛型 Element 创建闭包中也存在 `Activator.CreateInstance<T>`。若希望尽量去除构造路径的 Activator，应从显式 new 控件开始，不应直接照搬示例后宣称零反射。

来源：[更新循环](https://github.com/AngelMunoz/MVUish.Avalonia/blob/88c3f307194b0eddedaffacefaa7a2c9c124786c/src/MVUish.Avalonia/Library.fs#L784)、[直接 Observable 绑定](https://github.com/AngelMunoz/MVUish.Avalonia/blob/88c3f307194b0eddedaffacefaa7a2c9c124786c/src/MVUish.Avalonia/Library.fs#L987)、[NXUI 12.0.0 包](https://www.nuget.org/packages/NXUI/12.0.0)。

### Fabulous：属性更新直接，默认泛型构造仍需算入

常用 Avalonia 属性通过 `Attributes.defineAvaloniaProperty...` 注册，更新时调用 `SetValue` 或 `ClearValue`，不需要每次按名称查找 CLR 属性。

但不能由此宣称默认控件创建没有反射相关机制：

```fsharp
let register<'T when WidgetOps<'T>> () =
    registerWithFactory(fun () -> new 'T())
```

`Button` 等内置控件采用这个注册函数。检查 10.0.6 已发布程序集可确认该构造闭包调用 `System.Activator.CreateInstance<T>`。这是受泛型约束的构造路径，与按运行时 Type 查找任意带参构造函数的模式不同，也不发生在每次普通属性更新中。

框架确实提供 `registerWithFactory`，允许为自定义控件传入 `fun () -> new ConcreteControl()` 这样的显式工厂。但这不等于一个配置开关就能把所有已经注册的内置控件都改成显式构造。若连这部分泛型 Activator 也不能接受，需要进一步扩展或上游改造，不能当作现成功能承诺。

另外，可选的 `BindingExtensions.multiBind` 会创建字符串 `Binding(property)` 并通过 `PropertyInfo.SetValue` 安装绑定。低反射方案应避免这类辅助接口，使用普通 MVU 值传递或显式属性更新；它并非常规 Widget 属性更新的必经路径。

来源：[属性更新实现](https://github.com/fabulous-dev/Fabulous/blob/8187a66381ebb10c356c2fc056215febada56f0c/src/avalonia/Fabulous.Avalonia/Attributes.fs#L53)、[工厂与默认泛型构造](https://github.com/fabulous-dev/Fabulous/blob/8187a66381ebb10c356c2fc056215febada56f0c/src/avalonia/Fabulous.Avalonia/Widgets.fs#L18)、[Button 注册](https://github.com/fabulous-dev/Fabulous/blob/8187a66381ebb10c356c2fc056215febada56f0c/src/avalonia/Fabulous.Avalonia/Views/Controls/Buttons/Button.fs#L12)、[可选 multiBind](https://github.com/fabulous-dev/Fabulous/blob/8187a66381ebb10c356c2fc056215febada56f0c/src/avalonia/Fabulous.Avalonia/BindingExtensions.fs#L18)。

### FuncUI：默认渲染器明确使用运行时 Type 构造

`VirtualDom.Patcher.create` 根据描述中的 `ViewType` 创建控件，使用 `Activator.CreateInstance`，并存在带 ConstructorArgs 的分支。这是渲染器默认创建路径的一部分。

常见 AvaloniaProperty 的更新仍是直接 SetValue，因此不能描述成“所有属性更新都走反射”。另一处真实反射发生在某个 InstanceProperty 被移除、且没有提供默认值工厂时：代码通过 `GetProperty` 查询属性类型，必要时再用 Activator 创建值类型默认值。

组件状态的非泛型 `CurrentAny` 还使用 `MakeGenericType`、`GetProperty` 与 Invoke；源码明确建议尽量采用泛型 `Current`。这条非泛型接口不应与所有正常组件状态读取混为一谈。

这些机制并不证明 FuncUI 性能差或不能 AOT，但与“尽量减少反射”的优先级存在直接冲突。

来源：[控件创建](https://github.com/fsprojects/Avalonia.FuncUI/blob/e2757a4216e2b215a862a35af6bddc5efb0f71b4/src/Avalonia.FuncUI/VirtualDom/VirtualDom.Patcher.fs#L226)、[属性重置回退](https://github.com/fsprojects/Avalonia.FuncUI/blob/e2757a4216e2b215a862a35af6bddc5efb0f71b4/src/Avalonia.FuncUI/VirtualDom/VirtualDom.Patcher.fs#L64)、[非泛型状态读取](https://github.com/fsprojects/Avalonia.FuncUI/blob/e2757a4216e2b215a862a35af6bddc5efb0f71b4/src/Avalonia.FuncUI/Components/State/State.fs#L116)。

### Markup.Declarative：源生成扩展方法不等于完全编译期生成绑定访问器

类似 `.Text(vm, x => x.Message)` 的 API 由扩展方法接收表达式树，进入 `_setCompiledBinding`，再调用 `CompiledBinding.Create(getter, ...)`。

继续追踪 Avalonia 12.2.1：`BindingExpressionVisitor` 为普通 CLR 属性生成的 getter/setter 委托，分别绑定到 `PropertyInfo.GetValue` 和 `PropertyInfo.SetValue`。因此，成员信息并非每次都重新搜索，但实际读取与写入仍经 PropertyInfo，而不是自动转为所有场景都直接调用的业务属性访问代码。

这是 C# 表达式创建绑定这条路径的结论，不应扩大为所有 Avalonia 编译绑定的结论；尤其不能据此否定 AXAML 编译器生成访问器的其他路径。AvaloniaProperty 访问也有不同分支。

该库的 ViewFactory 还存在 Activator 回退，但源生成器会为满足条件的控件注册显式工厂，调用方也可以直接 new。与用户约束更相关的是常见 CLR ViewModel 属性绑定路径。

来源：[声明式绑定入口](https://github.com/AvaloniaCommunity/Avalonia.Markup.Declarative/blob/cbcf70e37f231ceace71e715f983516d376f1bc0/src/Avalonia.Markup.Declarative/ControlPropertyExtensions.cs#L56)、[Avalonia 12.2.1 getter/setter 实现](https://github.com/AvaloniaUI/Avalonia/blob/12.2.1/src/Avalonia.Base/Data/Core/Parsers/BindingExpressionVisitor.cs#L306)、[ViewFactory 回退](https://github.com/AvaloniaCommunity/Avalonia.Markup.Declarative/blob/cbcf70e37f231ceace71e715f983516d376f1bc0/src/Avalonia.Markup.Declarative/ViewFactory.cs#L16)。

## 性能不能只按有无虚拟树排序

**MVUish** 省去反复创建视图描述树和视图树差分，但一个新 Model 仍可能触发多个订阅的投影。应按功能划分状态与流，并对适合的投影做去重。其更新通过 MailboxProcessor 串行处理并提交到绑定的 Dispatcher，调度也是成本的一部分。

集合路径尤其值得注意：

- 结构相等差分明确使用二维 LCS 表，源码标注时间与空间为 O(oldCount × newCount)，不宜默认用于高频大列表。
- 稳定键差分能保持集合实例和行身份，但处理未对齐的键时会线性搜索，并在数组列表中移除、插入；大量重排的最坏情况仍可达 O(n²)。

这些是静态实现判断，不是已经测得的性能故障。

**Fabulous** 持续分配不可变 Widget 描述并做差分，但复用已有真实控件，只应用变化。视图拆分、保持未变数据引用、使用虚拟化控件、避免高频重建大量非虚拟化子节点，比把所有注意力放在首次创建的泛型 Activator 上更可能影响真实负载。具体仍需测量。

**FuncUI** 也复用控件。其普通属性更新并不必然包含反射，不能仅凭构造器中的 Activator 就推断稳定状态更新的帧耗时。

来源：[MVUish 稳定键差分](https://github.com/AngelMunoz/MVUish.Avalonia/blob/88c3f307194b0eddedaffacefaa7a2c9c124786c/src/MVUish.Avalonia/Library.fs#L1511)、[结构差分复杂度](https://github.com/AngelMunoz/MVUish.Avalonia/blob/88c3f307194b0eddedaffacefaa7a2c9c124786c/src/MVUish.Avalonia/Library.fs#L1572)、[Fabulous 当前性能指南](https://github.com/fabulous-dev/Fabulous/blob/8187a66381ebb10c356c2fc056215febada56f0c/docs/guides/performance.md)。

## 代码可读性

**Fabulous** 的布局、文本和事件可以直接组合成 F# 表达式，结构紧凑；Model 与 Msg 的判别联合适合表达状态机。前提是团队接受 F#、计算表达式以及框架的 WidgetBuilder 类型体系。对熟悉 F# 的团队，它在这几种方案中有较好的声明式可读性。

**MVUish** 的 Model/Update 在 C# 和 F# 都能表达得清楚。显式控件创建和属性绑定比 DSL 多一些代码，但从属性对象、投影 Lambda 到实际控件的路径直接。复杂界面需要拆分小函数或组件，并集中处理绑定与生命周期；否则大量 Observable 变量容易冲淡布局结构。

**FuncUI** 采用 `Control.create [ Control.property ... ]` 风格，与 Avalonia 控件和属性对应明显；同时较多重复类型前缀，会让大型视图更长。其优势需要结合团队语言习惯判断，不能作为客观速度或质量指标。

如果采用 MVUish，可先使用原生控件 API，再把反复出现的布局与绑定封装为少量普通强类型函数。这样能逐步改善可读性，同时避免一开始又引入一个基于反射的通用构建器。

## 维护状况

以下日期均按北京时间表述。贡献者数量只作为维护集中程度的线索，不等同于质量评分。

| 项目 | 可核实的近期记录 | 维护含义 |
|---|---|---|
| Fabulous | 12 月 7 日发布 10.0.6，主分支 Build and test 成功；共享核心 11 月 13 日修复消息队列启动处理；9 月有分配优化 | 整体持续维护，核心修复也惠及 Avalonia；多位贡献者，维护基础相对更强 |
| MVUish | 11 月 5 日发布 3.0，11 月 17 日更新文档；相应 CI 成功；当前贡献者接口仅返回 AngelMunoz | 有明确近期维护，但主要维护者集中，生态和交接风险比前两种历史较长的项目更高 |
| FuncUI | 主分支最后提交为 7 月 29 日，GitHub 2.0 Release 为 8 月 24 日；有多位历史贡献者 | 已完成 Avalonia 12 适配，但当前主分支节奏相对慢；不能据此认定停更 |
| Markup.Declarative | 9 月仍有生成器功能更新，11 月有发布流程更新；README 定位为社区概念验证 | 有维护活动，但官方支持与项目定位不符合“成熟官方应用框架”的预期 |

Fabulous 10.0.6 的具体修复针对 MAUI，因此不能用这次发布日期声称 Avalonia 后端当天也有功能修复。当前查询到 `src/avalonia` 路径的最近提交为 9 月 2 日，而共享核心持续有更新。

FuncUI 最新列出的 master 构建结论为 failure；本次 jobs 接口没有返回失败步骤，无法确认原因。因此这里只将其作为采用前应复核的维护信号，不据此认定源码无法构建。

来源：[Fabulous 核心修复](https://github.com/fabulous-dev/Fabulous/commit/10793cface7fe153e49862f36d8008154a275f51)、[Fabulous CI](https://github.com/fabulous-dev/Fabulous/actions/runs/47705928279)、[Fabulous 10.0.6](https://github.com/fabulous-dev/Fabulous/releases/tag/10.0.6)、[MVUish 3.0](https://github.com/AngelMunoz/MVUish.Avalonia/releases/tag/v3.0.0)、[MVUish CI](https://github.com/AngelMunoz/MVUish.Avalonia/actions/runs/44023073548)、[FuncUI 主分支提交](https://github.com/fsprojects/Avalonia.FuncUI/commit/e2757a4216e2b215a862a35af6bddc5efb0f71b4)、[FuncUI 2.0 Release](https://github.com/fsprojects/Avalonia.FuncUI/releases/tag/v2.0.0)、[FuncUI 构建记录](https://github.com/fsprojects/Avalonia.FuncUI/actions/runs/36198302118)。

## 具体决策建议

1. **把低反射放在第一位**：先试 MVUish 3.0，界面显式创建，Observable 通过已知 AvaloniaProperty 绑定；不要默认采用 NXUI 示例的构建器路径，也不要引入字符串绑定或通用运行时属性扫描。
2. **愿意接受控件创建时的受控泛型 Activator，希望兼顾声明式可读性与维护基础**：优先评估 Fabulous 10。它适合 F#，但不能标成默认零反射方案。
3. **希望保留 FuncUI**：应先接受或改造默认控件构造路径，并约束 InstanceProperty 重置和非泛型状态读取的用法。否则它不符合本次优先级。
4. **不能接受小项目维护风险，也不能接受现成框架中的上述构造机制**：可以评估 Avalonia 原生代码界面加一个范围有限的 Model/Update 状态层。这能控制额外机制，但列表差分、订阅和生命周期管理会由项目自己承担；不是零维护成本的替代方案。

下一步最有价值的验证是让 MVUish 与 Fabulous 实现同一张实际业务页面，记录首屏创建、普通字段高频更新、大列表插入与重排、输入状态保持、页面销毁后的订阅释放，以及 Release 下的延迟和分配。若另有 NativeAOT 硬要求，再对两个候选执行相同发布验证；AOT 能成功也不代表完全没有反射。
