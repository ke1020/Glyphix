#!/usr/bin/env bash
# 生成 GitHub Release 的版本说明（Assets 上方那段正文）：
# 上半部分是「该下载哪个版本 / 模型从哪里来」的指引与文档链接，
# 分隔线以下是 CHANGELOG 中对应版本的段落，英文正文在前，中文折叠在 <details> 里。
#
# 用法：bash build/ReleaseNotes.sh <tag> <输出文件>
# 例：  bash build/ReleaseNotes.sh v0.1.1 release-notes.md
#
# 找不到对应版本时输出空文件；调用方据此回退到 gh release create --generate-notes。
set -euo pipefail

tag="${1:?用法：ReleaseNotes.sh <tag> <输出文件>}"
out="${2:?用法：ReleaseNotes.sh <tag> <输出文件>}"
version="${tag#v}"
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

section() {
  # $1 文件，$2 版本号：取 "## [0.1.1]" 到下一个 "## [" 之间的正文，并去掉首尾空行。
  local file="$1" ver="$2"
  [[ -f "$file" ]] || return 0

  awk -v ver="$ver" '
    function isblank(s) { return s ~ /^[[:space:]]*$/ }
    $0 ~ ("^## \\[" ver "\\]") { inside = 1; next }
    inside && /^## \[/ { inside = 0 }
    inside { lines[++n] = $0 }
    END {
      start = 1; while (start <= n && isblank(lines[start])) start++
      end = n;   while (end >= start && isblank(lines[end])) end--
      for (i = start; i <= end; i++) print lines[i]
    }
  ' "$file"
}

en="$(section "$root/CHANGELOG.md" "$version")"
zh="$(section "$root/CHANGELOG.zh-CN.md" "$version")"

: > "$out"

# 两处 CHANGELOG 都没有该版本时输出空文件，调用方回退到 gh release create --generate-notes。
if [[ -z "$en" && -z "$zh" ]]; then
  echo "版本说明：$out（0 字节，CHANGELOG 无 $version 段落）"
  exit 0
fi

# 版本选择与模型获取说明放最上面：默认显示英文，中文折叠在 <details> 里。
# 链接固定指向默认分支与固定的 models 标签，旧 tag 的 Release 也能打开最新文档与下载页。
repo="${GITHUB_REPOSITORY:-ke1020/Glyphix}"
repo_url="https://github.com/${repo}"
docs="${repo_url}/blob/master/docs"
download="https://www.xkapps.cn/apps/glyphix/download"
{
  printf '**Which download should I pick?** In mainland China take the asset without `intl` in its name; elsewhere take the one with `intl`. Full comparison: [China edition vs international edition](%s/editions.md).\n\n' "$docs"
  printf '**Models and runtimes are not bundled.** Install them in Engine Center, or import an offline pack. Mainland China: [download page](%s) · direct links: [`models` release](%s/releases/tag/models). See [Models and runtimes](%s/models.md).\n\n' "$download" "$repo_url" "$docs"
  printf '<details>\n<summary>简体中文</summary>\n\n'
  printf '**该下载哪个版本？** 中国大陆选文件名不含 `intl` 的包，其它地区选含 `intl` 的包。完整对比见[中国版与国际版的区别](%s/editions.zh-CN.md)。\n\n' "$docs"
  printf '**模型与运行时未随应用分发**：在「引擎中心」安装，或导入离线包。中国大陆：[下载页](%s)；直链：[`models` Release](%s/releases/tag/models)。说明见[模型与运行时](%s/models.zh-CN.md)。\n\n' "$download" "$repo_url" "$docs"
  printf '</details>\n\n'
  printf '%s\n\n' '---'
} >> "$out"

# 分隔线以下是本次改动：英文正文在前，中文折叠在 <details> 里。
if [[ -n "$en" ]]; then
  printf '%s\n' "$en" >> "$out"
fi
if [[ -n "$zh" ]]; then
  if [[ -n "$en" ]]; then
    printf '\n' >> "$out"
  fi
  {
    printf '<details>\n<summary>简体中文（更新内容）</summary>\n\n'
    printf '%s\n' "$zh"
    printf '\n</details>\n'
  } >> "$out"
fi

echo "版本说明：$out（$(wc -c < "$out") 字节）"
