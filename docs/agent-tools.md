# Agent 工具接入与控件演示

本文说明如何在 Debug 构建中接入上游 **Declarative.Avalonia.AgentTools**，以及如何用
`Anilithic.Mvu.ControlsDemo` 验证按钮、输入、列表、拖拽、无障碍动作、异步与错误边界等交互。

## 1. 定位与边界

AgentTools 是 Avalonia.Markup.Declarative 提供的**进程内 MCP 检查器**：Debug 构建时在回环地址启动
MCP 服务，把运行中的应用暴露给编码 Agent 或人工检查，包括：

| 能力 | 工具 |
|---|---|
| 截图与像素对比 | `screenshot_window` / `screenshot_control` / `screenshot_region` / `compare_screenshots` / `highlight` |
| 控件树与布局 | `get_visual_tree` / `get_layout` / `layout_audit` / `hit_test` |
| 属性与来源 | `get_properties` / `get_property_sources` / `get_data_context` / `find_text` |
| 交互驱动 | `tap` / `drag` / `pointer_*` / `pointer_wheel` / `pinch` / `invoke` / `click_at` / `set_window_size` / `set_theme` / `open_popup` |
| 验证 | `wait_for` / `wait_idle` / `get_errors` / `get_logs` / `get_render_stats` |

要求：

- **只在 Debug 引用**。MCP/Web 依赖（`ModelContextProtocol.AspNetCore`）不应进入 Release 依赖图。
- 服务只绑定 `127.0.0.1`，默认端口 `5599`。
- 它属于开发期工具，不参与框架分层；`Anilithic.Mvu` 与 `Anilithic.Mvu.Avalonia` 都不引用它。

## 2. 接入方式

`Anilithic.Mvu.ControlsDemo` 的接入（见 `samples/Anilithic.Mvu.ControlsDemo`）：

```xml
<!-- 只在 Debug 配置引用 AgentTools -->
<ItemGroup Condition="'$(Configuration)' == 'Debug'">
  <PackageReference Include="Declarative.Avalonia.AgentTools" />
</ItemGroup>
```

```csharp
public static AppBuilder BuildAvaloniaApp()
{
    AppBuilder builder = AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .WithInterFont()
        .LogToTrace();

#if DEBUG
    builder = builder.UseAgentInspector(options =>
    {
        options.Port = 5599;
        options.EnableInteraction = true;    // 允许 tap/drag/invoke 等 tier-2 工具
        options.EnableSourceTagging = true;  // 让 get_source 指向 .Name(...) 的源码行
        options.CaptureLogs = true;
        options.CaptureConsole = true;
    });
#endif

    return builder;
}
```

连接状态通过 `AgentConnectionMonitor` 反馈到窗口标题和底部状态栏，便于区分“有人在驱动”与静态界面：

```csharp
#if DEBUG
AgentConnectionMonitor.StatusChanged += (_, e) =>
{
    window.Title = e.IsConnected ? "🟢 Agent 已连接 · Anilithic.Mvu 控件演示" : "Anilithic.Mvu 控件演示";
    view.SetAgentStatus(e.IsConnected ? $"Agent 工具：已连接（请求 {e.RequestCount}）" : "Agent 工具：等待 MCP 客户端");
};
#endif
```

Debug 构建还会把框架故障写入 `Console.Error` 与 `agent-tools.log`：前者进入 AgentTools 的日志缓冲
（`get_logs`），后者便于在 IDE 外排查启动问题。

## 3. 连接 MCP 客户端

服务地址固定为 `http://127.0.0.1:5599`（streamable HTTP）。

**Claude Code**（项目根 `.mcp.json` 或命令行）：

```json
{
  "mcpServers": {
    "avalonia-agent-inspector": { "type": "http", "url": "http://127.0.0.1:5599" }
  }
}
```

**opencode**：

```json
{
  "mcp": {
    "avalonia-agent-inspector": { "type": "remote", "url": "http://127.0.0.1:5599", "enabled": true }
  }
}
```

**Codex**（`~/.codex/config.toml`）：

```toml
[mcp_servers.avalonia-agent-inspector]
url = "http://127.0.0.1:5599"

[features]
experimental_use_rmcp_client = true
```

未使用 MCP 客户端时，仓库自带两个 PowerShell 脚本可直接验证：

```powershell
# 通用 MCP 客户端：initialize + tools/list + tools/call
powershell -ExecutionPolicy Bypass -File scripts/mcp-probe.ps1   # 作为库载入
# 完整交互回归（56 项检查，需要先启动 Demo）
powershell -ExecutionPolicy Bypass -File scripts/demo-agent-check.ps1
```

> 脚本为 UTF-8 with BOM，兼容 Windows PowerShell 5.1。若手工用 `Invoke-Expression` 载入，请按 UTF-8 读取文件。

## 4. 控件演示

```powershell
dotnet run --project samples/Anilithic.Mvu.ControlsDemo
```

