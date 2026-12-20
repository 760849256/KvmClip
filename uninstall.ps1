<#
.SYNOPSIS
    卸载 KvmClip：停止进程、移除开机自启、清理固定目录程序与缓存。
    默认保留 %APPDATA%\KvmClip\config.json（如需一并删除请加 -RemoveConfig）。
#>
param(
    [switch]$RemoveConfig,
    [switch]$RemoveFirewall
)

$ErrorActionPreference = 'Stop'

$InstallDir = Join-Path $env:LOCALAPPDATA 'KvmClip'
$ConfigDir = Join-Path $env:APPDATA 'KvmClip'

$running = Get-Process -Name 'KvmClip' -ErrorAction SilentlyContinue
if ($running) {
    $running | Stop-Process -Force
    Start-Sleep -Milliseconds 600
}

Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'KvmClip' -ErrorAction SilentlyContinue
Write-Host "已移除开机自启项。" -ForegroundColor Green

if (Test-Path $InstallDir) {
    Remove-Item -Path $InstallDir -Recurse -Force
    Write-Host "已删除程序与缓存目录: $InstallDir" -ForegroundColor Green
}

if ($RemoveConfig -and (Test-Path $ConfigDir)) {
    Remove-Item -Path $ConfigDir -Recurse -Force
    Write-Host "已删除配置与日志目录: $ConfigDir" -ForegroundColor Green
} else {
    Write-Host "已保留配对配置目录: $ConfigDir（如要彻底清除请加 -RemoveConfig）" -ForegroundColor Yellow
}

if ($RemoveFirewall) {
    $isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator
    )
    if ($isAdmin) {
        Remove-NetFirewallRule -DisplayName 'KvmClip TCP Sync' -ErrorAction SilentlyContinue
        Remove-NetFirewallRule -DisplayName 'KvmClip UDP Discovery' -ErrorAction SilentlyContinue
        Write-Host "已移除防火墙规则。" -ForegroundColor Green
    } else {
        Write-Host "移除防火墙规则需要管理员权限，已跳过。" -ForegroundColor Yellow
    }
}
