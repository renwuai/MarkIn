# 便携版依赖 .NET 8 桌面运行时与 WebView2。先验证许可，再替换发布目录和 ZIP。
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$dotnet = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnet -PathType Leaf)) { $dotnet = 'dotnet' }

$project = Join-Path $repo 'MarkIn.csproj'
$projectXml = [xml](Get-Content -Raw -Encoding UTF8 -LiteralPath $project)
$version = [string]$projectXml.Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+(?:[.-][0-9A-Za-z-]+)*$') { throw "无法识别发布版本 $version" }

# 固定清单能发现整个许可目录被误删的情况。禁止用空文件通过预检。
$required = @(
    'LICENSE'
    'THIRD-PARTY-NOTICES.txt'
    'licenses/Microsoft.Web.WebView2/LICENSE.txt'
    'licenses/Microsoft.Web.WebView2/NOTICE.txt'
    'licenses/System.Text.Encoding.CodePages/LICENSE.TXT'
    'licenses/System.Text.Encoding.CodePages/THIRD-PARTY-NOTICES.TXT'
    'licenses/DOMPurify/LICENSE.txt'
    'licenses/marked/LICENSE.md'
    'licenses/highlight.js/LICENSE.txt'
    'licenses/KaTeX/LICENSE.txt'
    'licenses/KaTeX/OFL.txt'
    'licenses/mermaid/LICENSE.txt'
    'licenses/mermaid/THIRD-PARTY-NOTICES.txt'
    'licenses/beautiful-mermaid/LICENSE.txt'
    'licenses/beautiful-mermaid/THIRD-PARTY-NOTICES.txt'
    'licenses/github-markdown-css/LICENSE.txt'
    'licenses/juejin-markdown-themes/LICENSE.txt'
)

function Assert-LicenseFile([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf) -or
        [string]::IsNullOrWhiteSpace([IO.File]::ReadAllText($Path))) {
        throw "许可文件缺失或为空，已终止打包 $Path"
    }
}

$sourceFiles = @{}
foreach ($relative in $required) {
    $sourceFiles[$relative] = Join-Path $repo $relative
    Assert-LicenseFile $sourceFiles[$relative]
}
$index = [IO.File]::ReadAllText($sourceFiles['THIRD-PARTY-NOTICES.txt'])
foreach ($relative in $required) {
    if ($relative.StartsWith('licenses/') -and -not $index.Contains($relative)) {
        throw "第三方许可索引缺少 $relative"
    }
}

# 与项目声明的 NuGet 版本核对，避免升级组件后仍分发旧版许可。
$packages = $env:NUGET_PACKAGES
if (-not $packages) { $packages = Join-Path $env:USERPROFILE '.nuget\packages' }
foreach ($reference in $projectXml.Project.ItemGroup.PackageReference) {
    if (-not $reference) { continue }
    $packageId = [string]$reference.Include
    $packageDir = Join-Path (Join-Path $packages $packageId.ToLowerInvariant()) $reference.Version
    $files = @($required | Where-Object { $_.StartsWith("licenses/$packageId/") })
    if (-not $files.Count) { throw "尚未登记 NuGet 组件许可 $packageId" }
    foreach ($relative in $files) {
        $original = Join-Path $packageDir (Split-Path -Leaf $relative)
        Assert-LicenseFile $original
        if ([IO.File]::ReadAllText($original).Replace("`r`n", "`n") -cne
            [IO.File]::ReadAllText($sourceFiles[$relative]).Replace("`r`n", "`n")) {
            throw "许可与 NuGet 原件不一致 $relative"
        }
        $sourceFiles[$relative] = $original
    }
}

# 只在项目的实际发布目录操作，拒绝指向其他位置的目录联接及符号链接。
$releaseDir = $repo
foreach ($part in @('.temp', 'release', $version)) {
    $releaseDir = Join-Path $releaseDir $part
    if (-not (Test-Path -LiteralPath $releaseDir)) {
        New-Item -ItemType Directory -Path $releaseDir | Out-Null
    }
    if ((Get-Item -Force -LiteralPath $releaseDir).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "发布路径包含重解析点 $releaseDir"
    }
}
$baseName = "MarkIn-$version-win-x64"
$outDir = Join-Path $releaseDir $baseName
$zipPath = "$outDir.zip"
$stage = Join-Path $releaseDir ("stage-" + [guid]::NewGuid().ToString('N'))

& $dotnet publish $project -c Release -r win-x64 --self-contained false `
    -p:PublishSingleFile=false `
    -p:PublishReadyToRun=true `
    -p:DebugSymbols=false -p:DebugType=None `
    -o $stage --nologo
if ($LASTEXITCODE -ne 0) { throw "发布失败，退出码 $LASTEXITCODE" }

foreach ($relative in $required) {
    $destination = Join-Path $stage $relative
    New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
    Copy-Item -LiteralPath $sourceFiles[$relative] -Destination $destination -Force
    Assert-LicenseFile $destination
}
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath "$stage.zip"

# 所有检查通过后才清理同版本的旧产物。禁止递归删除带重解析点的树。
function Assert-ReleaseTree([string]$Path) {
    $entry = Get-Item -LiteralPath $Path -Force
    if (-not $entry.FullName.StartsWith("$releaseDir\", [StringComparison]::OrdinalIgnoreCase) -or
        ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "发布目录包含不安全的路径 $Path"
    }
    if ($entry.PSIsContainer) {
        foreach ($child in Get-ChildItem -LiteralPath $Path -Force) { Assert-ReleaseTree $child.FullName }
    }
}
Assert-ReleaseTree $stage
if (Test-Path -LiteralPath $zipPath) { Assert-ReleaseTree $zipPath }
if (Test-Path -LiteralPath $outDir) {
    Assert-ReleaseTree $outDir
    Remove-Item -LiteralPath $outDir -Recurse -Force
}
Move-Item -LiteralPath $stage -Destination $outDir
Move-Item -LiteralPath "$stage.zip" -Destination $zipPath -Force
$zipHash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
$sumsPath = Join-Path $releaseDir 'SHA256SUMS.txt'
[IO.File]::WriteAllText($sumsPath, "$zipHash  $baseName.zip`n", [Text.UTF8Encoding]::new($false))
Write-Output "便携版已生成 $zipPath ($([Math]::Round((Get-Item -LiteralPath $zipPath).Length / 1MB, 2)) MB)"
Write-Output "校验清单已生成 $sumsPath"
