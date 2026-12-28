<#
.SYNOPSIS
    Builds MK_RoomTagHalftone for all installed Revit versions (2021-2026) and deploys to Revit Addins folders.
#>
param(
    [int[]]$Versions = @(2021, 2022, 2023, 2024, 2025, 2026),
    [switch]$SkipInstall
)

$ErrorActionPreference = 'Stop'
$projectDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$csproj = Join-Path $projectDir 'MK_RoomTagHalftone.csproj'

# Locate dotnet CLI with SDK
$dotnetExe = "$env:USERPROFILE\.dotnet\dotnet.exe"
if (-not (Test-Path $dotnetExe)) {
    $dotnetExe = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
}
if (-not $dotnetExe) {
    throw "dotnet SDK not found. Please install .NET 8.0 SDK."
}

Write-Host "Using dotnet: $dotnetExe" -ForegroundColor Cyan

$built = @()
$failed = @()

foreach ($ver in $Versions) {
    $revitDir = "C:\Program Files\Autodesk\Revit $ver"
    if (-not (Test-Path (Join-Path $revitDir 'RevitAPI.dll'))) {
        Write-Host "[SKIP] Revit $ver not installed at $revitDir" -ForegroundColor DarkGray
        continue
    }

    Write-Host "`n=== Building MK_RoomTagHalftone for Revit $ver ===" -ForegroundColor Yellow
    & $dotnetExe build $csproj -c Release -p:RevitVersion=$ver --nologo
    if ($LASTEXITCODE -ne 0) {
        Write-Host "[FAIL] Build failed for Revit $ver" -ForegroundColor Red
        $failed += $ver
        continue
    }

    $dllPath = Join-Path $projectDir "bin\Revit$ver\MK_RoomTagHalftone.dll"
    if (-not (Test-Path $dllPath)) {
        Write-Host "[FAIL] Output DLL missing for Revit $ver at $dllPath" -ForegroundColor Red
        $failed += $ver
        continue
    }

    $built += $ver
    Write-Host "[OK] Built: $dllPath" -ForegroundColor Green

    if (-not $SkipInstall) {
        $addinRoot = Join-Path $env:APPDATA "Autodesk\Revit\Addins\$ver"
        $deployDir = Join-Path $addinRoot "MK_RoomTagHalftone"
        New-Item -ItemType Directory -Force -Path $deployDir | Out-Null

        # Clean up legacy standalone RoomTagHalftone manifest/folder to avoid duplicate panels
        $legacyManifest = Join-Path $addinRoot "RoomTagHalftone.addin"
        $legacyDir = Join-Path $addinRoot "RoomTagHalftone"
        if (Test-Path $legacyManifest) { Remove-Item $legacyManifest -Force -ErrorAction SilentlyContinue }
        if (Test-Path $legacyDir) { Remove-Item $legacyDir -Recurse -Force -ErrorAction SilentlyContinue }

        $targetDll = Join-Path $deployDir "MK_RoomTagHalftone.dll"
        try {
            Copy-Item -Path $dllPath -Destination $targetDll -Force -ErrorAction Stop
        }
        catch {
            $oldDll = "$targetDll.old_$(Get-Date -Format 'HHmmss')"
            Move-Item -Path $targetDll -Destination $oldDll -Force
            Copy-Item -Path $dllPath -Destination $targetDll -Force
            Write-Host "[INFO] Revit $ver is running; staged updated DLL (restart Revit $ver to load new build)." -ForegroundColor Yellow
        }

        $depsPath = Join-Path $projectDir "bin\Revit$ver\MK_RoomTagHalftone.deps.json"
        if (Test-Path $depsPath) {
            Copy-Item -Path $depsPath -Destination (Join-Path $deployDir "MK_RoomTagHalftone.deps.json") -Force -ErrorAction SilentlyContinue
        }

        $pdbPath = Join-Path $projectDir "bin\Revit$ver\MK_RoomTagHalftone.pdb"
        if (Test-Path $pdbPath) {
            Copy-Item -Path $pdbPath -Destination (Join-Path $deployDir "MK_RoomTagHalftone.pdb") -Force -ErrorAction SilentlyContinue
        }

        $addinManifest = Join-Path $addinRoot "MK_RoomTagHalftone.addin"
        Copy-Item -Path (Join-Path $projectDir "MK_RoomTagHalftone.addin") -Destination $addinManifest -Force
        Write-Host "[DEPLOYED] -> $addinManifest" -ForegroundColor Cyan
    }
}

Write-Host "`n=========================================" -ForegroundColor Cyan
Write-Host "Built & Ready: $($built -join ', ')" -ForegroundColor Green
if ($failed.Count -gt 0) {
    Write-Host "Failed: $($failed -join ', ')" -ForegroundColor Red
    exit 1
}
