# 随包资源的选择与复制（Windows 出包脚本 build/PackWin.ps1 使用）。
#
# 与 build/lib/bundled.sh 语义一致（Linux / macOS），改动请两端同步：
#   源目录布局（不进版本库，统一放在 .res 下）：
#     .res/bundled-models/{engineId}/{modelId}/{version}/**
#     .res/bundled-runtimes/{kind}/{rid}/**
#
#   选择表达式（-Models / -Runtimes）：
#     *                    全部（默认）
#     模型：ppocr-v6-tiny              按 modelId
#           ppocr-v6/ppocr-v6-tiny     按 engineId/modelId
#     运行时：llama.cpp                 该运行时在本平台（-Runtime）的包
#             llama.cpp/win-x64        显式 rid（必须与 -Runtime 一致，否则报错）

# 目录统计（文件数 + 体积 MB）；目录不存在时返回 0/0（Measure-Object 空输入没有 Sum，StrictMode 下会报错）。
function Get-FileStats {
    param([Parameter(Mandatory)][string]$Path)

    $files = @(Get-ChildItem -Path $Path -Recurse -File -ErrorAction SilentlyContinue)
    $bytes = 0.0
    foreach ($file in $files) { $bytes += $file.Length }

    return [pscustomobject]@{ Count = $files.Count; MB = [math]::Round($bytes / 1MB, 1) }
}

# 选择表达式：逗号分隔；* 或空表示全部。
function Get-BundleSelectors {
    param([string]$Spec)

    if ([string]::IsNullOrWhiteSpace($Spec) -or $Spec.Trim() -eq '*') { return @('*') }

    return @($Spec.Split(',') | ForEach-Object { $_.Trim() } | Where-Object { $_ })
}

# 复制选中的模型：布局 bundled-models/{engineId}/{modelId}/{version}/**
function Copy-BundledModels {
    param(
        [Parameter(Mandatory)][string]$Source,
        [Parameter(Mandatory)][string]$Destination,
        [string]$Selectors
    )

    $result = [pscustomobject]@{ Count = 0; SourceMissing = $false; Missing = @() }
    if (-not (Test-Path $Source)) { $result.SourceMissing = $true; return $result }

    $items = @(Get-BundleSelectors -Spec $Selectors)
    $copied = @()
    # 跳过 .staging / .state 等点目录：源目录常常直接指向应用的数据目录（含下载暂存与卸载标记）。
    foreach ($engineDir in @(Get-ChildItem -Path $Source -Directory | Where-Object { -not $_.Name.StartsWith('.') })) {
        foreach ($modelDir in @(Get-ChildItem -Path $engineDir.FullName -Directory | Where-Object { -not $_.Name.StartsWith('.') })) {
            $qualified = "$($engineDir.Name)/$($modelDir.Name)"
            $hit = @($items | Where-Object { $_ -eq '*' -or $_ -eq $modelDir.Name -or $_ -eq $qualified })
            if ($hit.Count -eq 0) { continue }

            $engineTarget = Join-Path $Destination $engineDir.Name
            New-Item -ItemType Directory -Path $engineTarget -Force | Out-Null
            Copy-Item $modelDir.FullName $engineTarget -Recurse -Force
            $copied += $qualified
            Write-Host "  模型：$qualified" -ForegroundColor DarkGray
        }
    }

    $result.Count = $copied.Count
    if (-not ($items -contains '*')) {
        $result.Missing = @($items | Where-Object {
            $selector = $_
            @($copied | Where-Object { $_ -eq $selector -or $_.EndsWith("/$selector") }).Count -eq 0
        })
    }

    return $result
}

# 复制选中的运行时：布局 bundled-runtimes/{kind}/{rid}/**，只取当前安装包的 RID。
function Copy-BundledRuntimes {
    param(
        [Parameter(Mandatory)][string]$Source,
        [Parameter(Mandatory)][string]$Destination,
        [string]$Selectors,
        [Parameter(Mandatory)][string]$TargetRid
    )

    $result = [pscustomobject]@{ Count = 0; SourceMissing = $false; Missing = @(); RidMismatch = @() }
    if (-not (Test-Path $Source)) { $result.SourceMissing = $true; return $result }

    $items = @(Get-BundleSelectors -Spec $Selectors)
    # 跳过 .staging / .state：运行时暂存目录不是可随包的素材。
    foreach ($kindDir in @(Get-ChildItem -Path $Source -Directory | Where-Object { -not $_.Name.StartsWith('.') })) {
        $kind = $kindDir.Name
        $rids = @()
        foreach ($selector in $items) {
            if ($selector -eq '*' -or $selector -eq $kind) {
                $rids += $TargetRid
                continue
            }

            if ($selector.StartsWith("$kind/", [StringComparison]::Ordinal)) {
                $rid = $selector.Substring($kind.Length + 1)
                if ($rid -ne $TargetRid) {
                    $result.RidMismatch += $selector
                    continue
                }

                $rids += $rid
            }
        }

        foreach ($rid in @($rids | Sort-Object -Unique)) {
            $ridDir = Join-Path $kindDir.FullName $rid
            if (-not (Test-Path $ridDir)) {
                $result.Missing += "$kind/$rid"
                continue
            }

            $kindTarget = Join-Path $Destination $kind
            New-Item -ItemType Directory -Path $kindTarget -Force | Out-Null
            Copy-Item $ridDir $kindTarget -Recurse -Force
            $result.Count++
            Write-Host "  运行时：$kind/$rid" -ForegroundColor DarkGray
        }
    }

    return $result
}
