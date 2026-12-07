#Requires -Version 5.1
<#
.SYNOPSIS
    Drives the ControlsDemo through AgentTools and verifies every interaction end to end.

.DESCRIPTION
    Connects to the in-process MCP inspector (Debug build of Anilithic.Mvu.ControlsDemo),
    exercises buttons, checkboxes, text input, combo boxes, radio buttons, sliders, lists,
    popups, pointer drag, double click, wheel scrolling, async effects, timeouts, business
    failures, the local error boundary, runtime error capture, layout changes, window resize,
    theme switching, screenshots, highlight and inspection tools.

    Requires a freshly started demo:
        dotnet run --project samples/Anilithic.Mvu.ControlsDemo

    Exit code is 0 when every check passes, 1 otherwise.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts/demo-agent-check.ps1
#>

[CmdletBinding()]
param(
    [string]$Endpoint = "http://127.0.0.1:5599",
    [string]$Artifacts = "artifacts/agent-probe"
)

$ErrorActionPreference = "Stop"

$script:passed = 0
$script:failed = 0

$probePath = Join-Path $PSScriptRoot "mcp-probe.ps1"
Invoke-Expression ([System.IO.File]::ReadAllText($probePath, [System.Text.Encoding]::UTF8))

function Pass([string]$name) {
    $script:passed++
    Write-Host ("PASS  " + $name) -ForegroundColor Green
}

function Fail([string]$name, [string]$detail) {
    $script:failed++
    Write-Host ("FAIL  " + $name + "  ::  " + $detail) -ForegroundColor Red
}

function Check([string]$name, [bool]$condition, [string]$detail) {
    if ($condition) { Pass $name } else { Fail $name $detail }
}

function ToolText([string]$tool, [hashtable]$toolArgs) {
    return (Invoke-McpTool -Name $tool -Arguments $toolArgs -OutDir $Artifacts).Text
}

function Get-Text([string]$selector) {
    $output = ToolText "get_properties" @{ selector = $selector; properties = "Text" }
    $line = $output -split "`n" | Where-Object { $_ -match "^\s*Text = " } | Select-Object -First 1
    if (-not $line) { return "" }
    return ($line -replace "^\s*Text = ", "").Trim().Trim("'")
}

function Get-Int([string]$selector) {
    $text = Get-Text $selector
    $match = [regex]::Match($text, "-?\d+")
    if (-not $match.Success) { return $null }
    return [int]$match.Value
}

function Get-Center([string]$selector) {
    $layout = ToolText "get_layout" @{ selector = $selector }
    $match = [regex]::Match($layout, "Window-rel:\s*\[x=(-?[\d.]+) y=(-?[\d.]+) w=(-?[\d.]+) h=(-?[\d.]+)\]")
    if (-not $match.Success) { throw "No Window-rel bounds for '$selector'." }
    return @{
        x = [double]$match.Groups[1].Value + [double]$match.Groups[3].Value / 2
        y = [double]$match.Groups[2].Value + [double]$match.Groups[4].Value / 2
    }
}

function Get-Bounds([string]$selector) {
    $layout = ToolText "get_layout" @{ selector = $selector }
    $match = [regex]::Match($layout, "Window-rel:\s*\[x=(-?[\d.]+) y=(-?[\d.]+) w=(-?[\d.]+) h=(-?[\d.]+)\]")
    if (-not $match.Success) { throw "No Window-rel bounds for '$selector'." }
    return @{
        x = [double]$match.Groups[1].Value
        y = [double]$match.Groups[2].Value
        w = [double]$match.Groups[3].Value
        h = [double]$match.Groups[4].Value
    }
}

function Select-Tab([string]$header) {
    $result = ToolText "invoke" @{ name = $header; action = "select" }
    ToolText "wait_idle" @{} | Out-Null
    Start-Sleep -Milliseconds 250
    return $result
}

