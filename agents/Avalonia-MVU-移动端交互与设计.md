# 移动端交互与界面设计

文档版本：1.1  
技术基准：C# 15 / .NET 11、Avalonia 12.x、Android 与 iOS 宿主。  
对应文档：[开发设计](Avalonia-MVU-扩展框架开发文档.md) · [代码示例、性能与 AOT](Avalonia-MVU-代码示例与AOT.md)。

过载、终态通道、重试与恢复预算见[容错与交互流畅度设计](Avalonia-MVU-容错与流畅度设计.md)。

本文定义移动端布局、导航、输入、触摸、生命周期和恢复的实现方式。代码中的 Store、BindingScope、Model 与 Msg 延续开发设计的约定；移动端公共 API 依据 Avalonia 12.2.1 源码核对，设备行为与 .NET 11 工作负载兼容性仍需对应目标验证。

## 1. 移动端结构与状态归属

移动宿主使用 ISingleViewApplicationLifetime，以共享 Control 作为 MainView。应用壳管理页面、顶部导航、底部导航、浮层和安全区域。每个业务页面持有自己的 Store，界面显示由当前页面与布局宽度共同决定。

```csharp
using Avalonia.Controls.ApplicationLifetimes;

// Application.OnFrameworkInitializationCompleted 中的移动宿主接入片段。
if (ApplicationLifetime is ISingleViewApplicationLifetime mobile)
{
    mobile.MainView = createMobileShell();
}
```

createMobileShell 为应用提供的显式工厂，负责服务、Store 和控件装配。桌面与移动端共用业务 Model、Msg、Update 和服务接口，宿主分别处理系统入口与页面呈现。

| 内容 | 持有位置 | 更新方式 |
|---|---|---|
| 当前业务页面、业务选中项、输入草稿 | 页面或导航 Model | 消息与纯 Update |
| 各底部导航项的页面栈 | 应用导航状态 | 按导航项保存与恢复 |
| 当前可用宽度、键盘遮挡、安全区域 | 应用壳的界面状态 | 原生布局和平台通知 |
| 焦点、输入法组合、滚动惯性、触摸捕获 | 原生控件 | 原生输入流程 |
| 手势拖动的中间位置、交互式转场进度 | 控件或转场对象 | 原生动画，结束时提交业务结果 |
| 待恢复草稿和页面参数 | 明确的恢复 DTO | 应用持久化服务 |

旋转、分屏、键盘开合仅调整呈现和可用空间。页面 Store 的身份由导航条目 ID 决定。

## 2. 小屏、平板与横屏布局

### 2.1 布局分级

根据实际可用宽度选择布局，宽度采用 Avalonia 的逻辑坐标。以下是应用默认设计参数，可由产品样式调整：

| 可用宽度 | 呈现方式 |
|---|---|
| 小于 600 | 单列；列表与详情按导航切换，主要导航置于底部 |
| 600 至 839 | 较宽单列或窄双列；依据内容最小宽度安排导航侧栏 |
| 840 及以上 | 列表与详情双列；主要导航可呈现为侧栏 |

断点用于内容容量判断。系统字号放大、分屏和折叠态也会改变有效布局；同一手机横屏后可以使用较宽布局。

```csharp
public enum WidthClass { Compact, Medium, Expanded }

public static WidthClass ClassifyWidth(double width) => width switch
{
    < 600 => WidthClass.Compact,
    < 840 => WidthClass.Medium,
    _ => WidthClass.Expanded
};
```

宽度变化时，应用壳比较新旧 WidthClass，仅在类别改变时调整列定义、导航位置和可见区域。连续窗口尺寸变化由原生布局处理。

### 2.2 页面构成

移动页面按“顶部操作区 / 有限高度内容区 / 底部操作区”布局。列表位于 Grid 的星号行中，保留虚拟化所需的有限视口；表单使用一个负责纵向滚动的容器。

