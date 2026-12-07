# Avalonia MVU 扩展框架

技术基准：**C# 15 / .NET 11、原版 Avalonia.Markup.Declarative 12.x、独立扩展包。**

[开发设计文档](Avalonia-MVU-扩展框架开发文档.md)描述架构、接口与运行行为：不可变 Model、封闭 Msg、纯 Update 和 Effect 构成 Elm 风格状态转换，强类型属性绑定与按业务键集合同步连接已有原生控件。

Avalonia 负责控件生命周期、列表虚拟化与回收、焦点和输入法、滚动及动画帧。框架提供 Store、绑定、集合投影和资源作用域；应用负责业务、页面组织与平台服务。

[模块职责摘要](Avalonia-MVU-框架实施范围.md) · [集成约定摘要](Avalonia-MVU-扩展包实现边界.md)

[代码示例、性能与 AOT](Avalonia-MVU-代码示例与AOT.md)包含搜索状态机、异步请求、属性与编辑绑定、集合差异计算、回收模板、资源释放及原生发布配置。

[移动端交互与界面设计](Avalonia-MVU-移动端交互与设计.md)包含小屏和平板布局、安全区域、软键盘、返回导航、触摸、前后台恢复、可访问性，以及对应的 Android / iOS 接入代码。

[容错与交互流畅度设计](Avalonia-MVU-容错与流畅度设计.md)定义消息容量、终态预留、任务并发、局部恢复与重试预算，以及后台检查点和诊断隔离。

当前内容为开发设计。实现进度、构建与运行说明见根 [README](../README.md)：`src/Anilithic.Mvu` 与 `src/Anilithic.Mvu.Avalonia` 已实现核心运行时与 Avalonia 适配，C# 15 / .NET 11 与上游生成器、Native AOT 和各平台的兼容性按设计文档中的行为契约分别记录实际结果。

历史调研与验证记录：

- [生态调研](Avalonia-12-MVU-调研.md)
- [低反射调研](Avalonia-12-MVU-低反射选型.md)
- [多端与自维护调研](Avalonia-12-MVU-桌面移动端与自维护方案.md)
- [历史发布日志](调研验证/)

历史记录提供调研依据，当前架构与接口约定以开发设计文档为准。