Write-Host "Connecting to $Endpoint ..."
$init = New-McpSession -Endpoint $Endpoint
$tools = Get-McpTools
Write-Host ("Connected: " + $init.result.serverInfo.name + " (" + $tools.Count + " tools)")

# ── 1. startup and read-only inspection ──────────────────────────────────────
$info = ToolText "get_app_info" @{}
Check "app info reports the demo window" ($info -like "*控件演示*") $info
Check "interaction tier is enabled" ($info -like "*Interaction tier (invoke etc.): enabled*") $info

$errors = ToolText "get_errors" @{}
Check "no diagnostics at startup" ($errors -like "*No diagnostics recorded*") $errors

$tree = ToolText "get_visual_tree" @{ maxDepth = 20 }
Check "visual tree exposes named controls" (($tree -like "*#incrementButton*") -and ($tree -like "*#countText*")) "tree missing named controls"

# Deterministic baseline: the demo reset button restores the initial model.
$null = ToolText "invoke" @{ name = "resetDemoButton"; action = "invoke" }
Start-Sleep -Milliseconds 300
$resetCount = Get-Int "countText"
Check "reset restores the initial model" ($resetCount -eq 0) "count is $resetCount"

$components = ToolText "list_components" @{}
Check "component tracking finds DemoView" ($components -like "*DemoView*") $components

$source = ToolText "get_source" @{ selector = "incrementButton" }
Check "get_source maps to DemoView" ($source -like "*Owning component: Anilithic.Mvu.ControlsDemo.DemoView*") $source

$audit = ToolText "layout_audit" @{}
Check "layout audit is clean on the default tab" ($audit -like "*No layout anomalies found*") $audit

# ── 2. basic controls ───────────────────────────────────────────────────────
$before = Get-Int "countText"
$null = ToolText "invoke" @{ name = "incrementButton"; action = "invoke" }
Start-Sleep -Milliseconds 150
$afterInvoke = Get-Int "countText"
Check "button invoke increments the model" ($afterInvoke -eq ($before + 1)) "was $before, now $afterInvoke"

$center = Get-Center "incrementButton"
$null = ToolText "tap" @{ x = $center.x; y = $center.y }
Start-Sleep -Milliseconds 150
$afterTap = Get-Int "countText"
Check "real pointer tap drives the same button" ($afterTap -eq ($afterInvoke + 1)) "was $afterInvoke, now $afterTap"

$null = ToolText "invoke" @{ name = "toggleCheck"; action = "toggle" }
Start-Sleep -Milliseconds 150
$checkState = ToolText "get_properties" @{ selector = "toggleCheck"; properties = "IsChecked" }
Check "checkbox toggle updates the control" ($checkState -like "*IsChecked = True*") $checkState
$status = Get-Text "statusText"
Check "checkbox change reaches the model" ($status -like "*勾选*") $status

$null = ToolText "invoke" @{ name = "nameInput"; action = "set"; value = "Alice" }
Start-Sleep -Milliseconds 150
$echo = Get-Text "nameEcho"
Check "textbox edit flows into the model" ($echo -like "*Alice*") $echo

$null = ToolText "invoke" @{ name = "nameInput"; action = "focus" }
$null = ToolText "invoke" @{ name = "nameInput"; action = "key"; value = "Enter" }
Start-Sleep -Milliseconds 200
$status = Get-Text "statusText"
Check "Enter key dispatches the commit message" ($status -like "*回车提交：Alice*") $status

$null = ToolText "invoke" @{ name = "colorCombo"; action = "select_item"; value = "蓝" }
Start-Sleep -Milliseconds 150
$color = Get-Text "colorText"
Check "combo box selection updates the model" ($color -like "*蓝*") $color

$radio = Get-Center "modeStrict"
$null = ToolText "tap" @{ x = $radio.x; y = $radio.y }
Start-Sleep -Milliseconds 150
$mode = Get-Text "modeText"
Check "radio button tap switches the mode" ($mode -like "*严格*") $mode

