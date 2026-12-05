<#
.SYNOPSIS
  下载 llama.cpp 官方运行时压缩包，转换为应用「导出包」格式（glyphix-runtime-package），供离线导入与分发。

.DESCRIPTION
  应用「引擎中心 → 导入离线包」只认导出格式（zip 内含 glyphix-runtime.json + payload/）。
  官方 llama.cpp Release 提供的是「带一层根目录的原始压缩包」（zip / tar.gz），二者不通用。
  本脚本按 catalog/runtimes.json 里声明的下载地址，把官方原始包拉下来后复刻「安装 → 导出」的落地过程：

    下载主包（+ CUDA 运行库等附属包）→ 校验大小 / sha256 → 解压并摊平单层根目录
    → 合并附属包到同一层 → 逐文件算 sha256 → 打成 glyphix-runtime-package zip。

  产物与运行时服务的 ImportAsync 完全同构：解压即还原，SONAME 软链接与可执行位由导入端补回。
  本脚本只负责「下载 + 转换 + 算哈希」，不发布、不改 catalog：
    - 产物落在 -SourceDir，可直接用 build/PublishModels.ps1 上传到 models Release；
    - 同时输出 catalog-fragment.json（文件名 / rid / backend / size / sha256），供分发页或文档引用。

  重要：这是「离线导入包」，与 runtimes.json 里在线安装用的官方原始包不是一回事。
  在线安装（RuntimeInstallService.InstallAsync）会直接解压 urls 指向的原始包，
  因此**不要**把本脚本产出的离线包地址填进 runtimes.json 的 urls，否则在线安装会解压失败。

  设计约束：
    - 默认直连；可用 -Proxy 指定 HTTP 代理（端口不通自动回退直连），带重试与断点续传。
    - 按清单 size / sha256 校验下载文件；用 -Version 换新构建号时清单哈希失效，会跳过下载校验并告警。
    - tar.gz 中的符号链接一律跳过（zip 不能保存软链接，导入端会按文件名重建成 SONAME 链接）。
    - 默认遍历 runtimes.json 里全部 runtime / rid / backend，可用 -Rid / -Backend 收窄。
    - 已存在的产物默认不覆盖，需 -Force；已下载且校验通过的源包默认复用，不重复下载。

.PARAMETER Rid
  只处理指定 RID（如 win-x64、linux-x64、osx-x64）。省略表示全部。

.PARAMETER Backend
  只处理指定后端变体（如 cpu、cuda-12.4、vulkan、metal）。省略表示全部。

.PARAMETER Version
  覆盖目标 llama.cpp 构建号（如 b12675）。省略则按 runtimes.json 里的 version。
  指定后会把清单下载地址中的旧版本号整体替换为新版本号，并按官方命名沿用同一资产名。

.PARAMETER SourceDir
  离线包输出目录，默认 C:\Users\ke\dev\llm-models\apps\Glyphix（与 PublishModels.ps1 的默认源目录一致）。

.PARAMETER Catalog
  runtimes 清单路径，默认仓库内 catalog/runtimes.json。

.PARAMETER Proxy
  下载使用的 HTTP 代理，默认为空（直连）。传地址（如 http://127.0.0.1:1001）启用；端口不可达时自动回退直连。

.PARAMETER GithubMirror
  把 GitHub 下载地址改写为「镜像前缀 + 原地址」，形如 https://gh-proxy.org/https://github.com/...
  仅改写 github.com / *.githubusercontent.com，非 GitHub 地址不变。

.PARAMETER GithubMirrorPrefix
  镜像前缀，默认 https://gh-proxy.org/。可省略协议或结尾斜杠，脚本会自动补齐。

.PARAMETER WorkDir
  下载与解压的临时目录，默认 %TEMP%\glyphix-runtime-packs。

.PARAMETER Force
  覆盖已存在的离线包产物。

.PARAMETER KeepIntermediates
  保留解压中间产物（排查用）；默认成功后清理。

.PARAMETER DryRun
  只解析清单并打印处理计划，不下载、不转换。

