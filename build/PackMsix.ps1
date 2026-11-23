<#
.SYNOPSIS
  把 Glyphix 的发布产物打成 MSIX 安装包（可选签名）。

.DESCRIPTION
  流程：生成图标资源 → dotnet publish（默认自包含 win-x64）→ 拷入 AppxManifest.xml 与 Assets
  → MakeAppx 打包 →（可选）SignTool 签名。产物落在 .tmp/out/msix/，暂存目录 .tmp/msix/staging。

.PARAMETER Runtime
  目标 RID，决定清单的 ProcessorArchitecture：win-x64 / win-arm64。

.PARAMETER Version
  版本号，可写三段（如 0.1.0）。省略时读 Directory.Build.props 的 <Version>。
  清单 Identity/@Version 会补成四段（0.1.0.0，MSIX 硬性要求），产物文件名保留有效段（Glyphix_0.1.0_win-x64.msix）。

.PARAMETER PfxPath
  签名用的 pfx 路径。与 -CertificateThumbprint 二选一；都不给则产出未签名包（只能配合开发者模式/受信证书侧载）。

.PARAMETER PfxPassword
  pfx 密码（明文；仅本机测试用，正式签名请走 CI 密钥库）。

.PARAMETER CertificateThumbprint
  从当前用户证书存储取证书签名（New-SelfSignedCertificate 生成的自签证书常见用法）。

.PARAMETER SkipPublish
  复用已有暂存目录，只重新打包（调样式/清单时省一次 publish）。

.PARAMETER KeepDebugSymbols
  保留 pdb 与调试器组件（体积约 +100 MB）。仅在排查崩溃需要符号时使用。

.PARAMETER Edition
  构建版本：cn（默认，清单里的国内镜像 hf-mirror.com 优先）/ intl（国际版，去掉镜像地址）。
  国际版产物文件名带 -intl 后缀。

