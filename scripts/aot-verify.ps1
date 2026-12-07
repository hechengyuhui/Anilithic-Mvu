#Requires -Version 5.1
<#
.SYNOPSIS
    Publishes the ControlsDemo with Native AOT and verifies the produced executable.

.DESCRIPTION
    Steps:
      1. dotnet publish -c Release -r <RID> --self-contained (csproj sets PublishAot in Release)
      2. run the published executable with --self-check (34 in-process interaction checks)
      3. verify the self-check reports Native AOT (Dynamic code supported: False)
      4. launch the GUI, verify the main window exists, capture a screenshot, close it

    Requires a C++ toolchain (Visual Studio Build Tools with the MSVC x64 workload and the
    Windows SDK). Exit code is 0 when every step passes.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts/aot-verify.ps1
    powershell -ExecutionPolicy Bypass -File scripts/aot-verify.ps1 -Rid win-x64 -SkipPublish
#>

[CmdletBinding()]
param(
    [string]$Rid = "win-x64",
    [switch]$SkipPublish,
    [switch]$SkipGui
)

$ErrorActionPreference = "Stop"

$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root "samples/Anilithic.Mvu.ControlsDemo/Anilithic.Mvu.ControlsDemo.csproj"
$publishDir = Join-Path $root ("samples/Anilithic.Mvu.ControlsDemo/bin/Release/net11.0/" + $Rid + "/publish")

if ($Rid -like "win*") {
    $exeName = "Anilithic.Mvu.ControlsDemo.exe"
}
else {
    $exeName = "Anilithic.Mvu.ControlsDemo"
}

$exe = Join-Path $publishDir $exeName
$failures = 0

function Fail([string]$message) {
    $script:failures++
    Write-Host ("FAIL  " + $message) -ForegroundColor Red
}

function Pass([string]$message) {
    Write-Host ("PASS  " + $message) -ForegroundColor Green
}

Write-Host ("Publishing Native AOT (" + $Rid + ") ...")
if (-not $SkipPublish) {
    & dotnet publish $project -c Release -r $Rid --self-contained --nologo
    if ($LASTEXITCODE -ne 0) {
        Write-Host "dotnet publish failed." -ForegroundColor Red
        exit 1
    }
}

if (-not (Test-Path $exe)) {
    Write-Host ("Published executable not found: " + $exe) -ForegroundColor Red
    exit 1
}

$exeInfo = Get-Item $exe
$totalBytes = (Get-ChildItem $publishDir -File | Measure-Object -Property Length -Sum).Sum
Write-Host ("Executable: " + $exe)
Write-Host ("Size: " + [math]::Round($exeInfo.Length / 1MB, 2) + " MB (publish folder " + [math]::Round($totalBytes / 1MB, 2) + " MB)")

# ── 1. self-check under AOT ─────────────────────────────────────────────────
Write-Host ""
Write-Host "Running self-check ..."
$logPath = Join-Path $env:TEMP ("anilithic-aot-selfcheck-" + $Rid + ".log")
$errPath = $logPath + ".err"

$process = Start-Process -FilePath $exe -ArgumentList "--self-check" -PassThru -Wait `
    -RedirectStandardOutput $logPath -RedirectStandardError $errPath

$selfCheck = Get-Content $logPath -Raw
Write-Host $selfCheck

if ($process.ExitCode -ne 0) {
    Fail ("self-check exit code " + $process.ExitCode)
}
else {
    Pass "self-check exit code 0"
}

if ($selfCheck -match "Dynamic code supported: False") {
    Pass "executable runs without dynamic code (Native AOT)"
}
else {
    Fail "self-check did not report 'Dynamic code supported: False'"
}

$summary = [regex]::Match($selfCheck, "Checks: (\d+)\s+passed: (\d+)\s+failed: (\d+)")
if ($summary.Success -and [int]$summary.Groups[3].Value -eq 0) {
    Pass ("self-check " + $summary.Groups[2].Value + "/" + $summary.Groups[1].Value)
}
else {
    Fail "self-check reported failures"
}

# ── 2. GUI smoke test ──────────────────────────────────────────────────────
if (-not $SkipGui) {
    Write-Host ""
    Write-Host "Launching the AOT GUI ..."
    $gui = Start-Process -FilePath $exe -PassThru
    Start-Sleep -Seconds 6
    $gui.Refresh()

    if ($gui.HasExited) {
        Fail ("GUI exited with code " + $gui.ExitCode)
    }
    else {
        Pass ("GUI is running (pid " + $gui.Id + ")")

        if ($gui.MainWindowTitle.Length -gt 0) {
            Pass ("main window title: " + $gui.MainWindowTitle)
        }
        else {
            Fail "main window has no title"
        }

        $shot = Join-Path $root ("artifacts/aot/" + $Rid + "-gui.png")
        $captured = $false

        try {
            New-Item -ItemType Directory -Path (Split-Path $shot -Parent) -Force | Out-Null
            Add-Type -AssemblyName System.Drawing
            Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class AotWindowShot {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);
}
"@

            $rect = New-Object AotWindowShot+RECT
            [void][AotWindowShot]::GetWindowRect($gui.MainWindowHandle, [ref]$rect)
            $width = $rect.Right - $rect.Left
            $height = $rect.Bottom - $rect.Top

            if ($width -gt 0 -and $height -gt 0) {
                $bitmap = New-Object System.Drawing.Bitmap($width, $height)
                $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
                $hdc = $graphics.GetHdc()
                $captured = [AotWindowShot]::PrintWindow($gui.MainWindowHandle, $hdc, 2)
                $graphics.ReleaseHdc($hdc)
                $graphics.Dispose()
                $bitmap.Save($shot, [System.Drawing.Imaging.ImageFormat]::Png)
                $bitmap.Dispose()
            }
        }
        catch {
            $captured = $false
        }

        if ($captured -and (Test-Path $shot)) {
            Pass ("screenshot: " + $shot)
        }
        else {
            Write-Host "WARN  screenshot capture unavailable" -ForegroundColor Yellow
        }

        Stop-Process -Id $gui.Id -Force
        Write-Host "GUI stopped."
    }
}

Write-Host ""
if ($failures -gt 0) {
    Write-Host ("Failed: " + $failures) -ForegroundColor Red
    exit 1
}

Write-Host "Native AOT verification passed." -ForegroundColor Green
exit 0