```csharp
var page = new Grid
{
    RowDefinitions = new RowDefinitions("Auto,*,Auto")
};

Grid.SetRow(toolbar, 0);
Grid.SetRow(itemsList, 1);
Grid.SetRow(bottomActions, 2);

page.Children.Add(toolbar);
page.Children.Add(itemsList);
page.Children.Add(bottomActions);
```

列表自己负责滚动，页面容器负责约束其空间。表单与列表组合时，用原生列表的条目或模板承载重复内容，维持单一主滚动轴。

双列变单列时，保留页面 Store、选中 ID 和编辑草稿；当前详情成为前景页面，列表状态在导航返回时继续使用。控件需要重新组织时，先迁移业务状态，再按页面工厂连接新视图。

### 2.3 触控尺寸与排版

主要按钮和可点条目以至少 48×48 逻辑单位的命中区域为默认设计值，小图标外部留出完整点击区域。Android 的 dp、iOS 的 pt 与设备映射分别实测，参考平台触控建议；不能只根据图标视觉大小判断是否易点。

页面横向基础间距采用 16，相关控件间距采用 8 或 12。文字采用语义层级和可换行布局，系统字体放大后优先扩展行高和内容高度。底部操作区随安全区域变化，主操作在单手可触达位置保持可见。

文字、错误提示和状态同时提供可读内容与形状或图标线索。TalkBack、VoiceOver 的阅读顺序与视觉顺序一致。

```csharp
using Avalonia.Automation;

var save = new Button
{
    Content = "保存",
    MinWidth = 48,
    MinHeight = 48
};
AutomationProperties.SetName(save, "保存当前编辑");
```

## 3. 安全区域与边到边显示

应用壳统一拥有安全区域策略。背景可覆盖系统栏后的区域，交互内容依据 IInsetsManager.SafeAreaPadding 留出空间。使用手动安全区域布局时，在 TopLevel 的直接内容根节点关闭 AutoSafeAreaPadding，边距由壳层计算一次。

下面的 root 是 TopLevel 的直接内容 Border。连接在该根节点已附着并取得 TopLevel 后建立，句柄交给壳层附着期作用域。

```csharp
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;

public static void ConnectSafeArea(
    TopLevel top, Border root, BindingScope scope)
{
    bool previousAuto = TopLevel.GetAutoSafeAreaPadding(root);
    Thickness previousPadding = root.Padding;
    TopLevel.SetAutoSafeAreaPadding(root, false);

    IInsetsManager? insets = top.InsetsManager;
    void Apply()
    {
        Thickness safe = insets?.SafeAreaPadding ?? default;
        root.Padding = safe;
    }

    EventHandler<SafeAreaChangedArgs> changed = (_, _) => Apply();
    if (insets is not null)
        insets.SafeAreaChanged += changed;

    scope.Add(new ActionDisposable(() =>
    {
        if (insets is not null)
            insets.SafeAreaChanged -= changed;
        root.Padding = previousPadding;
        TopLevel.SetAutoSafeAreaPadding(root, previousAuto);
    }));

    Apply();
}
```

业务内容的 16 单位内边距放在壳层内部，与系统安全区域分开。横屏时左右缺口、底部手势区和系统栏变化继续通过 SafeAreaChanged 更新。

边到边偏好在壳层取得 InsetsManager 时由宿主设置 `DisplayEdgeToEdgePreference`。最终状态以 `DisplaysEdgeToEdge` 和实际安全区域为准，系统强制边到边的配置也遵循相同布局规则。

## 4. 软键盘、输入法与表单

### 4.1 键盘避让

Avalonia 12.2.1 提供 InputPaneAwareDecorator，订阅 TopLevel.InputPane，并按遮挡与控件区域的交集调整空间。应用壳可以这样组织：

```csharp
var keyboardAware = new InputPaneAwareDecorator
{
    Behavior = InputPaneAwareBehavior.Resize,
    Child = pageContent
};

var root = new Border
{
    Child = keyboardAware
};
```

