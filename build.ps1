# ByeByeBit — сборка: NativeAOT (Avalonia) → папка publish → установщик dist\ByeByeBit_Setup_<версия>.exe
# Нужны: .NET 8 SDK, Visual Studio 2022 Build Tools с C++ (для NativeAOT), Inno Setup 6.
# Запуск:  powershell -ExecutionPolicy Bypass -File .\build.ps1
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"; $env:DOTNET_NOLOGO = "1"

$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) { $dotnet = "C:\Program Files\dotnet\dotnet.exe" }
if (-not (Test-Path $dotnet)) { throw "Не найден dotnet. Установите .NET 8 SDK: winget install Microsoft.DotNet.SDK.8" }

$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
if (-not (Test-Path $vswhere)) { throw "Нет Visual Studio Build Tools. Установите: winget install Microsoft.VisualStudio.2022.BuildTools (с C++)" }
$vsPath = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vsPath) { throw "В Visual Studio Build Tools нет компонента C++ (VC.Tools.x86.x64)" }
$vcvars = Join-Path $vsPath "VC\Auxiliary\Build\vcvars64.bat"
$env:Path += ";${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"

if (-not (Test-Path "Assets\byebyebit.ico") -or -not (Test-Path "Assets\byebyebit.png")) {
    Write-Host "Генерирую иконку..." -ForegroundColor Cyan
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File "tools\MakeIcon.ps1"
}

Write-Host "Собираю ByeByeBit (NativeAOT)..." -ForegroundColor Cyan
if (Test-Path publish) { Remove-Item publish -Recurse -Force }
cmd /c "`"$vcvars`" >nul && `"$dotnet`" publish ByeByeBit.csproj -c Release -r win-x64 --source https://api.nuget.org/v3/index.json -o publish"
if ($LASTEXITCODE -ne 0) { throw "Сборка не удалась (код $LASTEXITCODE)" }
Get-ChildItem publish -Filter *.pdb | Remove-Item -Force

$exe = Join-Path $PSScriptRoot "publish\ByeByeBit.exe"
Write-Host ""
Write-Host "Готово: $exe" -ForegroundColor Green
Write-Host ("Размер папки: {0:N1} МБ" -f ((Get-ChildItem publish | Measure-Object Length -Sum).Sum / 1MB))

# Установщик (Inno Setup 6: winget install JRSoftware.InnoSetup)
$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if ($iscc) {
    Write-Host "Собираю установщик..." -ForegroundColor Cyan
    $csproj = [IO.File]::ReadAllText((Join-Path $PSScriptRoot "ByeByeBit.csproj"), [Text.Encoding]::UTF8)
    $version = [regex]::Match($csproj, '<Version>([^<]+)</Version>').Groups[1].Value
    & $iscc /Q "/DAppVersion=$version" "installer\ByeByeBit.iss"
    if ($LASTEXITCODE -ne 0) { throw "Установщик не собрался (код $LASTEXITCODE)" }
    $setup = Get-ChildItem (Join-Path $PSScriptRoot "dist") -Filter "ByeByeBit_Setup_*.exe" | Sort-Object LastWriteTime | Select-Object -Last 1
    Write-Host "Установщик: $($setup.FullName)" -ForegroundColor Green
    Write-Host "SHA256: $((Get-FileHash $setup.FullName -Algorithm SHA256).Hash.ToLower())"
} else {
    Write-Host "Inno Setup не найден — установщик пропущен (winget install JRSoftware.InnoSetup)." -ForegroundColor Yellow
}
