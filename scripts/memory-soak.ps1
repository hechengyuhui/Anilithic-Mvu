param(
    [int]$Seconds = 20,
    [string]$OutputDir = "artifacts/diag"
)

$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo "tests/Anilithic.Mvu.Perf/Anilithic.Mvu.Perf.csproj"
$exe = Join-Path $repo "tests/Anilithic.Mvu.Perf/bin/Release/net11.0/Anilithic.Mvu.Perf.exe"
$outDir = Join-Path $repo $OutputDir
$out = Join-Path $env:TEMP "anilithic-mvu-soak.out"
$err = Join-Path $env:TEMP "anilithic-mvu-soak.err"
$hold = Join-Path ([IO.Path]::GetTempPath()) "anilithic-mvu-soak.hold"

foreach ($tool in @("dotnet-gcdump", "dotnet-dump", "dotnet-counters")) {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) {
        throw "Missing tool '$tool'. Install with: dotnet tool install -g $tool"
    }
}

New-Item -ItemType Directory -Path $outDir -Force | Out-Null
Remove-Item $out, $err, $hold -ErrorAction SilentlyContinue

dotnet build $project -c Release --nologo -v q | Out-Null

$soak = Start-Process -FilePath $exe -ArgumentList "--soak", "$Seconds" `
    -PassThru -RedirectStandardOutput $out -RedirectStandardError $err

try {
    $deadline = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $deadline) {
        if ((Test-Path $out) -and (Select-String -Path $out -Pattern "SOAK_READY" -Quiet)) { break }
        Start-Sleep -Milliseconds 200
    }

    if (-not (Select-String -Path $out -Pattern "SOAK_READY" -Quiet)) {
        throw "Soak did not become ready: $(Get-Content $err -Raw -ErrorAction SilentlyContinue)"
    }

    Write-Host "Collecting 5s counters from pid $($soak.Id) ..."
    dotnet-counters collect --process-id $soak.Id `
        --counters 'System.Runtime[gc-heap-size,alloc-rate,gen-0-gc-count,gen-1-gc-count,gen-2-gc-count,loh-size,working-set]' `
        --duration 00:00:05 --format csv -o (Join-Path $outDir "soak-counters.csv") | Out-Null

    New-Item -ItemType File -Path $hold -Force | Out-Null
    $deadline = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $deadline) {
        if (Select-String -Path $out -Pattern "SOAK_HELD" -Quiet) { break }
        Start-Sleep -Milliseconds 200
    }

    dotnet-gcdump collect -p $soak.Id -o (Join-Path $outDir "soak.gcdump") | Out-Null
    dotnet-dump collect -p $soak.Id -o (Join-Path $outDir "soak.dmp") | Out-Null
    dotnet-gcdump report (Join-Path $outDir "soak.gcdump") |
        Set-Content (Join-Path $outDir "soak-report.txt")

    Remove-Item $hold -Force
    $soak.WaitForExit(60000) | Out-Null

    Write-Host "=== soak output ==="
    Get-Content $out
    Write-Host "=== live heap report ==="
    Get-Content (Join-Path $outDir "soak-report.txt") -TotalCount 20
    Write-Host "Artifacts: $outDir"
}
finally {
    Remove-Item $hold -ErrorAction SilentlyContinue
    if (-not $soak.HasExited) {
        Stop-Process -Id $soak.Id -Force -ErrorAction SilentlyContinue
    }
}
