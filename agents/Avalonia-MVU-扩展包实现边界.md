# 扩展包集成约定

完整设计见 [开发设计文档](Avalonia-MVU-扩展框架开发文档.md)。

以 **C# 15 / .NET 11** 为基准，使用原版 Avalonia.Markup.Declarative，通过公开接口、受保护生命周期钩子和独立扩展方法连接业务状态与原生界面。

| 接入点 | 连接方式 |
|---|---|
| 状态运行时 | Core 通过普通泛型数据和委托表达 Model、Msg、Update、Transition 与 Effect |
| 执行上下文 | Avalonia Dispatcher 提供 TryPost 与停用通知，消息、列表与恢复共享 UI 工作预算 |
| 属性 | 明确的 AvaloniaProperty 或 CLR setter 接收状态投影 |
| 输入 | 原生编辑通知转换为消息，程序写回使用值比较和重入标记 |
| 列表 | 稳定通知集合承载按业务键计算的删除、移动、插入和替换 |
| 回收 | 条目 DataContext 变化时释放旧作用域并连接新条目 |
| 视图 | ViewBase 的 Lazy 构造、Build、OnBeforeReload 与 Attach/Detach 对接 BindingScope |
| 动画 | Transitions、Animation、Composition 处理原生帧，作用域管理显式动画资源 |
| 平台服务 | 应用传入服务或委托，Effect 执行平台操作并派发结果 |
| 移动交互 | 应用壳接入安全区域、InputPane 和返回事件，页面按导航 ID 保留业务状态 |
| 移动生命周期 | 激活消息管理可见性资源，版本化检查点支持进程恢复 |
| 开发检查 | 开发配置引用上游 AgentTools，检查截图、控件树和交互行为 |
| AOT 与裁剪 | 库声明 IsAotCompatible，宿主配置原生发布；Type 适配传递成员保留要求，JSON 使用源生成元数据 |
| 容错与流畅度 | 有界消息接纳、预留操作终态、应用级任务额度、局部恢复次数和异步诊断 |

自有类型使用独立命名空间与程序集。上游包、控件和扩展方法按原有契约调用；SDK、源生成器、Native AOT 与各平台组合记录具体版本和验证结果。

配置和适配代码见[代码示例、性能与 AOT](Avalonia-MVU-代码示例与AOT.md)。

Android / iOS 布局与交互代码见[移动端交互与界面设计](Avalonia-MVU-移动端交互与设计.md)。

过载、取消、超时和恢复规则见[容错与流畅度设计](Avalonia-MVU-容错与流畅度设计.md)。