.PARAMETER BundledModels
  随包模型目录，默认 <仓库>/bundled-models，布局为 {engineId}/{modelId}/{version}/**。
  打进安装包的 bundled-models 目录，首次启动复制到模型目录；缺失时只告警。

.EXAMPLE
  # 1) 未签名包，先确认能装
  pwsh build/PackMsix.ps1 -SkipPublish

.EXAMPLE
  # 2) 自签证书签名（测试侧载；证书需导入「受信任的根证书颁发机构」）
  pwsh build/PackMsix.ps1 -PfxPath .tmp/certs/glyphix-test.pfx -PfxPassword 123456
#>
[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Runtime = 'win-x64',

    [string]$Configuration = 'Release',

    [string]$Version,

    [string]$PfxPath,

    [string]$PfxPassword,

    [string]$CertificateThumbprint,

    [switch]$SkipPublish,

    [switch]$KeepDebugSymbols,

    [ValidateSet('cn', 'intl')]
    [string]$Edition = 'cn',

    [string]$BundledModels
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $BundledModels) { $BundledModels = Join-Path $repoRoot 'bundled-models' }
$staging = Join-Path $repoRoot '.tmp/msix/staging'
$outputDir = Join-Path $repoRoot '.tmp/out/msix'
$manifestTemplate = Join-Path $PSScriptRoot 'msix/AppxManifest.xml'
$assetsDir = Join-Path $PSScriptRoot 'msix/Assets'

function Resolve-SdkTool {
    param([Parameter(Mandatory)][string]$Name)

    $kitsRoot = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits/10/bin'
    if (-not (Test-Path $kitsRoot)) {
        throw "找不到 $Name：请安装 Windows SDK（Windows Kits\10\bin）。"
    }

    $tool = Get-ChildItem -Path $kitsRoot -Recurse -Filter $Name -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match '\\x64\\' } |
        Sort-Object FullName -Descending |
        Select-Object -First 1

    if (-not $tool) {
        throw "找不到 $Name：请在 Windows SDK 安装项里勾选「签名工具 / 应用打包工具」。"
    }

    return $tool.FullName
}

function Get-FourPartVersion {
    param([Parameter(Mandatory)][string]$Value)

    $parts = $Value.Split('.') | ForEach-Object { $_.Split('-')[0] }   # 去掉 -preview 之类后缀
    $numbers = @()
    foreach ($part in $parts) {
        $number = 0
        if (-not [int]::TryParse($part, [ref]$number)) {
            throw "版本号 「$Value」 无法转成 MSIX 需要的四段数字（如 0.1.0.0）。"
        }

        $numbers += $number
    }

    while ($numbers.Count -lt 4) { $numbers += 0 }
    return ($numbers[0..3] -join '.')
}

# 清单的 Identity/@Version 硬性要求四段（0.1.0.0）；文件名/展示只用有效段，去掉末尾补的 0（0.1.0）。
function Get-ShortVersion {
    param([Parameter(Mandatory)][string]$Value)

    $numbers = (Get-FourPartVersion -Value $Value).Split('.')
    while ($numbers.Count -gt 3 -and $numbers[-1] -eq '0') {
        $numbers = $numbers[0..($numbers.Count - 2)]
    }

    return ($numbers -join '.')
}

Push-Location $repoRoot
try {
    # 1) 图标：exe 的 logo.ico + 清单引用的磁贴图标
    Write-Host '== 生成图标资源 ==' -ForegroundColor Cyan
    dotnet run build/IconGen.cs
    if ($LASTEXITCODE -ne 0) { throw 'IconGen 生成图标失败。' }

    # 2) 发布
    if (-not $SkipPublish) {
        Write-Host "== 发布 $Runtime ($Configuration，自包含，版本 $Edition) ==" -ForegroundColor Cyan
        if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }

        dotnet publish src/Glyphix.Desktop/Glyphix.Desktop.csproj `
            -c $Configuration `
            -r $Runtime `
            --self-contained true `
            -p:PublishReadyToRun=false `
            -p:DebugType=None `
            -p:DebugSymbols=false `
            -p:GlyphixEdition=$Edition `
            -o $staging
        if ($LASTEXITCODE -ne 0) { throw 'dotnet publish 失败。' }
    }
    elseif (-not (Test-Path (Join-Path $staging 'Glyphix.exe'))) {
        throw "暂存目录没有发布产物：$staging（去掉 -SkipPublish 先发布一次）"
    }

    # 2.5) 随包模型：权重体积大、不进版本库，由构建机本地目录提供
    Write-Host '== 随包模型 ==' -ForegroundColor Cyan
    if (Test-Path $BundledModels) {
        $bundledTarget = Join-Path $staging 'bundled-models'
        if (Test-Path $bundledTarget) { Remove-Item $bundledTarget -Recurse -Force }
        Copy-Item $BundledModels $bundledTarget -Recurse -Force
        $bundledFiles = @(Get-ChildItem $bundledTarget -Recurse -File)
        $bundledMb = [math]::Round((($bundledFiles | Measure-Object Length -Sum).Sum) / 1MB, 1)
        Write-Host "  已附带 $($bundledFiles.Count) 个文件（$bundledMb MB）" -ForegroundColor DarkGray
    }
    else {
        Write-Warning "未找到随包模型目录：$BundledModels（清单里 bundled 的模型将需要联网安装）"
    }

    # 3) 清单与图标入库
    Write-Host '== 写入清单与图标 ==' -ForegroundColor Cyan
    [xml]$manifest = Get-Content $manifestTemplate
    $manifest.Package.Identity.ProcessorArchitecture = if ($Runtime -eq 'win-arm64') { 'arm64' } else { 'x64' }

    if (-not $Version) {
        [xml]$props = Get-Content (Join-Path $repoRoot 'Directory.Build.props')
        $versionNode = $props.SelectSingleNode('//Version')
        $Version = if ($versionNode) { $versionNode.InnerText.Trim() } else { $null }
    }

    if (-not $Version) { throw '没有版本号：请在 Directory.Build.props 声明 <Version> 或用 -Version 指定。' }
    # 清单必须四段（0.1.0 → 0.1.0.0）；产物文件名用三段（0.1.0）。
    $manifest.Package.Identity.Version = Get-FourPartVersion -Value $Version
    $shortVersion = Get-ShortVersion -Value $Version
    $manifest.Save((Join-Path $staging 'AppxManifest.xml'))

    if (-not (Test-Path $assetsDir)) { throw "缺少图标目录：$assetsDir（先跑 IconGen）" }
    Copy-Item $assetsDir $staging -Recurse -Force

    # 3.5) 精简：调试符号与调试器组件不进安装包（libSkiaSharp.pdb 等合计上百 MB）
    if ($KeepDebugSymbols) {
        Write-Host '== 精简：已跳过（-KeepDebugSymbols）==' -ForegroundColor Yellow
    }
    else {
        Write-Host '== 精简包内容 ==' -ForegroundColor Cyan
        $prunePatterns = @(
            '*.pdb',                              # 本项目与原生库符号，运行不需要
            'Microsoft.DiaSymReader.Native.*.dll', # 读 pdb 用，无符号时无用
            'mscordaccore*.dll',                  # dotnet-dump 的 DAC
            'mscordbi.dll'                        # 托管调试器接口
        )
        $pruned = @(Get-ChildItem -Path $staging -Recurse -File -Include $prunePatterns -ErrorAction SilentlyContinue)
        if ($pruned.Count -gt 0) {
            $savedMb = ($pruned | Measure-Object Length -Sum).Sum / 1MB
            foreach ($file in $pruned) { Remove-Item -LiteralPath $file.FullName -Force }
            Write-Host ('  删除 {0} 个文件，省 {1:N1} MB（未压缩）' -f $pruned.Count, $savedMb)
        }
    }

    # 4) 打包
    Write-Host '== 打包 MSIX ==' -ForegroundColor Cyan
    New-Item -ItemType Directory -Path $outputDir -Force | Out-Null
    $editionSuffix = if ($Edition -eq 'intl') { '-intl' } else { '' }
    $msixPath = Join-Path $outputDir ("Glyphix_{0}{1}_{2}.msix" -f $shortVersion, $editionSuffix, $Runtime)

    $makeAppx = Resolve-SdkTool -Name 'makeappx.exe'
    & $makeAppx pack /d $staging /p $msixPath /o
    if ($LASTEXITCODE -ne 0) { throw 'MakeAppx 打包失败。' }

    # 5) 签名（可选）
    if ($PfxPath -or $CertificateThumbprint) {
        Write-Host '== 签名 ==' -ForegroundColor Cyan
        $signTool = Resolve-SdkTool -Name 'signtool.exe'
        if ($PfxPath) {
            & $signTool sign /fd SHA256 /f $PfxPath /p $PfxPassword $msixPath
        }
        else {
            & $signTool sign /fd SHA256 /sha1 $CertificateThumbprint $msixPath
        }

        if ($LASTEXITCODE -ne 0) { throw 'SignTool 签名失败。' }
    }
    else {
        Write-Warning '未签名：侧载安装前需要有受信任的证书签名（或用开发者模式注册清单）。'
    }

    $size = (Get-Item $msixPath).Length / 1MB
    Write-Host ''
    Write-Host ("完成：{0}（{1:N1} MB）" -f $msixPath, $size) -ForegroundColor Green
    Write-Host '安装：Add-AppxPackage <msix>（自签证书需先在「受信任的根证书颁发机构」中信任）'
    Write-Host '卸载：Get-AppxPackage Glyphix.Desktop | Remove-AppxPackage'
}
finally {
    Pop-Location
}
