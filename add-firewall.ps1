<#
.SYNOPSIS
    为 KvmClip 添加 Windows 防火墙专用网络入站放行规则（需管理员权限运行）。
#>
param(
    [int]$TcpPort = 45679,
    [int]$DiscoveryPort = 45678
)

$ErrorActionPreference = 'Stop'

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator
)
if (-not $isAdmin) {
    Write-Host "请右键以【管理员身份运行 PowerShell】后再执行本脚本。" -ForegroundColor Yellow
    exit 1
}

Remove-NetFirewallRule -DisplayName 'KvmClip TCP Sync' -ErrorAction SilentlyContinue
Remove-NetFirewallRule -DisplayName 'KvmClip UDP Discovery' -ErrorAction SilentlyContinue

New-NetFirewallRule -DisplayName 'KvmClip TCP Sync' `
    -Direction Inbound -Action Allow -Protocol TCP -LocalPort $TcpPort -Profile Private | Out-Null

New-NetFirewallRule -DisplayName 'KvmClip UDP Discovery' `
    -Direction Inbound -Action Allow -Protocol UDP -LocalPort $DiscoveryPort -Profile Private | Out-Null

Write-Host "已放行专用网络入站规则: TCP $TcpPort (同步), UDP $DiscoveryPort (局域网发现)。" -ForegroundColor Green
