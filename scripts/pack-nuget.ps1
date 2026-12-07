<#
.SYNOPSIS
    Builds and validates the Anilithic.Mvu NuGet packages.

.DESCRIPTION
    Packs Anilithic.Mvu and Anilithic.Mvu.Avalonia in Release, verifies the
    version is aligned with the Avalonia version, inspects the nuspec
    dependencies and writes SHA-256 hashes.

    Version policy: 12.2.0-preview.1 matches Avalonia 12.2.0. Bump the
    preview suffix for subsequent previews; the pack script fails if the
    package version does not start with the Avalonia version.

.PARAMETER NoBuild
    Skip the Release build and pack existing Release outputs.

.PARAMETER OutputPath
    Package output directory. Defaults to artifacts/packages.
#>
param(
    [switch]$NoBuild,
    [string]$OutputPath = "artifacts/packages"
)

$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
$outDir = Join-Path $repo $OutputPath
$coreProject = Join-Path $repo "src/Anilithic.Mvu/Anilithic.Mvu.csproj"
$adapterProject = Join-Path $repo "src/Anilithic.Mvu.Avalonia/Anilithic.Mvu.Avalonia.csproj"
$packagesProps = Join-Path $repo "Directory.Packages.props"

Add-Type -AssemblyName System.IO.Compression.FileSystem

function Get-PropertyValue([string]$Project, [string]$Name) {
    $raw = (dotnet msbuild $Project -getProperty:$Name -nologo | Out-String).Trim()
    if ($LASTEXITCODE -ne 0) { throw "MSBuild property query failed: $Name" }
    if ($raw.StartsWith("{")) {
        return ($raw | ConvertFrom-Json).Properties.$Name
    }

    return $raw.Trim('"')
}

function Get-Nuspec([string]$PackagePath, [string]$TempDir) {
    [IO.Compression.ZipFile]::ExtractToDirectory($PackagePath, $TempDir)
    $nuspec = Get-ChildItem $TempDir -Filter *.nuspec | Select-Object -First 1
    if (-not $nuspec) { throw "No nuspec in $PackagePath" }

    [xml]$xml = Get-Content $nuspec.FullName
    $ns = New-Object Xml.XmlNamespaceManager($xml.NameTable)
    $ns.AddNamespace("n", $xml.DocumentElement.NamespaceURI)

    $id = $xml.SelectSingleNode("/n:package/n:metadata/n:id", $ns).InnerText
    $version = $xml.SelectSingleNode("/n:package/n:metadata/n:version", $ns).InnerText
    $dependencies = @()
    foreach ($node in $xml.SelectNodes("/n:package/n:metadata/n:dependencies/n:group/n:dependency", $ns)) {
        $dependencies += [pscustomobject]@{ Id = $node.id; Version = $node.version }
    }

    [pscustomobject]@{
        Id = $id
        Version = $version
        Dependencies = $dependencies
        Entries = (Get-ChildItem $TempDir -Recurse -File | ForEach-Object {
            $_.FullName.Substring($TempDir.Length + 1).Replace("\", "/")
        })
    }
}

$coreVersion = Get-PropertyValue $coreProject "Version"
$adapterVersion = Get-PropertyValue $adapterProject "Version"
$coreId = Get-PropertyValue $coreProject "PackageId"
$adapterId = Get-PropertyValue $adapterProject "PackageId"

[xml]$props = Get-Content $packagesProps
$avaloniaVersion = ($props.Project.ItemGroup.PackageVersion |
    Where-Object { $_.Include -eq "Avalonia" } | Select-Object -First 1).Version

Write-Host "Avalonia version : $avaloniaVersion"
Write-Host "Core package     : $coreId $coreVersion"
Write-Host "Adapter package  : $adapterId $adapterVersion"

if ($coreVersion -ne $adapterVersion) {
    throw "Core and adapter versions differ: $coreVersion / $adapterVersion"
}

if ($coreVersion -ne $avaloniaVersion -and -not $coreVersion.StartsWith("$avaloniaVersion-")) {
    throw "Package version '$coreVersion' is not aligned with Avalonia '$avaloniaVersion'."
}

if (-not $NoBuild) {
    dotnet build $coreProject -c Release --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "Core Release build failed." }
    dotnet build $adapterProject -c Release --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "Adapter Release build failed." }
}

if (Test-Path $outDir) { Remove-Item $outDir -Recurse -Force }
New-Item -ItemType Directory -Path $outDir -Force | Out-Null

