<#
.SYNOPSIS
  打包 Windows 绿色版（免安装 zip）。

.DESCRIPTION
  Windows 唯一的分发形态：解压即用，不需要安装、不需要证书，也不依赖 Windows SDK。
  流程：dotnet publish（自包含）→ 精简 → 拷入随包模型/运行时 → 打成单文件 zip。
  产物落在 .tmp/out/win/，暂存目录 .tmp/win/pkg/Glyphix。

.PARAMETER Runtime
  目标 RID：win-x64 / win-arm64，同时决定随包运行时只取哪个架构的包。

.PARAMETER Configuration
  构建配置，默认 Release。

.PARAMETER Version
  覆盖版本号，默认取 Directory.Build.props 的 <Version>。只用于产物文件名。

.PARAMETER Name
  产物文件名前缀，默认 Glyphix（可简写 -n）。只改 zip 名字，zip 内的顶层目录仍是
  Glyphix\，可执行文件仍是 Glyphix.exe。

.PARAMETER Edition
  cn（默认，清单里的国内镜像优先）/ intl（国际版，去掉 hf-mirror.com 镜像，文件名带 _intl）。

.PARAMETER BundledModels
  随包模型素材目录，默认 <仓库>/.res/bundled-models，布局为 {engineId}/{modelId}/{version}/**。

.PARAMETER BundledRuntimes
  随包运行时素材目录，默认 <仓库>/.res/bundled-runtimes，布局为 {kind}/{rid}/**；
  只打当前 -Runtime 的包（win-x64 / win-arm64），缺失时只告警。

.PARAMETER Models
  只随包指定模型，逗号分隔或重复传参。匹配键是 modelId 或 engineId/modelId：
    ppocr-v6-tiny              按 modelId（跨引擎匹配）
    ppocr-v6/ppocr-v6-tiny     按 engineId/modelId（推荐，无歧义）
  注意：只写 engineId（如 ppocr-v6）不匹配任何模型，会得到「已附带 0 个模型」+ 告警。
  * 或不传表示全部。

.PARAMETER Runtimes
  只随包指定运行时，逗号分隔或重复传参：
    llama.cpp                  该运行时在本安装包 RID 下的包
    llama.cpp/win-x64          显式 rid，必须与 -Runtime 一致
  * 或不传表示全部。

.PARAMETER Variant
  cpu / gpu 版本标识，只影响产物文件名与一致性检查。声明 gpu 时要求随包运行时确实含
  GPU 后端库（ggml-cuda.dll / ggml-vulkan.dll 等），否则直接失败。
  推理实际走 GPU 还是 CPU 由应用启动时探测决定，与标识无关。

.PARAMETER SkipPublish
  复用已有暂存目录，只重新压缩（换素材/调文案时省一次 publish）。

.PARAMETER KeepDebugSymbols
  保留 pdb 与调试器组件（体积约 +100 MB）。仅在排查崩溃需要符号时使用。

.EXAMPLE
  # 默认：绿色版 zip（win-x64 / Release / 国内版）
  pwsh build/PackWin.ps1

.EXAMPLE
  # 素材直接取本机已安装的数据目录，只带指定模型与运行时
  pwsh build/PackWin.ps1 `
      -Models 'ppdoclayout-v3/ppdoclayout-v3-onnx' `
      -Runtimes llama.cpp `
      -BundledModels "$env:LOCALAPPDATA\Glyphix\models" `
      -BundledRuntimes "$env:LOCALAPPDATA\Glyphix\tools"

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

    [string]$BundledModels,

    [string]$BundledRuntimes,

    [string[]]$Models,

    [string[]]$Runtimes,

    [ValidateSet('cpu', 'gpu')]
    [string]$Variant,

    [switch]$SkipPublish,

    [switch]$KeepDebugSymbols
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = Split-Path -Parent $PSScriptRoot

# 随包资源的选择/复制逻辑。
. (Join-Path $PSScriptRoot 'lib/bundled.ps1')
if (-not $BundledModels) { $BundledModels = Join-Path $repoRoot '.res/bundled-models' }
if (-not $BundledRuntimes) { $BundledRuntimes = Join-Path $repoRoot '.res/bundled-runtimes' }
$modelSelectors = @($Models) -join ','
$runtimeSelectors = @($Runtimes) -join ','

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
    # 1) 发布：绿色版直接解压运行，因此自包含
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

    # 2) 随包模型：首次启动复制到解压目录下的 models/（绿色版目录可写，故模型就留在旁边）
    Write-Host '== 随包模型 ==' -ForegroundColor Cyan
    $bundledTarget = Join-Path $appDir 'bundled-models'
    if (Test-Path $bundledTarget) { Remove-Item $bundledTarget -Recurse -Force }
    $modelResult = Copy-BundledModels -Source $BundledModels -Destination $bundledTarget -Selectors $modelSelectors
    if ($modelResult.SourceMissing) {
        Write-Warning "未找到随包模型目录：$BundledModels（清单里 bundled 的模型将需要联网安装）"
    }
    else {
        $stats = Get-FileStats -Path $bundledTarget
        Write-Host "  已附带 $($modelResult.Count) 个模型（$($stats.Count) 个文件，$($stats.MB) MB）" -ForegroundColor DarkGray
        if ($modelResult.Missing.Count -gt 0) {
            Write-Warning "源目录里找不到这些模型选择项：$($modelResult.Missing -join ', ')（匹配键是 modelId 或 engineId/modelId，只写 engineId 不算命中）"
        }
    }

    # 3) 随包运行时：只取当前 RID 的包，别的架构直接报错
    Write-Host '== 随包运行时 ==' -ForegroundColor Cyan
    $runtimeTarget = Join-Path $appDir 'bundled-runtimes'
    if (Test-Path $runtimeTarget) { Remove-Item $runtimeTarget -Recurse -Force }
    $runtimeResult = Copy-BundledRuntimes -Source $BundledRuntimes -Destination $runtimeTarget `
        -Selectors $runtimeSelectors -TargetRid $Runtime
    if ($runtimeResult.RidMismatch.Count -gt 0) {
        throw "运行时包只能随当前架构（$Runtime），以下选择项不匹配：$($runtimeResult.RidMismatch -join ', ')"
    }

    if ($runtimeResult.SourceMissing) {
        Write-Warning "未找到随包运行时目录：$BundledRuntimes（共享运行时需联网安装或导入运行时包）"
    }
    else {
        $stats = Get-FileStats -Path $runtimeTarget
        Write-Host "  已附带 $($runtimeResult.Count) 个运行时（$($stats.Count) 个文件，$($stats.MB) MB）" -ForegroundColor DarkGray
        if ($runtimeResult.Missing.Count -gt 0) {
            Write-Warning "源目录里找不到这些运行时选择项：$($runtimeResult.Missing -join ', ')"
        }
    }

    # 3.1) 标识与内容一致：标了 gpu 就必须真的带 GPU 版运行时，否则发出去会误导用户
    #      （应用启动时会探测出 CPU 版，-ngl 不生效，用户只会觉得「标了 GPU 还是慢」）。
    if ($Variant) {
        $gpuLibs = @()
        if (Test-Path $runtimeTarget) {
            $gpuLibs = @(Get-ChildItem -Path $runtimeTarget -Recurse -File -ErrorAction SilentlyContinue |
                Where-Object {
                    $_.Name -like 'libggml-cuda*' -or $_.Name -eq 'ggml-cuda.dll' -or
                    $_.Name -like 'libggml-vulkan*' -or $_.Name -eq 'ggml-vulkan.dll' -or
                    $_.Name -eq 'ggml-metal.metal' -or $_.Name -like 'libggml-hip*'
                })
        }

        if ($Variant -eq 'gpu') {
            if ($runtimeResult.Count -eq 0) {
                Write-Warning '标识为 gpu 但未随包运行时；GPU 版需用户自行导入，导入后启动即启用'
            }
            elseif ($gpuLibs.Count -eq 0) {
                throw "标识为 gpu，但随包的运行时是 CPU 版（找不到 ggml-cuda.dll / ggml-vulkan.dll 等后端库）：$runtimeTarget`n改用 GPU 版运行时素材，或去掉 -Variant gpu。"
            }
            else {
                Write-Host "  标识 gpu：随包运行时含 GPU 后端库（$($gpuLibs[0].Name)）" -ForegroundColor DarkGray
            }
        }
        elseif ($gpuLibs.Count -gt 0) {
            Write-Warning "标识为 cpu，但随包运行时含 GPU 后端库（$($gpuLibs[0].Name)）；应用启动时仍会探测并优先用 GPU"
        }
    }

    # 4) 精简：调试符号与调试器组件不进绿色包（libSkiaSharp.pdb 等合计上百 MB）
    if ($KeepDebugSymbols) {
        Write-Host '== 精简：已跳过（-KeepDebugSymbols）==' -ForegroundColor Yellow
    }
    else {
        Write-Host '== 精简包内容 ==' -ForegroundColor Cyan
        $prunePatterns = @(
            '*.pdb',                               # 本项目与原生库符号，运行不需要
            'Microsoft.DiaSymReader.Native.*.dll', # 读 pdb 用，无符号时无用
            'mscordaccore*.dll',                   # dotnet-dump 的 DAC
            'mscordbi.dll'                         # 托管调试器接口
        )
        $pruned = @(Get-ChildItem -Path $appDir -Recurse -File -Include $prunePatterns -ErrorAction SilentlyContinue)
        if ($pruned.Count -gt 0) {
            $savedMb = ($pruned | Measure-Object Length -Sum).Sum / 1MB
            foreach ($file in $pruned) { Remove-Item -LiteralPath $file.FullName -Force }
            Write-Host ('  删除 {0} 个文件，省 {1:N1} MB（未压缩）' -f $pruned.Count, $savedMb)
        }
    }

    # 5) 压缩：zip 内只保留顶层 Glyphix/ 目录，解压不会散一地
    $variantLabel = if ($Variant) { $Variant } else { '未声明' }
    Write-Host "== 打包绿色版 zip（标识 $variantLabel，名称 $Name）==" -ForegroundColor Cyan
    if (-not ('System.IO.Compression.ZipFile' -as [type])) {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
    }

    New-Item -ItemType Directory -Path $outputDir -Force | Out-Null
    $editionSuffix = if ($Edition -eq 'intl') { '_intl' } else { '' }
    $variantSuffix = if ($Variant) { "_$Variant" } else { '' }
    $zipPath = Join-Path $outputDir ("{0}_{1}_{2}_portable{3}{4}.zip" -f $Name, $Version, $Runtime, $editionSuffix, $variantSuffix)
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
    if ($Name -ne 'Glyphix') {
        Write-Host '  提示：-n 只改 zip 文件名，解压后仍是 Glyphix\Glyphix.exe' -ForegroundColor DarkGray
    }

    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $pkgRoot,
        $zipPath,
        [System.IO.Compression.CompressionLevel]::Optimal,
        $false)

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