$slider = Get-Bounds "volumeSlider"
$null = ToolText "drag" @{
    x1 = $slider.x + $slider.w * 0.2
    y1 = $slider.y + $slider.h / 2
    x2 = $slider.x + $slider.w * 0.85
    y2 = $slider.y + $slider.h / 2
    steps = 10
}
Start-Sleep -Milliseconds 200
$volumeText = Get-Text "volumeText"
$volume = 0
if ($volumeText -match "(\d+)") { $volume = [int]$Matches[1] }
Check "slider drag changes the model volume" ($volume -gt 60) $volumeText

# ── 3. list, expander and popup ──────────────────────────────────────────────
$null = Select-Tab "列表与选择"
$listBefore = Get-Int "listCountText"
$null = ToolText "invoke" @{ name = "addItemButton"; action = "invoke" }
Start-Sleep -Milliseconds 200
$listAfter = Get-Int "listCountText"
Check "list add appends an item" ($listAfter -eq ($listBefore + 1)) "was $listBefore, now $listAfter"

$listBounds = Get-Bounds "itemsList"
$null = ToolText "tap" @{ x = $listBounds.x + 60; y = $listBounds.y + 24 }
Start-Sleep -Milliseconds 200
$selected = Get-Text "selectedText"
Check "tapping a list item selects it by business key" ($selected -like "*选中：*") $selected

$null = ToolText "invoke" @{ name = "renameButton"; action = "invoke" }
Start-Sleep -Milliseconds 200
$firstTitle = Get-Text "firstTitleText"
Check "renaming the selected item updates the snapshot" ($firstTitle -like "*重命名条目*") $firstTitle

$null = ToolText "invoke" @{ name = "removeItemButton"; action = "invoke" }
Start-Sleep -Milliseconds 200
$listAfterRemove = Get-Int "listCountText"
Check "removing the selected item shrinks the list" ($listAfterRemove -eq ($listAfter - 1)) "was $listAfter, now $listAfterRemove"

$null = ToolText "invoke" @{ name = "shuffleButton"; action = "invoke" }
Start-Sleep -Milliseconds 200
$listAfterShuffle = Get-Int "listCountText"
Check "rotating keeps the item count" ($listAfterShuffle -eq $listAfterRemove) "was $listAfterRemove, now $listAfterShuffle"

$null = ToolText "invoke" @{ name = "advancedExpander"; action = "expand" }
Start-Sleep -Milliseconds 200
$expander = ToolText "get_properties" @{ selector = "advancedExpander"; properties = "IsExpanded" }
Check "expander expands" ($expander -like "*IsExpanded = True*") $expander

$null = ToolText "invoke" @{ name = "popupButton"; action = "invoke" }
Start-Sleep -Milliseconds 250
$popupInfo = ToolText "get_app_info" @{}
Check "popup opens through model state" ($popupInfo -like "*Open popups: 1*") $popupInfo
$popupShot = Invoke-McpTool -Name "screenshot_control" -Arguments @{ name = "popupContent" } -OutDir $Artifacts
Check "popup content is captured" ($popupShot.ImagePaths.Count -ge 1) "no popup image"
$null = ToolText "invoke" @{ name = "popupButton"; action = "invoke" }
Start-Sleep -Milliseconds 200
$popupClosed = ToolText "get_app_info" @{}
Check "popup closes through model state" ($popupClosed -like "*Open popups: 0*") $popupClosed

# ── 4. pointer, gestures and scrolling ──────────────────────────────────────
$null = Select-Tab "指针与手势"
Start-Sleep -Milliseconds 200
$pad = Get-Bounds "dragPad"
$null = ToolText "drag" @{
    x1 = $pad.x + $pad.w / 2
    y1 = $pad.y + $pad.h / 2
    x2 = $pad.x + $pad.w / 2 + 120
    y2 = $pad.y + $pad.h / 2 + 50
    steps = 10
}
Start-Sleep -Milliseconds 250
$dragText = Get-Text "dragText"
Check "drag pad records the release gesture" ($dragText -like "*释放*") $dragText