.EXAMPLE
  # 先演练：看会处理哪些包、来源地址与产物名
  pwsh build/BuildRuntimePacks.ps1 -DryRun

.EXAMPLE
  # 只做 Windows x64 的 CPU 与 CUDA 12.4 两个后端
  pwsh build/BuildRuntimePacks.ps1 -Rid win-x64 -Backend cpu,cuda-12.4

.EXAMPLE
  # 经 GitHub 镜像前缀下载（默认 https://gh-proxy.org/）
  pwsh build/BuildRuntimePacks.ps1 -GithubMirror -Rid win-x64

.EXAMPLE
  # 升级到新的 llama.cpp 构建号，全部平台重做
  pwsh build/BuildRuntimePacks.ps1 -Version b13000 -Force

.EXAMPLE
  # 全量做一遍后，直接发布到 models Release
  pwsh build/BuildRuntimePacks.ps1
  pwsh build/PublishModels.ps1 -Tag models
#>
#Requires -Version 7.2
[CmdletBinding()]
param(
    [string[]]$Rid,

    [string[]]$Backend,

    [string]$Version,

    [string]$SourceDir = 'C:\Users\ke\dev\llm-models\apps\Glyphix',

    [string]$Catalog,

    [string]$Proxy = '',

    [switch]$GithubMirror,

    [string]$GithubMirrorPrefix = 'https://gh-proxy.org/',

    [string]$WorkDir,

    [switch]$Force,

    [switch]$KeepIntermediates,

    [switch]$DryRun
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $Catalog) { $Catalog = Join-Path $repoRoot 'catalog/runtimes.json' }
if (-not $WorkDir) { $WorkDir = Join-Path ([IO.Path]::GetTempPath()) 'glyphix-runtime-packs' }

# 与 RuntimeInstallService 保持一致：清单文件名、payload 前缀、格式标识与版本
$ManifestName = 'glyphix-runtime.json'
$PayloadPrefix = 'payload/'
$PackageFormat = 'glyphix-runtime-package'
$PackageFormatVersion = 1
# 与 RuntimeInstallService.ExportAsync 一致：>= 64 MB 的单文件不再压缩
$CompressionSkipThreshold = 64L * 1024 * 1024

# ---------------------------------------------------------------------------
# 通用小工具
# ---------------------------------------------------------------------------

# StrictMode 下访问不存在的属性会抛错；清单里可选字段用这个安全取值。
function Get-Prop {
    param($Object, [string]$Name, $Default = $null)
    $prop = $Object.PSObject.Properties[$Name]
    if ($null -ne $prop) { return $prop.Value }
    return $Default
}

# 规范化镜像前缀：补 http(s):// 与结尾 /，并校验协议。
function Normalize-MirrorPrefix {
    param([string]$Prefix)

    if ([string]::IsNullOrWhiteSpace($Prefix)) { return 'https://gh-proxy.org/' }

    $value = $Prefix.Trim()
    if ($value -notmatch '^https?://') { $value = 'https://' + $value }
    if (-not $value.EndsWith('/')) { $value += '/' }

    try { $uri = [Uri]$value } catch { throw "无效的镜像前缀：$Prefix" }
    if ($uri.Scheme -notin @('http', 'https')) { throw "镜像前缀只支持 http/https：$Prefix" }
    return $value
}

# 只改写 GitHub 的下载地址（github.com / *.githubusercontent.com），形如 {前缀}{原地址}。
# 已带同一前缀的地址不重复拼接；非 GitHub 地址原样返回。
function Add-GithubMirror {
    param([string]$Url, [string]$Prefix)

    if ([string]::IsNullOrWhiteSpace($Url)) { return $Url }
    if ($Url.StartsWith($Prefix, [StringComparison]::OrdinalIgnoreCase)) { return $Url }

    try { $uri = [Uri]$Url } catch { return $Url }
    if ($uri.Scheme -notin @('http', 'https')) { return $Url }

    $isGithub = $uri.Host -eq 'github.com' -or
        $uri.Host.EndsWith('.githubusercontent.com', [StringComparison]::OrdinalIgnoreCase)
    if (-not $isGithub) { return $Url }

    return $Prefix + $Url
}

