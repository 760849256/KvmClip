$ErrorActionPreference = 'Stop'

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$SrcDir = Join-Path $Root 'src'
$DistDir = Join-Path $Root 'dist'
$OutExe = Join-Path $DistDir 'KvmClip.exe'
$Csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'

if (-not (Test-Path $Csc)) {
    throw "未找到 .NET Framework 4.x 编译器: $Csc"
}

if (-not (Test-Path $DistDir)) {
    New-Item -ItemType Directory -Path $DistDir | Out-Null
}

$Sources = Get-ChildItem -Path $SrcDir -Filter '*.cs' | Sort-Object Name | ForEach-Object { $_.FullName }
if ($Sources.Count -eq 0) {
    throw "src 目录中没有找到 .cs 源文件。"
}

$ArgsList = @(
    '/nologo'
    '/target:winexe'
    '/platform:anycpu'
    '/optimize+'
    '/codepage:65001'
    '/utf8output'
    "/out:$OutExe"
    '/r:System.dll'
    '/r:System.Core.dll'
    '/r:System.Drawing.dll'
    '/r:System.Windows.Forms.dll'
    '/r:System.Web.Extensions.dll'
    '/r:System.Security.dll'
) + $Sources

Write-Host "正在编译 $($Sources.Count) 个源文件 -> $OutExe ..." -ForegroundColor Cyan
& $Csc @ArgsList
if ($LASTEXITCODE -ne 0) {
    throw "编译失败，退出码: $LASTEXITCODE"
}

$Item = Get-Item $OutExe
Write-Host ("编译成功! 文件大小: {0:N1} KB  路径: {1}" -f ($Item.Length / 1KB), $Item.FullName) -ForegroundColor Green
