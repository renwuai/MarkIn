# 一键生成 MarkIn 便携版 ZIP、Windows 安装程序 Setup.exe 与统一 SHA256SUMS.txt
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot

# 1. 先执行便携版构建与许可校验
& (Join-Path $PSScriptRoot 'publish-portable.ps1')
if ($LASTEXITCODE -ne 0) { throw "便携版构建失败，退出码 $LASTEXITCODE" }

$project = Join-Path $repo 'MarkIn.csproj'
$projectXml = [xml](Get-Content -Raw -Encoding UTF8 -LiteralPath $project)
$version = [string]$projectXml.Project.PropertyGroup.Version
$releaseDir = Join-Path $repo ".temp\release\$version"
$portableDir = Join-Path $releaseDir "MarkIn-$version-win-x64"
$zipPath = Join-Path $releaseDir "MarkIn-$version-win-x64.zip"
$setupPath = Join-Path $releaseDir "MarkIn-Setup-$version.exe"

# 2. 定位 Inno Setup 6 编译器 ISCC.exe
$iscc = @(
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
    'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
    'C:\Program Files\Inno Setup 6\ISCC.exe'
) | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1

if (-not $iscc) {
    $cmd = Get-Command iscc -ErrorAction SilentlyContinue
    if ($cmd) { $iscc = $cmd.Source }
}
if (-not $iscc) {
    throw "未找到 Inno Setup 6 (ISCC.exe)。请先执行：winget install --id JRSoftware.InnoSetup -e"
}

# 3. 编译 Windows 安装程序 MarkIn-Setup-<version>.exe
$issFile = Join-Path $PSScriptRoot 'MarkIn.iss'
& $iscc "/DAppVersion=$version" "/DSourceDir=$portableDir" "/DOutputDir=$releaseDir" $issFile
if ($LASTEXITCODE -ne 0) { throw "Inno Setup 编译失败，退出码 $LASTEXITCODE" }

# 4. 生成包含 Setup.exe 与便携版 ZIP 的统一 SHA256SUMS.txt
$lines = foreach ($file in @($setupPath, $zipPath)) {
    $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
    $name = [IO.Path]::GetFileName($file)
    "$hash  $name"
}
$sumsPath = Join-Path $releaseDir 'SHA256SUMS.txt'
[IO.File]::WriteAllLines($sumsPath, [string[]]$lines, [Text.UTF8Encoding]::new($false))

Write-Output "=== MarkIn $version 发布产物已全部生成 ==="
Write-Output "安装程序: $setupPath ($([Math]::Round((Get-Item -LiteralPath $setupPath).Length / 1MB, 2)) MB)"
Write-Output "便携版本: $zipPath ($([Math]::Round((Get-Item -LiteralPath $zipPath).Length / 1MB, 2)) MB)"
Write-Output "校验清单: $sumsPath"
Get-Content -LiteralPath $sumsPath