# 先做版本号替换，再按需套镜像前缀。
function Resolve-DownloadUrl {
    param(
        [string]$Url,
        [string]$OldVersion,
        [string]$NewVersion,
        [bool]$UseMirror,
        [string]$MirrorPrefix
    )

    $resolved = $Url
    if ($NewVersion -and $NewVersion -ne $OldVersion) {
        $resolved = $resolved.Replace($OldVersion, $NewVersion)
    }
    if ($UseMirror) {
        $resolved = Add-GithubMirror -Url $resolved -Prefix $MirrorPrefix
    }
    return $resolved
}

function Test-ProxyReachable {
    param([string]$ProxyUrl)

    try {
        $uri = [Uri]$ProxyUrl
        $client = [System.Net.Sockets.TcpClient]::new()
        try {
            $task = $client.ConnectAsync($uri.Host, $uri.Port)
            return ($task.Wait(800) -and $client.Connected)
        }
        finally {
            $client.Dispose()
        }
    }
    catch {
        return $false
    }
}

function Resolve-CurlCommand {
    foreach ($name in 'curl.exe', 'curl') {
        $command = Get-Command $name -ErrorAction SilentlyContinue
        if ($command) { return $command.Source }
    }
    throw '找不到 curl，请先安装 curl（Windows 10+ 自带 curl.exe）。'
}

# ---------------------------------------------------------------------------
# 下载与校验
# ---------------------------------------------------------------------------

function Test-FileIntegrity {
    param(
        [string]$Path,
        [long]$ExpectedSize,
        [string]$ExpectedSha256
    )

    $actualSize = (Get-Item -LiteralPath $Path).Length
    if ($ExpectedSize -gt 0 -and $actualSize -ne $ExpectedSize) {
        Write-Warning ("大小不符：{0}（实际 {1}，期望 {2}）" -f (Split-Path -Leaf $Path), $actualSize, $ExpectedSize)
        return $false
    }

    if (-not [string]::IsNullOrWhiteSpace($ExpectedSha256)) {
        $actual = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actual -ne $ExpectedSha256.Trim().ToLowerInvariant()) {
            Write-Warning ("SHA256 不符：{0}（实际 {1}）" -f (Split-Path -Leaf $Path), $actual)
            return $false
        }
    }

    return $true
}

function Invoke-CurlDownload {
    param([string]$Url, [string]$Destination)

    $partial = "$Destination.part"
    $modes = @()
    if ((Test-Path -LiteralPath $partial) -and ((Get-Item -LiteralPath $partial).Length -gt 0)) {
        $modes += 'resume'
    }
    $modes += 'fresh'

    foreach ($mode in $modes) {
        $curlArgs = @(
            '--location', '--fail', '--retry', '3', '--retry-delay', '2',
            '--connect-timeout', '30', '--output', $partial
        )
        if ($script:useProxy) { $curlArgs += @('--proxy', $script:proxyUrl) }

        if ($mode -eq 'resume') {
            $curlArgs += @('--continue-at', '-')
            Write-Host "    续传：$(Split-Path -Leaf $Destination)" -ForegroundColor DarkGray
        }
        else {
            if (Test-Path -LiteralPath $partial) { Remove-Item -LiteralPath $partial -Force }
        }

        $curlArgs += $Url
        & $script:curl @curlArgs
        if ($LASTEXITCODE -eq 0) {
            Move-Item -LiteralPath $partial -Destination $Destination -Force
            return $true
        }
    }

    return $false
}