dotnet pack $coreProject -c Release --no-build -o $outDir --nologo -v minimal
if ($LASTEXITCODE -ne 0) { throw "Core pack failed." }
dotnet pack $adapterProject -c Release --no-build -o $outDir --nologo -v minimal
if ($LASTEXITCODE -ne 0) { throw "Adapter pack failed." }

$tempRoot = Join-Path $env:TEMP ("mvu-nuget-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null

try {
    $coreNupkg = Join-Path $outDir "$coreId.$coreVersion.nupkg"
    $adapterNupkg = Join-Path $outDir "$adapterId.$adapterVersion.nupkg"
    $coreSnupkg = Join-Path $outDir "$coreId.$coreVersion.snupkg"
    $adapterSnupkg = Join-Path $outDir "$adapterId.$adapterVersion.snupkg"

    foreach ($file in @($coreNupkg, $adapterNupkg, $coreSnupkg, $adapterSnupkg)) {
        if (-not (Test-Path $file)) { throw "Missing package: $file" }
    }

    $core = Get-Nuspec $coreNupkg (Join-Path $tempRoot "core")
    $adapter = Get-Nuspec $adapterNupkg (Join-Path $tempRoot "adapter")

    if ($core.Id -ne $coreId -or $core.Version -ne $coreVersion) { throw "Core nuspec identity mismatch." }
    if ($adapter.Id -ne $adapterId -or $adapter.Version -ne $adapterVersion) { throw "Adapter nuspec identity mismatch." }

    $requiredCoreEntries = @(
        "lib/net11.0/$coreId.dll",
        "lib/net11.0/$coreId.xml",
        "README.md"
    )
    foreach ($entry in $requiredCoreEntries) {
        if ($core.Entries -notcontains $entry) { throw "Core package is missing $entry" }
    }

    $requiredAdapterEntries = @(
        "lib/net11.0/$adapterId.dll",
        "lib/net11.0/$adapterId.xml",
        "README.md"
    )
    foreach ($entry in $requiredAdapterEntries) {
        if ($adapter.Entries -notcontains $entry) { throw "Adapter package is missing $entry" }
    }

    if ($core.Entries -match "\.pdb$" -or $adapter.Entries -match "\.pdb$") {
        throw "PDB files must be in the .snupkg, not the .nupkg."
    }

    $coreDependency = $adapter.Dependencies | Where-Object Id -eq $coreId
    if (-not $coreDependency -or $coreDependency.Version -ne $coreVersion) {
        throw "Adapter does not depend on $coreId $coreVersion."
    }

    $avaloniaDependency = $adapter.Dependencies | Where-Object Id -eq "Avalonia"
    if (-not $avaloniaDependency -or $avaloniaDependency.Version -ne $avaloniaVersion) {
        throw "Adapter does not depend on Avalonia $avaloniaVersion."
    }

    $markupDependency = $adapter.Dependencies | Where-Object Id -eq "Avalonia.Markup.Declarative"
    if (-not $markupDependency -or $markupDependency.Version -ne $avaloniaVersion) {
        throw "Adapter does not depend on Avalonia.Markup.Declarative $avaloniaVersion."
    }

    foreach ($snupkg in @($coreSnupkg, $adapterSnupkg)) {
        $zip = [IO.Compression.ZipFile]::OpenRead($snupkg)
        try {
            $hasPdb = $zip.Entries | Where-Object { $_.FullName -like "*.pdb" }
            if (-not $hasPdb) { throw "Symbol package has no PDB: $snupkg" }
        } finally { $zip.Dispose() }
    }

    Write-Host ""
    Write-Host "Packages validated:"
    foreach ($file in Get-ChildItem $outDir -Filter *.nupkg | Sort-Object Name) {
        Write-Host ("  {0}  {1:N0} bytes" -f $file.Name, $file.Length)
    }
    foreach ($file in Get-ChildItem $outDir -Filter *.snupkg | Sort-Object Name) {
        Write-Host ("  {0}  {1:N0} bytes" -f $file.Name, $file.Length)
    }

    Write-Host ""
    Write-Host "SHA-256:"
    Get-ChildItem $outDir -File | Sort-Object Name | ForEach-Object {
        $hash = (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        Write-Host ("  {0}  {1}" -f $hash, $_.Name)
    }
}
finally {
    Remove-Item $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
}