$doubleTarget = Get-Center "doubleClickTarget"
$null = ToolText "tap" @{ x = $doubleTarget.x; y = $doubleTarget.y; count = 2 }
Start-Sleep -Milliseconds 250
$doubleText = Get-Text "doubleClickText"
Check "double click is detected" ($doubleText -like "*双击次数：1*") $doubleText

$scroll = Get-Bounds "scrollArea"
$null = ToolText "pointer_wheel" @{ x = $scroll.x + $scroll.w / 2; y = $scroll.y + $scroll.h / 2; dy = -3 }
Start-Sleep -Milliseconds 250
$offset = ToolText "get_properties" @{ selector = "scrollArea"; properties = "Offset" }
Check "wheel scrolls the native ScrollViewer" ($offset -notlike "*Offset = '0, 0'*") $offset

# ── 5. async effects, failures and the local error boundary ─────────────────
$null = Select-Tab "异步与容错"
$null = ToolText "invoke" @{ name = "loadButton"; action = "invoke" }
$loading = Get-Text "loadingText"
Check "effect starts in loading state" ($loading -like "*加载中*") $loading
Start-Sleep -Milliseconds 1300
$result = Get-Text "workResultText"
Check "async effect publishes its terminal message" ($result -like "*完成*") $result

$null = ToolText "invoke" @{ name = "slowLoadButton"; action = "invoke" }
Start-Sleep -Milliseconds 1100
$timeoutText = Get-Text "errorText"
Check "timeout publishes a Timeout terminal" ($timeoutText -like "*Timeout*") $timeoutText

$null = ToolText "invoke" @{ name = "failButton"; action = "invoke" }
Start-Sleep -Milliseconds 200
$businessError = Get-Text "errorText"
Check "business failure is rendered" ($businessError -like "*演示业务失败*") $businessError

$null = ToolText "invoke" @{ name = "breakBindingCheck"; action = "toggle" }
Start-Sleep -Milliseconds 500
$boundaryState = Get-Text "boundaryStateText"
Check "error boundary stops after one recovery" ($boundaryState -like "*Failed*") $boundaryState
$boundValue = Get-Text "boundValueText"
Check "failed binding keeps its last value" ($boundValue -like "*就绪*") $boundValue

$null = ToolText "invoke" @{ name = "retryBoundaryButton"; action = "invoke" }
Start-Sleep -Milliseconds 600
$recovered = Get-Text "boundaryStateText"
Check "user retry recovers the boundary" ($recovered -like "*Healthy*") $recovered
$recoveredValue = Get-Text "boundValueText"
Check "recovered binding reads the latest model" ($recoveredValue -like "*就绪*") $recoveredValue

$throwCenter = Get-Center "throwButton"
$null = ToolText "tap" @{ x = $throwCenter.x; y = $throwCenter.y }
Start-Sleep -Milliseconds 500
$errors = ToolText "get_errors" @{}
Check "runtime exception is captured by get_errors" ($errors -like "*事件处理器中的运行时异常*") $errors
$alive = ToolText "get_app_info" @{}
Check "demo survives the unhandled exception" ($alive -like "*控件演示*") $alive

# ── 6. layout, resize and the layout audit ─────────────────────────────────
$null = Select-Tab "布局与响应"
$leftBefore = Get-Bounds "layoutLeft"
$null = ToolText "invoke" @{ name = "widenButton"; action = "invoke" }
Start-Sleep -Milliseconds 250
$leftAfter = Get-Bounds "layoutLeft"
Check "widen button changes the model-driven width" ([Math]::Abs($leftAfter.w - ($leftBefore.w + 60)) -lt 1) "was $($leftBefore.w), now $($leftAfter.w)"