root 负责上一节的安全区域，keyboardAware 负责键盘造成的剩余遮挡，pageContent 负责业务间距。Resize 为表单和列表保留有限可用高度；需要整体平移的特定界面可以使用 Pan，并检查顶部内容和导航是否仍可达。

每个壳层确定一个键盘避让拥有者。若原生宿主已经缩小视口，适配依据当前遮挡与可用区域确认实际占用；业务层使用这个最终结果，避免再次按完整键盘高度压缩内容。

浮动键盘、分离键盘、硬件键盘和旋转时，以实际遮挡和输入控件可见性为依据。输入控件在布局完成后请求 BringIntoView，使表单滚动到可编辑位置。列表仍使用自己的滚动机制。

### 4.2 编辑与提交

TextBox 接入设计中的编辑版本和回执机制。中文输入法组合期间保留临时文本、光标与选区；业务校验可显示提示，规范化在确认提交后写回。

输入类型通过原生文本输入选项设置：

```csharp
using Avalonia.Input.TextInput;

var query = new TextBox();
TextInputOptions.SetReturnKeyType(query, TextInputReturnKeyType.Search);
```

ReturnKeyType 表达键盘动作提示，提交仍由应用明确的提交事件或按钮执行。输入法正在选择候选字时，Enter 完成组合输入；组合完成后的确认才触发搜索或保存。多行字段保留换行语义。

字段错误显示在对应输入项附近，首次提交失败将焦点移动到首个错误字段，并把它滚动到键盘上方。保存期间只禁用与该操作冲突的控件，其他可用导航与取消操作保持明确。

消息拥堵时，活动编辑绑定保留一个最新草稿，容量恢复后提交；保存先 Flush 编辑消息，确认接纳后再提交保存命令。过载、重试和提交结果分别展示，错误提示不反复抢占键盘焦点。

密码或其他平台定义的特殊输入，使用对应 TextInputOptions 和原生控件语义；剪贴板、建议词及自动填充行为按字段用途设置。

## 5. 导航、系统返回与浮层

### 5.1 导航模型

导航条目拥有独立实例 ID、路由参数和页面 Store。底部主要导航项各自维护页面栈；切换导航项时恢复它的栈、滚动状态与草稿。

| 操作 | 状态与呈现 |
|---|---|
| 打开详情 | 创建导航条目及 Store；单列显示详情，双列可更新详情区域 |
| 切换底部导航 | 切换当前栈，保留已缓存页面状态 |
| 返回上页 | 移除当前条目，按页面所有权释放 Store 或保留到明确缓存中 |
| 展示菜单、弹层或对话框 | 由浮层状态与原生呈现对象共同维护 |
| 外部链接 | 解析为已知路由数据，等待会话就绪后派发导航消息 |

页面与路由通过显式 switch 或工厂表创建，参数使用具体类型。状态保存的是路由数据，控件由页面工厂产生。

### 5.2 返回处理顺序

系统已处理的键盘收起由平台完成。应用收到返回请求后，依次处理最上层浮层、局部选择或编辑模式、当前页面导航栈。页面存在未提交更改时，导航状态进入确认状态，用户选择继续编辑或放弃后再提交导航变化。

根页面没有可处理的返回动作时，将请求留给平台默认行为。iOS 的页面返回使用导航操作，不将退到根页面映射为退出进程。

返回事件要求同步设置 Handled，而 Store 异步排队处理。因此先根据当前快照判断可处理性，再附带导航版本派发消息：

