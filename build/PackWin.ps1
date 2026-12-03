<#
.SYNOPSIS
  打包 Windows 绿色版（免安装 zip）。

.DESCRIPTION
  Windows 唯一的分发形态：解压即用，不需要安装、不需要证书，也不依赖 Windows SDK。
  流程：dotnet publish（自包含）→ 精简 → 打成单文件 zip。
  产物落在 .tmp/out/win/，暂存目录 .tmp/win/pkg/Glyphix。
  安装包不含模型与运行时：用户在应用内联网安装或导入离线包。

.PARAMETER Runtime
  目标 RID：win-x64 / win-arm64。

.PARAMETER Configuration
  构建配置，默认 Release。

.PARAMETER Version
  覆盖版本号，默认取 Directory.Build.props 的 <Version>。只用于产物文件名。

.PARAMETER Name
  产物文件名前缀，默认 Glyphix（可简写 -n）。只改 zip 名字，zip 内的顶层目录仍是
  Glyphix\，可执行文件仍是 Glyphix.exe。

.PARAMETER Edition
  cn（默认，清单里的国内镜像优先）/ intl（国际版，去掉 hf-mirror.com 镜像，文件名带 _intl）。

.PARAMETER SkipPublish
  复用已有暂存目录，只重新压缩（调文案时省一次 publish）。

.PARAMETER KeepDebugSymbols
  保留 pdb 与调试器组件（体积约 +100 MB）。仅在排查崩溃需要符号时使用。

.EXAMPLE
  # 默认：绿色版 zip（win-x64 / Release / 国内版）
  pwsh build/PackWin.ps1

.EXAMPLE
  # ARM64 国际版
  pwsh build/PackWin.ps1 -Runtime win-arm64 -Edition intl

.EXAMPLE
  # 自定义产物文件名前缀（zip 名字变，解压后仍是 Glyphix\Glyphix.exe）
  pwsh build/PackWin.ps1 -n Glyphix-Nightly
#>
[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Runtime = 'win-x64',

    [string]$Configuration = 'Release',

    [string]$Version,

    [Alias('n')]
    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9._-]*$')]
    [string]$Name = 'Glyphix',

    [ValidateSet('cn', 'intl')]
    [string]$Edition = 'cn',

    [switch]$SkipPublish,

    [switch]$KeepDebugSymbols
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = Split-Path -Parent $PSScriptRoot

$pkgRoot = Join-Path $repoRoot '.tmp/win/pkg'
$appDir = Join-Path $pkgRoot 'Glyphix'
$outputDir = Join-Path $repoRoot '.tmp/out/win'

if (-not $Version) {
    [xml]$props = Get-Content (Join-Path $repoRoot 'Directory.Build.props')
    $versionNode = $props.SelectSingleNode('//Version')
    $Version = if ($versionNode) { $versionNode.InnerText.Trim() } else { $null }
}

if (-not $Version) { throw '没有版本号：请在 Directory.Build.props 声明 <Version> 或用 -Version 指定。' }

