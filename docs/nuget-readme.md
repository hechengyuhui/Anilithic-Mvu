# Anilithic.Mvu

Elm 风格、UI 框架无关的 MVU（Model–View–Update）运行时，以及 Avalonia 适配层。

当前为预览版本 **12.2.0-preview.1**，与 Avalonia **12.2.0** 对齐。

## 包

| 包 | 用途 |
|---|---|
| `Anilithic.Mvu` | Store、封闭消息、纯 Update、Transition、Effect 执行、取消/超时/额度、有界诊断 |
| `Anilithic.Mvu.Avalonia` | Avalonia Dispatcher 执行上下文、`MvuView`、属性/编辑绑定、按业务键的列表同步 |

## 安装

```xml
<PackageReference Include="Anilithic.Mvu" Version="12.2.0-preview.1" />
<PackageReference Include="Anilithic.Mvu.Avalonia" Version="12.2.0-preview.1" />
```

或：

```bash
dotnet add package Anilithic.Mvu.Avalonia --version 12.2.0-preview.1
```

预览包可能调整 API；升级前请查看仓库的变更说明。

## 特性

- 不可变 Model、封闭 Msg、纯 Update 与一次性 `EffectRequest`；
- 有界消息队列、单一 Drain 标记、队尾合并、终态预留位置；
- Effect 活动/待启动/已接纳额度、应用级 Supervisor、Latest/Serial 模式、超时与合作取消；
- 有界异步诊断、订阅异常隔离、错误边界代次恢复；
- 列表按业务键做差异并分片应用；单项移动/轮换只产生一个 Move；
- Native AOT / trimming 兼容，Avalonia 演示的自检 34/34、AOT 运行通过。

## 文档

- [架构与运行时契约](https://github.com/hechengyuhui/Anilithic-Mvu/blob/main/docs/architecture.md)
- [新增 UI 适配库](https://github.com/hechengyuhui/Anilithic-Mvu/blob/main/docs/adding-a-ui-adapter.md)
- [Agent 工具与控件演示](https://github.com/hechengyuhui/Anilithic-Mvu/blob/main/docs/agent-tools.md)
- [Native AOT 验证](https://github.com/hechengyuhui/Anilithic-Mvu/blob/main/docs/aot-verification.md)
- [稳定性与性能核对](https://github.com/hechengyuhui/Anilithic-Mvu/blob/main/docs/stability-performance-review.md)
- [NuGet 打包与版本策略](https://github.com/hechengyuhui/Anilithic-Mvu/blob/main/docs/packaging.md)

## 许可证

MIT