# 依次尝试候选地址，返回校验通过的本地文件；已存在且校验通过的源包直接复用。
function Get-PackageFile {
    param(
        [string[]]$Urls,
        [string]$FileName,
        [long]$ExpectedSize,
        [string]$ExpectedSha256,
        [bool]$Verify
    )

    $destination = Join-Path $script:downloadDir $FileName

    if (Test-Path -LiteralPath $destination) {
        if (-not $Verify -or (Test-FileIntegrity $destination $ExpectedSize $ExpectedSha256)) {
            Write-Host "    复用已下载：$FileName" -ForegroundColor DarkGray
            return $destination
        }
        Remove-Item -LiteralPath $destination -Force
    }

    foreach ($url in $Urls) {
        if ([string]::IsNullOrWhiteSpace($url)) { continue }
        Write-Host "    下载：$url" -ForegroundColor Cyan
        if (Invoke-CurlDownload -Url $url -Destination $destination) {
            if (-not $Verify) { return $destination }
            if (Test-FileIntegrity $destination $ExpectedSize $ExpectedSha256) { return $destination }
            Remove-Item -LiteralPath $destination -Force -ErrorAction SilentlyContinue
        }
        else {
            Write-Warning "下载失败，尝试下一个地址：$url"
        }
    }

    throw "所有下载地址均失败：$FileName"
}

# ---------------------------------------------------------------------------
# 解压 / 合并（跨平台，均限制在目标目录内，遇到越界路径直接跳过）
# ---------------------------------------------------------------------------

function Expand-ZipPackage {
    param([string]$Path, [string]$Destination)

    $root = [IO.Path]::GetFullPath($Destination)
    $archive = [System.IO.Compression.ZipFile]::OpenRead($Path)
    try {
        foreach ($entry in $archive.Entries) {
            if ($entry.FullName.EndsWith('/')) { continue }

            $target = [IO.Path]::GetFullPath([IO.Path]::Combine($root, $entry.FullName))
            if (-not $target.StartsWith($root, [StringComparison]::Ordinal)) { continue }

            $parent = [IO.Path]::GetDirectoryName($target)
            if ($parent) { New-Item -ItemType Directory -Force -Path $parent | Out-Null }

            $input = $entry.Open()
            try {
                $output = [IO.File]::Create($target)
                try { $input.CopyTo($output) } finally { $output.Dispose() }
            }
            finally {
                $input.Dispose()
            }
        }
    }
    finally {
        $archive.Dispose()
    }
}

function Expand-TarGzPackage {
    param([string]$Path, [string]$Destination)

    # tar.gz 里的符号/硬链接一律跳过：zip 不能保存软链接，导入端会按 SONAME 文件名补回，
    # 只把实体文件打进包即可（与导出端「跟随链接读取内容」的结果一致、且跨平台不受权限限制）。
    $root = [IO.Path]::GetFullPath($Destination)
    $file = [IO.File]::OpenRead($Path)
    try {
        $gzip = [System.IO.Compression.GZipStream]::new($file, [System.IO.Compression.CompressionMode]::Decompress)
        try {
            $reader = [System.Formats.Tar.TarReader]::new($gzip)
            try {
                while ($null -ne ($entry = $reader.GetNextEntry())) {
                    $name = $entry.Name
                    if ([string]::IsNullOrEmpty($name)) { continue }

                    $target = [IO.Path]::GetFullPath([IO.Path]::Combine($root, $name))
                    if (-not $target.StartsWith($root, [StringComparison]::Ordinal)) { continue }

                    $type = $entry.EntryType
                    if ($type -eq [System.Formats.Tar.TarEntryType]::Directory) {
                        New-Item -ItemType Directory -Force -Path $target | Out-Null
                    }
                    elseif ($type -eq [System.Formats.Tar.TarEntryType]::RegularFile -or
                            $type -eq [System.Formats.Tar.TarEntryType]::V7RegularFile) {
                        $parent = [IO.Path]::GetDirectoryName($target)
                        if ($parent) { New-Item -ItemType Directory -Force -Path $parent | Out-Null }
                        $entry.ExtractToFile($target, $true)
                    }
                    # SymbolicLink / HardLink / 其它类型：跳过
                }
            }
            finally {
                $reader.Dispose()
            }
        }
        finally {
            $gzip.Dispose()
        }
    }
    finally {
        $file.Dispose()
    }
}

function Expand-Package {
    param([string]$Path, [string]$Format, [string]$Destination)

    New-Item -ItemType Directory -Force -Path $Destination | Out-Null
    if ([string]::Equals($Format, 'tar.gz', [StringComparison]::OrdinalIgnoreCase)) {
        Expand-TarGzPackage -Path $Path -Destination $Destination
    }
    else {
        Expand-ZipPackage -Path $Path -Destination $Destination
    }
    Merge-FlattenSingleRoot -Destination $Destination
}