```csharp
using Avalonia.Interactivity;

public sealed record BackSnapshot(long Version, bool CanHandleBack);

public static void ConnectBack(
    TopLevel top,
    Func<BackSnapshot> readSnapshot,
    Action<long> dispatchBack,
    BindingScope scope)
{
    EventHandler<RoutedEventArgs> handler = (_, e) =>
    {
        if (e.Handled)
            return;

        BackSnapshot snapshot = readSnapshot();
        if (!snapshot.CanHandleBack)
            return;

        e.Handled = true;
        dispatchBack(snapshot.Version);
    };

    top.BackRequested += handler;
    scope.Add(new ActionDisposable(() => top.BackRequested -= handler));
}
```

应用将 dispatchBack 连接到 `BackRequested(expectedVersion)` 消息。Update 仅处理与当前导航版本一致的请求，导航或浮层变化后推进版本。连续点击携带的旧版本自然失效，确认操作也携带所属导航版本和页面 ID。

### 5.3 交互式返回

Android 预测性返回与 iOS 边缘返回可能包含开始、进度、取消和完成。转场进度由宿主或原生动画对象持有，完成后提交一次返回消息；取消则恢复原页面与焦点。

TopLevel.BackRequested 提供完成后的返回请求，不自动保证暴露交互进度。进度接入使用目标平台与当前宿主提供的公开回调，页面栈在用户确认完成前保持稳定。系统边缘手势的命中区域由宿主优先处理。

## 6. 触摸、滚动与常见移动交互

| 交互 | 实现方式 | 提交到 MVU 的内容 |
|---|---|---|
| 单击、双击、长按 | 原生事件或 GestureRecognizer，遵循平台时序与移动阈值 | 打开、选择、菜单等业务意图 |
| 滚动与惯性 | 原生 ScrollViewer / 列表 | 需要保存的滚动锚点或分页意图 |
| 下拉刷新 | 原生手势识别和刷新呈现，达到阈值后触发一次 | RefreshRequested |
| 滑动条目操作 | 条目局部位移与原生动画，操作区有明确按钮 | 删除、归档、撤销等消息 |
| 拖动排序 | 捕获当前指针，局部拖动反馈 | 拖动结束后的业务 ID 与目标位置 |
| 连续滑块或画布操作 | 原生连续反馈，按业务需要合并更新 | 进度更新与最终值 |

滚动与横向滑动在方向明确后确定手势拥有者；指针取消、捕获丢失或第二触点加入时结束当前手势，并恢复局部呈现。条目进入回收流程时同步清理手势状态。

用户操作产生的删除先以业务 ID 更新状态，服务结果通过消息确认或恢复；提供撤销时，保存恢复所需的业务数据和操作 ID。刷新期间保留已加载内容，刷新动画与请求 ID 对应。

滚动接近末尾时产生分页请求，Model 记录当前游标和加载标记以合并重复触发。网络返回按游标与请求 ID 合入列表，原生列表使用增量集合通知继续滚动。

## 7. 加载、错误与离线呈现

| 数据状态 | 界面行为 |
|---|---|
| 首次加载且没有内容 | 页面级进度或骨架内容，保持页面标题与导航可用 |
| 已有内容刷新 | 保留内容，在局部显示刷新状态 |
| 空结果 | 解释当前筛选或查询无结果，提供清除条件或重新操作入口 |
| 分页失败 | 列表尾部展示重试，保留已加载条目 |
| 表单提交失败 | 保留草稿，关联字段错误与重试动作 |
| 断网 | 显示缓存内容与状态，恢复连接后按业务规则刷新 |

错误反馈由对应操作状态驱动，页面重新附着只重现当前状态。短暂提示的消费记录由界面或明确的事件确认机制保存，避免每次 Model 更新都重复弹出提示。

## 8. 前后台、系统中断与进程恢复

### 8.1 原生生命周期连接

Avalonia 的 IActivatableLifetime 提供激活和停用事件。移动适配按 ActivationKind 区分前后台、文件和链接激活；生命周期连接由应用壳持有。