Push-Location $repoRoot
try {
    # 1) 发布：绿色版直接解压运行，因此自包含。
    #    裁剪由 Directory.Build.props 在「Release + 自包含发布」下自动开启（三端一致，部分裁剪），
    #    解压后约 79 MB；这里不要额外传 PublishTrimmed，否则可能与项目内的 TrimMode 配置打架。
    if (-not $SkipPublish) {
        Write-Host "== 发布 $Runtime（$Configuration，自包含，版本 $Edition）==" -ForegroundColor Cyan
        if (Test-Path $appDir) { Remove-Item $appDir -Recurse -Force }

        dotnet publish src/Glyphix.Desktop/Glyphix.Desktop.csproj `
            -c $Configuration `
            -r $Runtime `
            --self-contained true `
            -p:PublishReadyToRun=false `
            -p:DebugType=None `
            -p:DebugSymbols=false `
            -p:GlyphixEdition=$Edition `
            -o $appDir
        if ($LASTEXITCODE -ne 0) { throw 'dotnet publish 失败。' }
    }
    elseif (-not (Test-Path (Join-Path $appDir 'Glyphix.exe'))) {
        throw "暂存目录没有发布产物：$appDir（去掉 -SkipPublish 先发布一次）"
    }

    # 2) 精简：调试符号与调试器组件不进绿色包（libSkiaSharp.pdb 等合计上百 MB）
    if ($KeepDebugSymbols) {
        Write-Host '== 精简：已跳过（-KeepDebugSymbols）==' -ForegroundColor Yellow
    }
    else {
        Write-Host '== 精简包内容 ==' -ForegroundColor Cyan
        $prunePatterns = @(
            '*.pdb',                               # 本项目与原生库符号，运行不需要
            'Microsoft.DiaSymReader.Native.*.dll', # 读 pdb 用，无符号时无用
            'mscordaccore*.dll',                   # dotnet-dump 的 DAC
            'mscordbi.dll',                        # 托管调试器接口
            'createdump.exe'                       # 崩溃转储工具：DAC 已删，留着也分析不了
        )
        $pruned = @(Get-ChildItem -Path $appDir -Recurse -File -Include $prunePatterns -ErrorAction SilentlyContinue)
        if ($pruned.Count -gt 0) {
            $savedMb = ($pruned | Measure-Object Length -Sum).Sum / 1MB
            foreach ($file in $pruned) { Remove-Item -LiteralPath $file.FullName -Force }
            Write-Host ('  删除 {0} 个文件，省 {1:N1} MB（未压缩）' -f $pruned.Count, $savedMb)
        }
    }

    # 4) 压缩：zip 内只保留顶层 Glyphix/ 目录，解压不会散一地
    Write-Host "== 打包绿色版 zip（名称 $Name）==" -ForegroundColor Cyan
    if (-not ('System.IO.Compression.ZipFile' -as [type])) {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
    }

    New-Item -ItemType Directory -Path $outputDir -Force | Out-Null
    $editionSuffix = if ($Edition -eq 'intl') { '_intl' } else { '' }
    $zipPath = Join-Path $outputDir ("{0}_{1}_{2}_portable{3}.zip" -f $Name, $Version, $Runtime, $editionSuffix)
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
    if ($Name -ne 'Glyphix') {
        Write-Host '  提示：-n 只改 zip 文件名，解压后仍是 Glyphix\Glyphix.exe' -ForegroundColor DarkGray
    }

    # 运行期产生的目录不进包：models/tools 是用户安装的模型与共享运行时，logs 是日志，
    # *.WebView2 是 WebView2 的用户数据目录。试跑过一次暂存目录再 -SkipPublish，
    # 这些目录会把包从 35 MB 撑到 GB 级。
    $excludedTop = @('models', 'tools', 'logs')
    $zipEntries = @(Get-ChildItem -Path $appDir -Recurse -File | Where-Object {
            $top = $_.FullName.Substring($appDir.Length + 1).Split('\')[0]
            $excludedTop -notcontains $top -and $top -notlike '*.WebView2'
        })
    $skipped = (Get-ChildItem -Path $appDir -Recurse -File).Count - $zipEntries.Count
    if ($skipped -gt 0) {
        Write-Host ("  跳过 {0} 个运行期文件（models / tools / logs / *.WebView2）" -f $skipped) -ForegroundColor DarkGray
    }

    $zip = [System.IO.Compression.ZipFile]::Open($zipPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in $zipEntries) {
            $entryName = 'Glyphix/' + $file.FullName.Substring($appDir.Length + 1).Replace('\', '/')
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $zip, $file.FullName, $entryName,
                [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
    }
    finally {
        $zip.Dispose()
    }

    $size = (Get-Item $zipPath).Length / 1MB
    $hash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash
    Write-Host ''
    Write-Host ("完成：{0}（{1:N1} MB）" -f $zipPath, $size) -ForegroundColor Green
    Write-Host ("SHA-256：{0}" -f $hash)
    Write-Host '用法：解压后双击 Glyphix.exe（模型与日志默认写在该目录，目录只读时自动降级到 %LOCALAPPDATA%\Glyphix）'
}
finally {
    Pop-Location
}