# 去掉发行包自带的一层根目录（如 llama-b12675/）：仅当恰好只有一个子目录、且无其它文件时上移。
function Merge-FlattenSingleRoot {
    param([string]$Destination)

    $entries = @(Get-ChildItem -LiteralPath $Destination -Force)
    if ($entries.Count -ne 1 -or -not $entries[0].PSIsContainer) { return }

    $root = $entries[0].FullName
    foreach ($child in @(Get-ChildItem -LiteralPath $root -Force)) {
        Move-Item -LiteralPath $child.FullName -Destination (Join-Path $Destination $child.Name) -Force
    }
    Remove-Item -LiteralPath $root -Recurse -Force
}

# 把附属包内容并入主包目录（保留相对路径、重名覆盖）。
function Merge-Directory {
    param([string]$Source, [string]$Destination)

    foreach ($dir in @(Get-ChildItem -LiteralPath $Source -Recurse -Directory)) {
        $relative = [IO.Path]::GetRelativePath($Source, $dir.FullName)
        New-Item -ItemType Directory -Force -Path (Join-Path $Destination $relative) | Out-Null
    }

    foreach ($file in @(Get-ChildItem -LiteralPath $Source -Recurse -File)) {
        $relative = [IO.Path]::GetRelativePath($Source, $file.FullName)
        $target = Join-Path $Destination $relative
        $parent = [IO.Path]::GetDirectoryName($target)
        if ($parent) { New-Item -ItemType Directory -Force -Path $parent | Out-Null }
        Move-Item -LiteralPath $file.FullName -Destination $target -Force
    }
}

# ---------------------------------------------------------------------------
# 打包成 glyphix-runtime-package
# ---------------------------------------------------------------------------