```csharp
using Avalonia.Controls.ApplicationLifetimes;

public static void ConnectActivation(
    Application app,
    Action<bool, DateTimeOffset> changed,
    BindingScope applicationScope)
{
    var lifetime = app.TryGetFeature(typeof(IActivatableLifetime))
        as IActivatableLifetime;
    if (lifetime is null)
        return;

    EventHandler<ActivatedEventArgs> activated = (_, e) =>
    {
        if (e.Kind == ActivationKind.Background)
            changed(true, DateTimeOffset.UtcNow);
    };
    EventHandler<ActivatedEventArgs> deactivated = (_, e) =>
    {
        if (e.Kind == ActivationKind.Background)
            changed(false, DateTimeOffset.UtcNow);
    };

    lifetime.Activated += activated;
    lifetime.Deactivated += deactivated;
    applicationScope.Add(new ActionDisposable(() =>
    {
        lifetime.Activated -= activated;
        lifetime.Deactivated -= deactivated;
    }));
}
```

changed 将宿主观察到的时间作为消息载荷传入 Update；时间读取发生在平台连接层。初次启动的活动状态由宿主初始化。新窗口或多 Scene 的宿主应按 Scene 管理活动范围，避免一个 Scene 停用时停止另一个仍可见的页面。

在核对的 Avalonia 12.2.1 实现中，Android 将主 Activity 的 OnStart / OnStop 转为前后台激活事件；iOS 使用进入后台与返回前台通知。系统选择器、权限提示和临时失焦可能有不同事件顺序，因此它们对应的业务操作身份由操作 ID 维护。

### 8.2 状态与任务规则

| 生命周期变化 | 处理方式 |
|---|---|
| 暂时失焦或系统浮层 | 保存当前交互上下文，原生控件处理焦点变化 |
| 进入后台 | 暂停可见性相关定时器和动画，取消页面拥有的可重试读取，调度已有草稿检查点 |
| 返回前台 | 恢复可见订阅，依据数据时间戳与会话版本刷新，恢复页面和草稿 |
| 提交请求期间进入后台 | 保存操作 ID，返回后查询结果；涉及重复提交的服务使用幂等键 |
| 页面永久关闭 | 释放视图作用域与该页面拥有的 Store |
| Activity / Scene 重建 | 宿主重新接入有效会话，控件按页面状态恢复 |
| 进程冷启动 | 读取检查点，验证格式与会话，创建新的 Store 和页面 |

后台通知不保证给应用足够时间完成任意 I/O。草稿在编辑过程中通过合并写入持续保存，进入后台时只补充最新检查点。操作是否完成以服务端或本地持久事务为依据。

进入后台与页面关闭首先撤销可见性资源的活动许可，再异步取消任务。取消但尚未退出的任务继续计入应用额度；返回前台时复用同一执行器额度，避免重复创建并发请求。关闭过程不在 UI 线程等待网络、日志或磁盘工作。

会话切换使用独立的会话标识，旧会话任务结果即使返回也由 Update 过滤。系统回收进程后，新的 Store 从 DTO 恢复业务数据，再重新加载外部资源。

## 9. AOT 兼容的恢复数据

恢复 DTO 保存路由参数、业务 ID、查询和已确认草稿等必要数据。它独立于控件树、运行任务和平台句柄，使用版本字段支持格式演进。

