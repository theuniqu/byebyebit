# ByeByeBit — выпуск новой версии: номер версии → сборка exe и установщика → релиз на GitHub.
# У всех установленных копий появится кнопка «Обновить» (или обновятся сами, если включено автообновление).
# Пример:  powershell -ExecutionPolicy Bypass -File .\release.ps1 -Version 1.1.1 -Notes "Исправил то-то`nДобавил то-то"
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$Notes = "Исправления и улучшения",
    [string]$Repo = "theuniqu/byebyebit"
)
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Версия должна быть вида 1.2.3" }

# 1. номер версии в проекте
$csprojPath = Join-Path $PSScriptRoot "ByeByeBit.csproj"
$csproj = [IO.File]::ReadAllText($csprojPath, [Text.Encoding]::UTF8)
$csproj = [regex]::Replace($csproj, '<Version>[^<]+</Version>', "<Version>$Version</Version>")
[IO.File]::WriteAllText($csprojPath, $csproj, (New-Object Text.UTF8Encoding($false)))

# 2. сборка
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
if ($LASTEXITCODE -ne 0) { throw "Сборка не удалась" }
$setup = Join-Path $PSScriptRoot "dist\ByeByeBit_Setup_$Version.exe"
if (-not (Test-Path $setup)) { throw "Нет установщика $setup" }

# 3. релиз (SHA256 в описании — по нему программа проверяет скачанный файл)
$sha = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLower()
$notesFile = Join-Path $env:TEMP "byebyebit_notes_$Version.md"
[IO.File]::WriteAllText($notesFile, "$Notes`n`nSHA256: $sha`n", (New-Object Text.UTF8Encoding($false)))
gh release create "v$Version" $setup --repo $Repo --title "ByeByeBit $Version" --notes-file $notesFile
if ($LASTEXITCODE -ne 0) { throw "gh release create не удался" }
Write-Host "Выпущено: https://github.com/$Repo/releases/tag/v$Version" -ForegroundColor Green
