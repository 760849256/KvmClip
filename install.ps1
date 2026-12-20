<#
.SYNOPSIS
    将 KvmClip 部署到固定目录 (%LOCALAPPDATA%\KvmClip\) 并配置静默开机自启。
#>
param(
    [switch]$SkipStart,
    [switch]$AddFirewall
)

$ErrorActionPreference = 'Stop'

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$SourceExe = Join-Path $Root 'dist\KvmClip.exe'
$FwScript = Join-Path $Root 'add-firewall.ps1'
$InstallDir = Join-Path $env:LOCALAPPDATA 'KvmClip'
$TargetExe = Join-Path $InstallDir 'KvmClip.exe'

if (-not (Test-Path $SourceExe)) {
    throw "未找到编译产物: $SourceExe，请先运行 build.ps1。"
}

# 停止旧进程（保留配置与配对码）
$running = Get-Process -Name 'KvmClip' -ErrorAction SilentlyContinue
if ($running) {
    Write-Host "正在停止旧版 KvmClip 进程..." -ForegroundColor Yellow
    $running | Stop-Process -Force
    Start-Sleep -Milliseconds 600
}

if (-not (Test-Path $InstallDir)) {
    New-Item -ItemType Directory -Path $InstallDir | Out-Null
}

Copy-Item -Path $SourceExe -Destination $TargetExe -Force
if (Test-Path $FwScript) {
    Copy-Item -Path $FwScript -Destination (Join-Path $InstallDir 'add-firewall.ps1') -Force
}

# 写入静默开机自启注册表（HKCU 无需管理员权限）
$RunKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
New-ItemProperty -Path $RunKey -Name 'KvmClip' -Value "`"$TargetExe`" --silent" -PropertyType String -Force | Out-Null

Write-Host "已部署至固定目录: $TargetExe" -ForegroundColor Green
Write-Host "已开启开机静默自启: `"$TargetExe`" --silent" -ForegroundColor Green

# 检查/添加防火墙规则
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator
)
if ($AddFirewall -and (Test-Path $FwScript)) {
    if ($isAdmin) {
        & $FwScript
    } else {
        Write-Host "正在请求管理员权限添加专用网络防火墙放行规则..." -ForegroundColor Cyan
        Start-Process -FilePath 'powershell.exe' -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$FwScript`"" -Verb RunAs -Wait
    }
} elseif (-not $AddFirewall) {
    $hasRule = Get-NetFirewallRule -DisplayName 'KvmClip TCP Sync' -ErrorAction SilentlyContinue
    if (-not $hasRule) {
        Write-Host "提示：尚未检测到防火墙规则。可在右键托盘「连接诊断与自检」中一键修复，或运行 .\install.ps1 -AddFirewall。" -ForegroundColor Yellow
    }
}

if (-not $SkipStart) {
    Start-Process -FilePath $TargetExe
    Write-Host "已启动 KvmClip（请在任务栏右下角查看托盘图标；首次运行会弹出配对窗口）。" -ForegroundColor Cyan
}