```csharp
using System.Text.Json;
using System.Text.Json.Serialization;

public sealed record MobileCheckpoint(
    int FormatVersion,
    Guid SessionId,
    long Revision,
    string Route,
    string Query,
    Guid? SelectedId,
    DateTimeOffset SavedAt);

[JsonSerializable(typeof(MobileCheckpoint))]
internal partial class MobileJsonContext : JsonSerializerContext { }

public sealed class CheckpointWriter(
    string path, Guid sessionId,
    long restoredRevision = -1, int restoredSlot = -1)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private long _lastWrittenRevision = restoredRevision;
    private int _lastSlot = restoredSlot;

    // 由应用检查点协调器的后台单消费者调用。
    public async Task SaveAsync(
        MobileCheckpoint checkpoint, CancellationToken ct)
    {
        if (checkpoint.SessionId != sessionId)
            throw new InvalidDataException("检查点会话不匹配。");

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (checkpoint.Revision <= _lastWrittenRevision)
                return;

            int nextSlot = _lastSlot == 0 ? 1 : 0;
            string destination = path + "." + nextSlot;
            string temporary = destination + ".tmp";
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(
                checkpoint, MobileJsonContext.Default.MobileCheckpoint);
            if (data.Length > 256 * 1024)
                throw new InvalidDataException("检查点超过恢复数据预算。");

            await using (var file = new FileStream(temporary, FileMode.Create,
                FileAccess.Write, FileShare.None, 16 * 1024,
                FileOptions.Asynchronous))
            {
                await file.WriteAsync(data, ct).ConfigureAwait(false);
                await file.FlushAsync(ct).ConfigureAwait(false);
                file.Flush(flushToDisk: true);
            }

            ct.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: true);
            _lastWrittenRevision = checkpoint.Revision;
            _lastSlot = nextSlot;
        }
        finally
        {
            _gate.Release();
        }
    }
}
```

path 由平台宿主提供，位于已建立的应用私有目录。检查点协调器只保留正在写入的快照和一个最新待写快照，在后台单消费者中调用 SaveAsync；SemaphoreSlim 防止并发写入，Revision 检查拒绝晚到的旧版本。

两个槽位交替写入，同目录临时文件完成刷新后替换下一槽位，再推进版本。读取时检查两个槽位的 FormatVersion、SessionId、Revision 与完整内容，选择最高有效版本，并把该版本和槽位传给新建 Writer。损坏槽位回退至另一有效槽位，临时文件由下次写入覆盖或启动清理。

序列化、刷新磁盘和文件替换都在后台单消费者执行。磁盘满或保存失败保留最新内存草稿并展示保存状态；只在用户重试、存储条件变化或有预算的恢复策略允许时再次写入。同步刷新仍受平台文件系统持久性约束，重要提交通过事务或服务端操作 ID 确认。

序列化使用编译期生成元数据，平台路径和文件服务通过构造参数接入。Android / iOS 的 AOT、裁剪、资源打包和系统权限由各自宿主配置，桌面 Native AOT 设置保留在桌面项目。

## 10. 权限、文件选择与外部返回

用户操作触发平台请求，应用服务负责权限和能力检查。拒绝、取消、成功分别形成明确结果消息，页面依据当前请求 ID 接纳结果。

文件选择通过平台提供的 IStorageFile 读取：

```csharp
using Avalonia.Platform.Storage;

var files = await top.StorageProvider.OpenFilePickerAsync(
    new FilePickerOpenOptions
    {
        Title = "选择附件",
        AllowMultiple = false
    });

if (files.Count > 0)
{
    await using var stream = await files[0].OpenReadAsync();
    await importService.ImportAsync(stream, cancellationToken);
}
```

选择器与权限弹窗属于系统界面，挂起期间保留操作上下文。读取使用平台授予的访问能力；需要长期使用的内容由应用服务保存到自己的存储，或按平台契约维护书签与授权。

外部链接和通知激活转换为具体路由数据，进入当前或新建的会话。链接解析与页面工厂使用静态已知类型，AOT 下继续保持调用路径可达。

## 11. 动效、可访问性与资源预算

进入、返回、弹层和键盘转场各自使用统一的方向与时序。交互式手势的视觉进度由原生动画跟随手指，完成后提交状态；取消则回到原位置。系统请求减少动态效果时，用短淡入淡出或直接状态切换表达相同结果。

页面打开后将辅助功能焦点放在标题或主要内容；弹层打开时焦点进入弹层，关闭后恢复到原触发控件或有效替代位置。图标按钮提供名称，表单错误与字段关联，加载状态提供可读文本。

