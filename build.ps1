# 编译脚本：把 src\CarShare.cs 编译成 CarShare.dll
# 用法：.\build.ps1 -GameDir "E:\Games\GTAVEnhanced" -LemonUI "E:\Games\GTAVEnhanced\scripts\LemonUI.SHVDN3.dll"

param(
    [Parameter(Mandatory = $true)][string]$GameDir,
    [Parameter(Mandatory = $true)][string]$LemonUI,
    [string]$OutDir = ".\dist",
    [switch]$Deploy
)

$ErrorActionPreference = 'Stop'

$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { throw "找不到 csc.exe：$csc" }

$shvdn = Join-Path $GameDir 'ScriptHookVDotNet3.dll'
if (-not (Test-Path $shvdn)) { throw "找不到 ScriptHookVDotNet3.dll：$shvdn" }
if (-not (Test-Path $LemonUI)) { throw "找不到 LemonUI.SHVDN3.dll：$LemonUI" }

if (-not (Test-Path $OutDir)) { New-Item -ItemType Directory -Path $OutDir | Out-Null }

$src  = Join-Path $PSScriptRoot 'src\CarShare.cs'
$out  = Join-Path $OutDir 'CarShare.dll'

& $csc /nologo /target:library /platform:x64 /optimize+ /out:$out `
    /reference:$shvdn /reference:$LemonUI `
    /reference:System.dll /reference:System.Core.dll `
    /reference:System.Windows.Forms.dll /reference:System.Drawing.dll `
    $src
if ($LASTEXITCODE -ne 0) { throw "编译失败，退出码 $LASTEXITCODE" }

Write-Host "编译成功：$out（$((Get-Item $out).Length) 字节）" -ForegroundColor Green

if ($Deploy) {
    $target = Join-Path $GameDir 'scripts\CarShare.dll'
    Copy-Item $out $target -Force
    Write-Host "已部署到：$target" -ForegroundColor Green
    Write-Host "改动要在游戏启动时加载，请退出游戏后重新进入。" -ForegroundColor Yellow
}