$null = ToolText "set_window_size" @{ width = 760; height = 620 }
Start-Sleep -Milliseconds 400
$resized = ToolText "get_app_info" @{}
Check "window resize reaches the client area" ($resized -like "*760x620*") $resized

$null = ToolText "invoke" @{ name = "toggleDetailsButton"; action = "invoke" }
Start-Sleep -Milliseconds 250
$details = ToolText "get_layout" @{ selector = "layoutRight" }
Check "hidden region reports the hidden flag" ($details -like "*IsVisible=False*") $details

$null = ToolText "set_window_size" @{ width = 1000; height = 780 }
Start-Sleep -Milliseconds 400
$restored = ToolText "get_app_info" @{}
Check "window size is restored" ($restored -like "*1000x780*") $restored

# ── 7. theme, screenshots, highlight and metrics ───────────────────────────
$null = ToolText "set_theme" @{ variant = "Light" }
Start-Sleep -Milliseconds 400
$lightInfo = ToolText "get_app_info" @{}
Check "theme switches to Light" ($lightInfo -like "*actual=Light*") $lightInfo
$lightShot = Invoke-McpTool -Name "screenshot_window" -Arguments @{ maxWidth = 800 } -OutDir $Artifacts
Check "light theme screenshot is captured" ($lightShot.ImagePaths.Count -ge 1) "no image"

$null = ToolText "set_theme" @{ variant = "Dark" }
Start-Sleep -Milliseconds 400
$darkInfo = ToolText "get_app_info" @{}
Check "theme switches to Dark" ($darkInfo -like "*actual=Dark*") $darkInfo
$darkShot = Invoke-McpTool -Name "screenshot_window" -Arguments @{ maxWidth = 800 } -OutDir $Artifacts
Check "dark theme screenshot is captured" ($darkShot.ImagePaths.Count -ge 1) "no image"

$compare = ToolText "compare_screenshots" @{}
Check "screenshot diff detects the theme change" ($compare -like "*% of pixels changed*") $compare

$null = Select-Tab "基础交互"
$highlight = Invoke-McpTool -Name "highlight" -Arguments @{ selector = "incrementButton" } -OutDir $Artifacts
Check "highlight returns an annotated capture" ($highlight.ImagePaths.Count -ge 1) "no highlight image"
$null = ToolText "highlight" @{ action = "clear" }

$wait = ToolText "wait_for" @{ selector = "statusText"; condition = "bounds-stable"; timeoutMs = 3000 }
Check "wait_for observes stable bounds" ($wait -like "*met for 'statusText'*") $wait

$find = ToolText "find_text" @{ text = "计数" }
Check "find_text locates rendered text" ($find -like "*match(es)*") $find

$sources = ToolText "get_property_sources" @{ selector = "incrementButton"; property = "Background" }
Check "property sources are reported" ($sources -like "*source=*") $sources

$stats = ToolText "get_render_stats" @{ sampleMs = 300 }
Check "render stats report frame rate" ($stats -like "*fps*") $stats

$shots = ToolText "list_screenshots" @{}
Check "screenshot store keeps captures" ($shots -like "*screenshot(s)*") $shots

$logs = ToolText "get_logs" @{ limit = 20 }
Check "log buffer captured the inspector startup" ($logs -like "*MCP server listening*") $logs

$dataContext = ToolText "get_data_context" @{ selector = "incrementButton" }
Check "get_data_context reports the MVU page has no DataContext" ($dataContext -like "*DataContext is null*") $dataContext

# ── summary ─────────────────────────────────────────────────────────────────
Write-Host ""
Write-Host ("Checks: " + ($script:passed + $script:failed) + "  passed: " + $script:passed + "  failed: " + $script:failed)

if ($script:failed -gt 0) {
    exit 1
}

Write-Host "All interaction checks passed." -ForegroundColor Green
exit 0