| 标签页 | 控件与交互 | 主要验证工具 |
|---|---|---|
| 基础交互 | 计数按钮、勾选、滑块、版本化文本编辑（回车提交）、下拉、单选 | `invoke` / `tap` / `drag` / `set` / `key` / `select_item` / `get_properties` |
| 列表与选择 | 稳定 ItemsSource、按业务键增删移动、重命名、业务选中、Expander、Popup | `tap` / `invoke` / `open_popup` / `screenshot_control` |
| 指针与手势 | Canvas 拖动块（指针捕获）、双击目标、ScrollViewer | `drag` / `pointer_press` / `tap count=2` / `pointer_wheel` / `scroll_by` |
| 异步与容错 | Latest Effect、请求号过滤、超时、业务失败、局部错误边界、运行时异常 | `invoke` / `wait_for` / `get_errors` / `get_logs` |
| 布局与响应 | 模型驱动列宽、区域可见性、WrapPanel、窗口缩放 | `get_layout` / `layout_audit` / `set_window_size` |

演示页用 MVU 管理全部业务状态；`重置演示` 按钮把状态恢复为初始值（并推进编辑字段版本，使控件同步清空），
便于重复执行回归脚本。

截图（900×702，深色主题）：

| 标签页 | 截图 |
|---|---|
| 基础交互 | ![基础交互](images/01-basic.png) |
| 列表与选择 | ![列表与选择](images/02-list.png) |
| 指针与手势 | ![指针与手势](images/03-pointer.png) |
| 异步与容错 | ![异步与容错](images/04-work.png) |
| 布局与响应 | ![布局与响应](images/05-layout.png) |
| 浅色主题 | ![浅色主题](images/06-light.png) |

## 5. 回归脚本覆盖的 56 项检查

`scripts/demo-agent-check.ps1` 的顺序：

1. 握手、40 个工具、`get_app_info`、`get_errors` 为空、控件树含命名控件、`list_components`、`get_source`、`layout_audit` 干净。
2. 重置基线。
3. 按钮 `invoke` 与真实 `tap` 各加一；勾选 → 控件状态与模型状态；文本框 `set` + `focus` + `key Enter`；下拉 `select_item`；单选真实 `tap`；滑块 `drag`。
4. 列表：追加、点选（业务键）、重命名、删除、轮换；Expander 展开；Popup 打开/截图/关闭。
5. 指针：拖动块释放手势、双击计数、滚轮改变 `ScrollViewer.Offset`。
6. 异步：加载中的状态、成功终态、超时终态、业务失败、错误边界自动恢复一次后 `Failed`、失败绑定保留最后值、用户重试恢复、真实 `tap` 触发的运行时异常进入 `get_errors`、进程存活。
7. 布局：模型驱动列宽、窗口缩放、隐藏区域标记、恢复尺寸。
8. 主题切换 + 截图像素对比、`highlight`、`wait_for`、`find_text`、`get_property_sources`、`get_render_stats`、`list_screenshots`、`get_logs`、`get_data_context`。

通过标准：`Checks: 56  passed: 56  failed: 0`，退出码 0。

## 6. 工作流建议

```text
dotnet watch --project samples/Anilithic.Mvu.ControlsDemo
    ↓  改代码并热重载
get_app_info → get_visual_tree / find_text → get_layout / screenshot_control
    ↓
invoke / tap / drag / set / key     （驱动真实控件）
    ↓
wait_idle → screenshot_window（或 compare_screenshots）→ layout_audit / get_errors
```

## 7. 已知限制与环境说明

- **无人值守会话中的 Flyout**：窗口未真正获得系统焦点时，Flyout 会在打开后立即 light-dismiss。演示因此使用
  受模型状态驱动的 `Popup`（`IsLightDismissEnabled = false`），`open_popup` 也能稳定打开并截图。
- **`get_data_context` / `set_view_model`**：MVU 页面不使用 `DataContext`，这两个工具会报告
  `DataContext is null`。这是设计预期；页面状态由 `Store` 持有，用 `get_properties`、`get_visual_tree`
  或真实输入验证。
- **`layout_audit` 的 `text-clipped` 误报**：该检查用 `DesiredSize` 与排布尺寸比较，而 `DesiredSize` 含
  `Margin`，带外边距的 `TextBlock`/`TextBox` 会被误报。演示用 `StackPanel.Spacing` 替代文本外边距，使默认布局审计为
  “No layout anomalies found”。
- **截图坐标**：统一使用窗口客户区绝对 DIP（96 DPI），与 `get_visual_tree` 的 `abs`/`center`、
  `tap`/`drag`/`hit_test` 一致；系统缩放在截图中已折算。
- **运行时异常捕获**：只有真正进入 UI 调度器的异常才会进入 `get_errors`。`invoke`（UI Automation）会把
  事件处理器异常作为工具错误直接返回，因此演示用真实 `tap` 触发；Debug 下的全局处理器让进程继续存活。
- **AOT / Release 不含 AgentTools**：MCP 栈只在 Debug 引用。Native AOT 产物用
  `--self-check`（34 项进程内交互检查）验证，见 [Native AOT 验证](aot-verification.md)。
- **`EnableInteraction = true` 是远程控制面**：只在开发机使用，配合回环端口与 Debug 条件。