function New-RuntimePackage {
    param(
        [string]$Staging,
        [string]$OutputPath,
        [string]$RuntimeId,
        [string]$Kind,
        [string]$Version,
        [string]$Rid,
        [string]$Backend
    )

    # 枚举文件（排除本机安装元数据 runtime.json，导入端会重新生成）
    $entries = @(
        Get-ChildItem -LiteralPath $Staging -Recurse -File |
            ForEach-Object {
                $relative = [IO.Path]::GetRelativePath($Staging, $_.FullName)
                $relative = $relative.Replace([IO.Path]::DirectorySeparatorChar, '/')
                [pscustomobject]@{
                    FullName = $_.FullName
                    Relative = $relative
                    Size     = [long]$_.Length
                }
            } |
            Where-Object { $_.Relative -ne 'runtime.json' } |
            Sort-Object Relative
    )

    if ($entries.Count -eq 0) {
        throw "暂存目录为空，无法打包：$Staging"
    }

    $files = @()
    foreach ($item in $entries) {
        $sha = (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        $files += [ordered]@{ path = $item.Relative; size = $item.Size; sha256 = $sha }
    }

    $manifest = [ordered]@{
        format        = $PackageFormat
        formatVersion = $PackageFormatVersion
        runtimeId     = $RuntimeId
        kind          = $Kind
        version       = $Version
        rid           = $Rid
        createdAt     = [DateTimeOffset]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ss+00:00')
        backend       = $Backend
        files         = $files
    }

    $tempPath = "$OutputPath.tmp"
    if (Test-Path -LiteralPath $tempPath) { Remove-Item -LiteralPath $tempPath -Force }

    $archive = [System.IO.Compression.ZipFile]::Open($tempPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        # 1) 清单 glyphix-runtime.json
        $manifestEntry = $archive.CreateEntry($ManifestName, [System.IO.Compression.CompressionLevel]::Optimal)
        $manifestStream = $manifestEntry.Open()
        try {
            $json = $manifest | ConvertTo-Json -Depth 10
            $bytes = [Text.UTF8Encoding]::new($false).GetBytes($json)
            $manifestStream.Write($bytes, 0, $bytes.Length)
        }
        finally {
            $manifestStream.Dispose()
        }

        # 2) payload/ 下的运行时文件
        foreach ($item in $entries) {
            $level = if ($item.Size -ge $CompressionSkipThreshold) {
                [System.IO.Compression.CompressionLevel]::NoCompression
            }
            else {
                [System.IO.Compression.CompressionLevel]::Fastest
            }

            $entry = $archive.CreateEntry($PayloadPrefix + $item.Relative, $level)
            $entryStream = $entry.Open()
            try {
                $source = [IO.File]::OpenRead($item.FullName)
                try { $source.CopyTo($entryStream) } finally { $source.Dispose() }
            }
            finally {
                $entryStream.Dispose()
            }
        }
    }
    finally {
        $archive.Dispose()
    }

    Move-Item -LiteralPath $tempPath -Destination $OutputPath -Force
}

# ---------------------------------------------------------------------------
# 主流程
# ---------------------------------------------------------------------------

# 代理：端口可达再用；连不上 GitHub 就回退直连，避免整段卡在握手。
$script:useProxy = $false
$script:proxyUrl = $Proxy
if ($Proxy) {
    if (Test-ProxyReachable $Proxy) {
        $script:useProxy = $true
        Write-Host "启用代理：$Proxy" -ForegroundColor Cyan
    }
    else {
        Write-Warning "代理 $Proxy 不可达，本次改为直连"
    }
}

$script:curl = Resolve-CurlCommand

# GitHub 镜像前缀：开启后把 GitHub 下载地址改写为 {前缀}{原地址}，非 GitHub 地址不变。
$useMirror = [bool]$GithubMirror
$mirrorPrefix = 'https://gh-proxy.org/'
if ($useMirror) {
    $mirrorPrefix = Normalize-MirrorPrefix $GithubMirrorPrefix
    Write-Host "启用 GitHub 镜像前缀：$mirrorPrefix" -ForegroundColor Cyan
}

if (-not (Test-Path -LiteralPath $Catalog)) {
    throw "找不到 runtimes 清单：$Catalog"
}

$catalogJson = Get-Content -LiteralPath $Catalog -Raw | ConvertFrom-Json
$runtimeList = @(Get-Prop $catalogJson 'runtimes' @())
if ($runtimeList.Count -eq 0) {
    throw "清单里没有 runtimes：$Catalog"
}

# 解析处理计划
$plan = @()
foreach ($runtime in $runtimeList) {
    $runtimeId = [string]$runtime.id
    $kind = [string]$runtime.kind
    $oldVersion = [string]$runtime.version
    $targetVersion = if ($Version) { $Version } else { $oldVersion }

    foreach ($pkg in @($runtime.packages)) {
        $pkgRid = [string]$pkg.rid
        $pkgBackend = [string](Get-Prop $pkg 'backend' 'cpu')
        if ([string]::IsNullOrWhiteSpace($pkgBackend)) { $pkgBackend = 'cpu' }

        if ($Rid -and ($Rid -notcontains $pkgRid)) { continue }
        if ($Backend -and ($Backend -notcontains $pkgBackend)) { continue }

        $urls = @($pkg.urls | ForEach-Object {
                Resolve-DownloadUrl -Url ([string]$_) -OldVersion $oldVersion -NewVersion $targetVersion `
                    -UseMirror $useMirror -MirrorPrefix $mirrorPrefix
            })

        # 附属包同样做版本替换与镜像改写，避免换版本号后仍指向旧 tag。
        $libraries = @()
        foreach ($lib in @(Get-Prop $pkg 'libraries' @())) {
            $libUrls = @($lib.urls | ForEach-Object {
                    Resolve-DownloadUrl -Url ([string]$_) -OldVersion $oldVersion -NewVersion $targetVersion `
                        -UseMirror $useMirror -MirrorPrefix $mirrorPrefix
                })
            $libraries += [pscustomobject]@{
                Urls   = $libUrls
                Size   = [long](Get-Prop $lib 'size' 0)
                Sha256 = [string](Get-Prop $lib 'sha256' '')
                Format = [string]$lib.format
            }
        }

        $plan += [pscustomobject]@{
            RuntimeId  = $runtimeId
            Kind       = $kind
            Rid        = $pkgRid
            Backend    = $pkgBackend
            OldVersion = $oldVersion
            Version    = $targetVersion
            Format     = [string]$pkg.format
            Urls       = $urls
            Size       = [long](Get-Prop $pkg 'size' 0)
            Sha256     = [string](Get-Prop $pkg 'sha256' '')
            Libraries  = $libraries
            FileName   = ('{0}-{1}-{2}.zip' -f $runtimeId, $pkgRid, $pkgBackend)
        }
    }
}

