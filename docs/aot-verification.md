# Native AOT 验证

本文记录 `Anilithic.Mvu.ControlsDemo` 在 **Native AOT** 发布产物中的验证方式与结果。

## 1. 验证目标

- 框架在**无动态代码**（`RuntimeFeature.IsDynamicCodeSupported == false`）环境下可用：
  Store 消息处理、属性/编辑绑定、列表按业务键同步、Effect 与超时、局部错误边界、主题与布局。
- 演示宿主（Release）不依赖 AgentTools/MCP；开发检查器只在 Debug 引用。
- 发布产物通过裁剪与 AOT 分析，没有 IL2xxx/IL3xxx 告警。

## 2. 发布配置

演示项目的 Release 配置（[Anilithic.Mvu.ControlsDemo.csproj](../samples/Anilithic.Mvu.ControlsDemo/Anilithic.Mvu.ControlsDemo.csproj)）：

```xml
<PropertyGroup Condition="'$(Configuration)' == 'Release'">
  <PublishAot>true</PublishAot>
  <PublishTrimmed>true</PublishTrimmed>
  <SelfContained>true</SelfContained>
  <TrimmerSingleWarn>false</TrimmerSingleWarn>
</PropertyGroup>
```

两个运行时库声明 `IsAotCompatible`（启用裁剪、AOT 与单文件分析），属性访问全部为显式 `AvaloniaProperty` 与泛型委托，没有反射式绑定。

### 前置条件

- .NET SDK 11（仓库 `global.json` 固定 11.0.100）。
- Visual Studio 2026 / Build Tools，包含 **MSVC x64 工具链**与 **Windows SDK**。
- 目标 RID 对应平台工具链（本机为 `win-x64`）。

## 3. 验证方式

由于 Release 不包含 AgentTools（MCP 检查器），AOT 产物用**进程内自检模式**验证交互，
再用普通启动 + 截图验证真实窗口渲染：

```powershell
# 发布 + 34 项自检 + GUI 冒烟 + 截图（退出码 0 表示通过）
powershell -ExecutionPolicy Bypass -File scripts/aot-verify.ps1

# 仅重跑已发布产物
powershell -ExecutionPolicy Bypass -File scripts/aot-verify.ps1 -SkipPublish
```

也可以手工执行：

```powershell
dotnet publish samples/Anilithic.Mvu.ControlsDemo -c Release -r win-x64 --self-contained
samples\Anilithic.Mvu.ControlsDemo\bin\Release\net11.0\win-x64\publish\Anilithic.Mvu.ControlsDemo.exe --self-check
```

`--self-check` 在真实 Avalonia 平台上构建 `DemoView`（窗口位于屏幕外），逐项驱动控件并断言：

| 区域 | 检查 |
|---|---|
| 基础控件 | 计数按钮、勾选、文本框编辑与回车提交、下拉、单选、滑块 |
| 列表 | 追加、按业务键选中、重命名、删除、轮换、Expander、Popup |
| 指针状态 | 拖动状态投影、双击计数 |
| 异步 | 加载中状态、成功终态、超时终态、业务失败 |
| 容错 | 边界自动恢复一次后 `Failed`、失败绑定保留最后值、用户重试恢复 |
| 布局 | 模型驱动列宽、隐藏区域 |
| 渲染 | 主题切换、`RenderTargetBitmap` + PNG 编码（Skia） |

自检结束时打印 `Checks: N passed: N failed: 0` 并以退出码表示结果。

## 4. 实测结果（2026-12-07，win-x64）

```text
dotnet publish ... -c Release -r win-x64 --self-contained
  → 0 warnings / 0 errors（无 IL2xxx / IL3xxx 诊断）

Anilithic.Mvu.ControlsDemo.exe --self-check
  Runtime: .NET 11.0.0
  Dynamic code supported: False
  Checks: 34  passed: 34  failed: 0

GUI 启动：进程存活、主窗口标题 “Anilithic.Mvu 控件演示”、PrintWindow 截图成功
```

产物规模：

| 项 | 大小 |
|---|---|
| 原生可执行文件 | 19.65 MB |
| publish 目录（不含 PDB） | 37.75 MB |
| publish 目录合计 | 207.89 MB（含 SkiaSharp / HarfBuzz / 演示与库的 PDB 调试符号） |
| 运行时依赖 | `libSkiaSharp.dll`、`av_libglesv2.dll`、`libHarfBuzzSharp.dll` 等原生库 |

AOT 运行截图（`scripts/aot-verify.ps1` 同时把 GUI 截图保存到 `artifacts/aot/<rid>-gui.png`）：

![Native AOT 运行截图](images/07-aot.png)

## 5. 为 AOT 做的调整

- **列表回收模板**：原实现用 `new Binding("Title")` 反射绑定条目文本；改为在
  `DataContextChanged` 中读取当前条目并写 `TextBlock.Text`，既符合回收语义，也不依赖反射与成员保留。
- **Expander 状态同步**：只订阅 `Expanded/Collapsed` 会漏掉程序化设置；改为监听
  `IsExpandedProperty` 的属性变化并回写模型，用户操作与程序设置行为一致。
- **自检入口**：`Program.Main` 增加 `--self-check`，不创建 AgentTools 检查器，可在 Debug 与 Release AOT
  产物中复用同一套断言。

## 6. 限制与后续

- 本轮只验证 `win-x64`。`win-arm64`、`linux-x64`、`macos-arm64` 需要对应工具链，按设计文档的兼容性表分别记录。
- Release 不含 AgentTools：AOT 产物不能连接 MCP 检查器；交互验证通过 `--self-check` 完成，
  开发期交互验证仍使用 Debug 构建（见 [Agent 工具与控件演示](agent-tools.md)）。
- publish 目录包含 PDB 调试符号；发布正式产品时可裁剪 PDB，或配置 `DebugType`/`DebugSymbols`。
- 未启用 `ILLinkTreatWarningsAsErrors`：本轮分析无告警，保持可见即可；如需把裁剪诊断作为门禁，可在宿主项目打开。