触摸交互同时支持外接键盘和辅助访问。TalkBack / VoiceOver 的焦点不依赖只有视觉可见的装饰层，隐藏页面和离屏弹层按原生语义移出访问顺序。

移动资源预算分别观察首屏、触摸响应、内存、后台活动和电量相关工作。图片按实际显示尺寸解码，缓存按页面与应用生命周期分层管理；大列表分页加载，后台暂停持续动画与可见性订阅。

列表差异计算使用不可变快照在后台准备，集合通知与恢复提交按共享 UI 预算分批执行。动画帧、输入法和原生滚动保持各自调度；界面恢复失败时局限于所属区域，导航和有效草稿继续可用。

## 12. 行为契约

| 场景 | 预期行为 |
|---|---|
| 刘海、挖孔、底部手势区、横屏 | 内容留在可交互安全区域，背景按壳层规则延伸 |
| 软键盘开合与字号放大 | 当前字段和提交入口可达，列表保有有限视口 |
| 中文组合输入、候选字、连续编辑 | 光标与组合状态保持，旧回执不覆盖新输入 |
| 浮动 / 分离 / 硬件键盘 | 根据实际遮挡与可见性处理，原生滚动可到达字段 |
| 快速返回、返回确认、浮层叠加 | 按优先级处理，每个导航版本最多提交一次 |
| 预测性 / 边缘返回取消 | 页面栈、草稿和焦点保持原状态 |
| 列表滑动、长按、拖动与回收 | 手势拥有者明确，业务操作对应当前条目 ID |
| 系统选择器或权限界面返回 | 请求上下文保持，重复或过期结果被识别 |
| 后台与进程冷启动 | 页面与草稿按恢复规则重建，提交结果可核实 |
| 分屏、旋转、平板布局切换 | Store 和业务身份保持，布局适应可用空间 |
| TalkBack / VoiceOver 与大字体 | 主要操作可访问，阅读顺序与内容关系清楚 |
| AOT / Release 真机 | 输入、转场、资源与平台服务与设计一致 |

Android 和 iOS 分别记录设备、系统版本、目标 SDK、输入法、宿主与发布模式。桌面触摸模拟用于常规交互检查；系统键盘、预测性返回、权限与后台行为以对应设备结果为依据。

## 13. API 依据

以下源码链接固定到 Avalonia 12.2.1，用于核对公开接口与该版本的平台映射：

- [TopLevel：BackRequested、InputPane 与自动安全区域](https://github.com/AvaloniaUI/Avalonia/blob/12.2.1/src/Avalonia.Controls/TopLevel.cs)
- [IInsetsManager](https://github.com/AvaloniaUI/Avalonia/blob/12.2.1/src/Avalonia.Controls/Platform/IInsetsManager.cs)
- [InputPaneAwareDecorator](https://github.com/AvaloniaUI/Avalonia/blob/12.2.1/src/Avalonia.Controls/InputPaneAwareDecorator.cs)
- [IInputPane](https://github.com/AvaloniaUI/Avalonia/blob/12.2.1/src/Avalonia.Controls/Platform/IInputPane.cs)
- [TextInputOptions](https://github.com/AvaloniaUI/Avalonia/blob/12.2.1/src/Avalonia.Base/Input/TextInput/TextInputOptions.cs)
- [IActivatableLifetime](https://github.com/AvaloniaUI/Avalonia/blob/12.2.1/src/Avalonia.Controls/ApplicationLifetimes/IActivatableApplicationLifetime.cs)
- [Android Activity 生命周期与返回接入](https://github.com/AvaloniaUI/Avalonia/blob/12.2.1/src/Android/Avalonia.Android/AvaloniaActivity.cs)
- [iOS 激活与后台通知](https://github.com/AvaloniaUI/Avalonia/blob/12.2.1/src/iOS/Avalonia.iOS/AvaloniaAppDelegate.cs)