if ($plan.Count -eq 0) {
    throw '没有匹配的运行时包（检查 -Rid / -Backend 过滤条件）。'
}

Write-Host ''
Write-Host ("处理计划：{0} 个运行时包" -f $plan.Count) -ForegroundColor Cyan
$plan | Format-Table `
    @{ n = '产物'; e = { $_.FileName } },
    @{ n = 'RID'; e = { $_.Rid } },
    @{ n = '后端'; e = { $_.Backend } },
    @{ n = '版本'; e = { $_.Version } },
    @{ n = '格式'; e = { $_.Format } } -AutoSize | Out-String -Width 200 | Write-Host

if ($DryRun) {
    Write-Host ''
    Write-Host '来源地址：' -ForegroundColor Cyan
    foreach ($item in $plan) {
        Write-Host ("  {0}" -f $item.FileName) -ForegroundColor DarkGray
        foreach ($url in $item.Urls) {
            Write-Host ("    {0}" -f $url) -ForegroundColor DarkGray
        }
        foreach ($library in $item.Libraries) {
            foreach ($url in $library.Urls) {
                Write-Host ("    附属：{0}" -f $url) -ForegroundColor DarkGray
            }
        }
    }
    Write-Host ''
    Write-Host 'DryRun：只打印计划，不下载、不转换。' -ForegroundColor Yellow
    return
}

New-Item -ItemType Directory -Force -Path $SourceDir | Out-Null
New-Item -ItemType Directory -Force -Path $WorkDir | Out-Null
$script:downloadDir = Join-Path $WorkDir 'downloads'
$extractRoot = Join-Path $WorkDir 'extract'
New-Item -ItemType Directory -Force -Path $script:downloadDir | Out-Null

$results = @()

foreach ($item in $plan) {
    Write-Host ''
    Write-Host ("== {0} ==" -f $item.FileName) -ForegroundColor Cyan

    $outputPath = Join-Path $SourceDir $item.FileName
    if ((Test-Path -LiteralPath $outputPath) -and -not $Force) {
        Write-Host "  已存在，跳过（加 -Force 覆盖）：$outputPath" -ForegroundColor Yellow
        continue
    }

    # 清单版本与目标一致时校验下载文件；换了构建号则清单哈希失效，跳过并告警。
    $verify = ($item.Version -eq $item.OldVersion)
    if (-not $verify) {
        Write-Warning "目标版本 $($item.Version) 与清单版本 $($item.OldVersion) 不同，清单 size/sha256 将不再校验下载文件。"
    }

    $staging = Join-Path $extractRoot ('{0}-{1}-{2}' -f $item.RuntimeId, $item.Rid, $item.Backend)
    if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }

    try {
        # 1) 主包
        $mainUrl = $item.Urls[0]
        $mainName = [IO.Path]::GetFileName(([Uri]$mainUrl).AbsolutePath)
        if ([string]::IsNullOrWhiteSpace($mainName)) { throw "无法从地址解析文件名：$mainUrl" }
        Write-Host '  主包' -ForegroundColor DarkGray
        $mainFile = Get-PackageFile -Urls $item.Urls -FileName $mainName `
            -ExpectedSize $item.Size -ExpectedSha256 $item.Sha256 -Verify $verify

        Expand-Package -Path $mainFile -Format $item.Format -Destination $staging

        # 2) 附属包（CUDA 运行库等）：逐个解压后合并到同一层
        for ($i = 0; $i -lt $item.Libraries.Count; $i++) {
            $library = $item.Libraries[$i]
            $libUrls = @($library.Urls)
            $libName = [IO.Path]::GetFileName(([Uri]$libUrls[0]).AbsolutePath)
            $libFormat = [string]$library.Format
            $libSize = [long]$library.Size
            $libSha = [string]$library.Sha256

            Write-Host "  附属包 $($i + 1)：$libName" -ForegroundColor DarkGray
            $libFile = Get-PackageFile -Urls $libUrls -FileName $libName `
                -ExpectedSize $libSize -ExpectedSha256 $libSha -Verify $verify

            $libStaging = Join-Path $extractRoot ('{0}-{1}-{2}-lib{3}' -f $item.RuntimeId, $item.Rid, $item.Backend, $i)
            if (Test-Path -LiteralPath $libStaging) { Remove-Item -LiteralPath $libStaging -Recurse -Force }
            Expand-Package -Path $libFile -Format $libFormat -Destination $libStaging
            Merge-Directory -Source $libStaging -Destination $staging
            if (-not $KeepIntermediates) { Remove-Item -LiteralPath $libStaging -Recurse -Force }
        }

        # 3) 打包
        if ((Test-Path -LiteralPath $outputPath) -and $Force) { Remove-Item -LiteralPath $outputPath -Force }
        New-RuntimePackage -Staging $staging -OutputPath $outputPath `
            -RuntimeId $item.RuntimeId -Kind $item.Kind -Version $item.Version `
            -Rid $item.Rid -Backend $item.Backend

        $size = (Get-Item -LiteralPath $outputPath).Length
        $sha = (Get-FileHash -LiteralPath $outputPath -Algorithm SHA256).Hash.ToLowerInvariant()

        $results += [pscustomobject]@{
            FileName  = $item.FileName
            RuntimeId = $item.RuntimeId
            Rid       = $item.Rid
            Backend   = $item.Backend
            Version   = $item.Version
            Size      = $size
            Sha256    = $sha
            Path      = $outputPath
        }

        Write-Host ("  完成：{0}（{1:N1} MiB）" -f $item.FileName, ($size / 1MB)) -ForegroundColor Green
    }
    finally {
        if (-not $KeepIntermediates -and (Test-Path -LiteralPath $staging)) {
            Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

if ($results.Count -eq 0) {
    Write-Host ''
    Write-Host '没有生成任何新产物（可能都已存在且未加 -Force）。' -ForegroundColor Yellow
    return
}

# 发布用清单（不含 urls：发布后由下游/文档决定具体下载地址）
$fragment = @($results | ForEach-Object {
        [ordered]@{
            runtimeId = $_.RuntimeId
            rid       = $_.Rid
            backend   = $_.Backend
            version   = $_.Version
            path      = $_.FileName
            size      = $_.Size
            sha256    = $_.Sha256
            format    = 'zip'
        }
    })
$fragmentPath = Join-Path $WorkDir 'catalog-fragment.json'
$fragment | ConvertTo-Json -Depth 5 -AsArray | Set-Content -LiteralPath $fragmentPath -Encoding utf8

Write-Host ''
Write-Host ("已生成 {0} 个离线运行时包 → {1}" -f $results.Count, $SourceDir) -ForegroundColor Green
$results | Sort-Object FileName | Format-Table `
    @{ n = '文件'; e = { $_.FileName } },
    @{ n = 'MiB'; e = { [math]::Round($_.Size / 1MB, 1) } },
    @{ n = 'sha256'; e = { $_.Sha256 } } -AutoSize | Out-String -Width 200 | Write-Host

Write-Host "发布用清单：$fragmentPath" -ForegroundColor Cyan
Get-Content -LiteralPath $fragmentPath | Write-Host

Write-Host ''
Write-Host '下一步：' -ForegroundColor Cyan
Write-Host '  1) 用 build/PublishModels.ps1 -Tag models 上传到 models Release（离线导入包，供「导入离线包」使用）。'
Write-Host '  2) 这些是离线导入包，不要写进 runtimes.json 的 urls（在线安装只认官方原始包）。'