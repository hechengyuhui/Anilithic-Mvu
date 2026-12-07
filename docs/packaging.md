# NuGet 打包与版本策略

## 版本

当前包版本：**12.2.0-preview.1**，与 **Avalonia 12.2.0** 对齐。

- `Anilithic.Mvu` 与 `Anilithic.Mvu.Avalonia` 始终同版本、同步发布。
- 版本前缀跟随 `Directory.Packages.props` 中的 Avalonia 版本；preview 阶段追加 `-preview.N`。
- 版本定义在 `Directory.Build.props` 的 `VersionPrefix` / `VersionSuffix`：

```xml
<VersionPrefix>12.2.0</VersionPrefix>
<VersionSuffix>preview.1</VersionSuffix>
```

  `VersionPrefix` 必须与 `Directory.Packages.props` 的 `Avalonia` 版本一致；
  `pack-nuget.ps1` 会读取两处并校验，不一致时直接失败。

- 后续 preview：`12.2.0-preview.2`、`12.2.0-preview.3`……
- 稳定版：移除 `VersionSuffix`，版本变为 `12.2.0`（脚本也接受与 Avalonia 完全一致的前缀）。
- Avalonia 升级到 `12.3.0` 时，同时更新 `Directory.Packages.props` 与 `VersionPrefix`，再递增 preview 序号。

## 包内容

`Anilithic.Mvu`：

```text
lib/net11.0/Anilithic.Mvu.dll
lib/net11.0/Anilithic.Mvu.xml
README.md
Anilithic.Mvu.nuspec
```

`Anilithic.Mvu.Avalonia`：

```text
lib/net11.0/Anilithic.Mvu.Avalonia.dll
lib/net11.0/Anilithic.Mvu.Avalonia.xml
README.md
Anilithic.Mvu.Avalonia.nuspec
```

- 依赖：Core `12.2.0-preview.1`、`Avalonia 12.2.0`、`Avalonia.Markup.Declarative 12.2.0`。
- `.snupkg` 包含 PDB；`.nupkg` 不包含 PDB。
- 包 README 为 [nuget-readme.md](nuget-readme.md)，文档链接使用 GitHub 绝对地址，保证 NuGet 页面可点。
- 许可证：MIT（`PackageLicenseExpression`）。

## 打包

```powershell
# 构建、打包、校验版本/依赖/内容并输出 SHA-256
powershell -ExecutionPolicy Bypass -File scripts/pack-nuget.ps1

# 只打包已有的 Release 输出
powershell -ExecutionPolicy Bypass -File scripts/pack-nuget.ps1 -NoBuild
```

产物默认写入 `artifacts/packages/`（已被 `.gitignore` 忽略）：

```text
Anilithic.Mvu.12.2.0-preview.1.nupkg
Anilithic.Mvu.12.2.0-preview.1.snupkg
Anilithic.Mvu.Avalonia.12.2.0-preview.1.nupkg
Anilithic.Mvu.Avalonia.12.2.0-preview.1.snupkg
```

脚本校验项：

- 两个包的版本一致，且以 Avalonia 版本为前缀；
- nuspec 的 id/version 与项目属性一致；
- `lib/net11.0/*.dll`、`*.xml` 与 `README.md` 存在；
- `.nupkg` 中没有 PDB，`.snupkg` 中有 PDB；
- Adapter 依赖 Core 与 Avalonia 的确切版本。

## 本地使用

```powershell
dotnet add package Anilithic.Mvu.Avalonia --version 12.2.0-preview.1 `
  --source artifacts/packages `
  --source https://api.nuget.org/v3/index.json
```

或在 `NuGet.config` 中添加本地源：

```xml
<packageSources>
  <add key="local" value="artifacts/packages" />
</packageSources>
```

## 发布到 NuGet.org

确认预览版本验收通过后，使用 API key 推送（本仓库不会自动发布）：

```powershell
$env:NUGET_API_KEY = "..."   # 不要写入仓库
dotnet nuget push artifacts/packages/Anilithic.Mvu.12.2.0-preview.1.nupkg `
  --api-key $env:NUGET_API_KEY --source https://api.nuget.org/v3/index.json
dotnet nuget push artifacts/packages/Anilithic.Mvu.Avalonia.12.2.0-preview.1.nupkg `
  --api-key $env:NUGET_API_KEY --source https://api.nuget.org/v3/index.json
```

符号包可选：

```powershell
dotnet nuget push artifacts/packages/Anilithic.Mvu.12.2.0-preview.1.snupkg `
  --api-key $env:NUGET_API_KEY --source https://api.nuget.org/v3/index.json
```

## 预览注意事项

- 目标框架为 **net11.0**，需要 .NET 11 SDK/运行时。
- 依赖 Avalonia **12.2.0** 与 Avalonia.Markup.Declarative **12.2.0**。
- preview 阶段 API 仍可能调整；升级前查看仓库变更说明。
- AOT/trimming 标注为兼容；Native AOT 自检与 GUI 冒烟结果见 [aot-verification.md](aot-verification.md)。
