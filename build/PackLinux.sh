#!/usr/bin/env bash
# 打包 Linux 版本：publish → 精简 → 校验原生库 → patchelf rpath → 按所选格式出包
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
STAGING_ROOT="$REPO_ROOT/.tmp/linux"
STAGING="$STAGING_ROOT/Glyphix"
WORK_DIR="$STAGING_ROOT/pkg"
OUTPUT_DIR="$REPO_ROOT/.tmp/out/linux"

# 随包资源的选择/复制逻辑由 build/lib/bundled.sh 提供（与 macOS 脚本共用）。
# shellcheck source=lib/bundled.sh
source "$REPO_ROOT/build/lib/bundled.sh"

RID="linux-x64"
CONFIGURATION="Release"
EDITION="cn"
BUNDLED_MODELS="$REPO_ROOT/.res/bundled-models"
BUNDLED_RUNTIMES="$REPO_ROOT/.res/bundled-runtimes"
MODELS=""
RUNTIMES=""
VERSION=""
SKIP_PUBLISH=0
KEEP_SYMBOLS=0
MAINTAINER="Glyphix <glyphix@localhost>"
FORMATS=(tar)

# 包名（rpm Name / deb Package）。只影响包的身份与产物文件名，不改安装路径（仍是 /opt/glyphix），
# 用来标识「这一个包装了哪些模型」。debian 要求全小写，rpm 也用同一套字符集，避免两边名字不一致。
PKG_NAME="glyphix"

# 版本标识（cpu / gpu，留空表示不声明）：只影响产物命名与一致性检查。
# 推理走哪条路径由应用启动时探测决定（GPU 优先、CPU 兜底），这里只保证分发物不标错。
VARIANT=""

usage() {
  cat <<'EOF'
打包 Linux 版本，可选 tar.gz / AppImage / deb / rpm。

用法：
  ./build/PackLinux.sh                        # 默认只打 tar.gz（linux-x64 + Release）
  ./build/PackLinux.sh -f deb                 # 打 deb
  ./build/PackLinux.sh -f rpm -f appimage     # 一次打多种（可重复 -f）
  ./build/PackLinux.sh -r linux-arm64         # 指定架构
  ./build/PackLinux.sh -c Debug               # 调试构建
  ./build/PackLinux.sh -e intl                # 国际版：去掉清单里的 hf-mirror.com 镜像
  ./build/PackLinux.sh --skip-publish         # 复用 .tmp/linux/Glyphix，只重新出包
  ./build/PackLinux.sh --keep-symbols         # 保留 pdb 与调试器组件
  ./build/PackLinux.sh -m "Name <mail>"       # deb/rpm 的维护者信息
  ./build/PackLinux.sh -f rpm -n glyphix-minicpm -M 'minicpm-ocr-1-0-q4km'
                                              # 自定义包名（只改包的身份与产物名）
  ./build/PackLinux.sh -f rpm --variant gpu    # 标识 GPU 版：包名与产物名带 gpu

随包资源（可选，默认全部随包；素材不进版本库）：
  -b, --bundled-models DIR     随包模型素材目录（默认 <仓库>/.res/bundled-models）
  -t, --bundled-runtimes DIR   随包运行时素材目录（默认 <仓库>/.res/bundled-runtimes）
  -M, --models LIST            只随包指定模型，逗号分隔：
                                 ppocr-v6-tiny             按 modelId
                                 ppocr-v6/ppocr-v6-tiny    按 engineId/modelId
  -R, --runtimes LIST          只随包指定运行时，逗号分隔：
                                 llama.cpp                 该运行时在本架构（--rid）的包
                                 llama.cpp/linux-x64       显式 rid，必须与 --rid 一致
  选择表达式用 * 或不传表示全部。运行时只打当前架构的包；素材缺失只告警。

格式：tar | appimage | deb | rpm
产物：.tmp/out/linux/
  Glyphix_<版本>_<rid>[_标识].tar.gz       （国际版：再加上 _intl）
  Glyphix-<版本>[-标识]-<arch>.AppImage    （国际版：Glyphix-<版本>-intl[-标识]-<arch>）
  <包名>_<版本>_<arch>.deb                 （国际版：<包名>_<版本>-intl_<arch>.deb）
  <包名>-<版本>-1.<arch>.rpm               （国际版：<包名>-<版本>-1-intl.<arch>.rpm）
  包名默认 glyphix，用 -n 指定；tar / AppImage 沿用 Glyphix。

版本标识（--variant cpu|gpu，可省略）：
  标识进包名（glyphix → glyphix-gpu，已带同后缀则不重复加）与产物名，仅用于区分分发物。
  声明 gpu 时要求随包的运行时确实含 GPU 后端库（libggml-cuda / libggml-vulkan 等），
  否则直接失败——避免标了 GPU 却装着 CPU 版运行时；未随包运行时只提示（由用户自行导入）。
  推理实际走 GPU 还是 CPU 由应用启动时探测决定，与标识无关。

注意：-n 只改包名（rpm Name / deb Package）与产物文件名，安装路径仍是 /opt/glyphix。
      同名文件装不进两个不同包名的变体，换包名前请先卸载旧包。

依赖：dotnet；建议 patchelf（设 rpath=$ORIGIN）。按格式另需：
  deb       dpkg-deb（Debian/Ubuntu 自带 dpkg-dev）
  rpm       rpmbuild（sudo dnf install rpm-build / sudo apt install rpm）
  appimage  appimagetool（https://github.com/AppImage/appimagetool/releases）
脚本不会自动下载任何工具，缺失时只提示安装方式。
EOF
}

fail() {
  echo "错误：$*" >&2
  exit 1
}

need_tool() {
  command -v "$1" >/dev/null 2>&1 || fail "缺少 $1：$2"
}

valid_format() {
  case "$1" in
    tar|appimage|deb|rpm) return 0 ;;
    *) return 1 ;;
  esac
}

ADD_FORMAT=""
FORMATS_SET=0
while [[ $# -gt 0 ]]; do
  case "$1" in
    -r|--rid) RID="${2:-}"; shift 2 ;;
    -c|--configuration) CONFIGURATION="${2:-}"; shift 2 ;;
    -v|--version) VERSION="${2:-}"; shift 2 ;;
    -e|--edition) EDITION="${2:-}"; shift 2
      case "$EDITION" in
        cn|intl) ;;
        *) fail "不支持的版本：$EDITION（cn | intl）" ;;
      esac ;;
    -b|--bundled-models) BUNDLED_MODELS="${2:-}"; shift 2 ;;
    -t|--bundled-runtimes) BUNDLED_RUNTIMES="${2:-}"; shift 2 ;;
    -M|--models) MODELS="${2:-}"; shift 2 ;;
    -R|--runtimes) RUNTIMES="${2:-}"; shift 2 ;;
    -f|--format) ADD_FORMAT="${2:-}"; shift 2
      valid_format "$ADD_FORMAT" || fail "不支持的格式：$ADD_FORMAT（tar | appimage | deb | rpm）"
      if [[ "$FORMATS_SET" -eq 0 ]]; then FORMATS=(); FORMATS_SET=1; fi
      FORMATS+=("$ADD_FORMAT") ;;
    -m|--maintainer) MAINTAINER="${2:-}"; shift 2 ;;
    -n|--package-name) PKG_NAME="${2:-}"; shift 2 ;;
    --variant) VARIANT="${2:-}"; shift 2
      case "$VARIANT" in
        cpu|gpu) ;;
        *) fail "不支持的版本标识：$VARIANT（cpu | gpu）" ;;
      esac ;;
    --skip-publish) SKIP_PUBLISH=1; shift ;;
    --keep-symbols) KEEP_SYMBOLS=1; shift ;;
    -h|--help) usage; exit 0 ;;
    *) fail "未知参数：$1（--help 查看用法）" ;;
  esac
done
[[ ${#FORMATS[@]} -gt 0 ]] || fail "没有指定打包格式"
[[ "$PKG_NAME" =~ ^[a-z0-9][a-z0-9+._-]*$ ]] \
  || fail "包名不合法：$PKG_NAME（小写字母或数字开头，只允许 a-z 0-9 + . _ -）"

case "$RID" in
  linux-x64)
    DEB_ARCH="amd64"; RPM_ARCH="x86_64"; APPI_ARCH="x86_64" ;;
  linux-arm64)
    DEB_ARCH="arm64"; RPM_ARCH="aarch64"; APPI_ARCH="aarch64" ;;
  *) fail "不支持的架构：$RID（仅 linux-x64 / linux-arm64）" ;;
esac

if [[ -z "$VERSION" ]]; then
  VERSION="$(awk -F'[<>]' '/<Version>/ { print $3; exit }' "$REPO_ROOT/Directory.Build.props" | tr -d '[:space:]')"
fi
[[ -n "$VERSION" ]] || fail "没有版本号：请在 Directory.Build.props 声明 <Version> 或用 -v 指定。"

# 国际版产物加后缀，避免与国内版同名互相覆盖。
if [[ "$EDITION" == "intl" ]]; then
  UNDERSCORE_SUFFIX="_intl"
  DASH_SUFFIX="-intl"
else
  UNDERSCORE_SUFFIX=""
  DASH_SUFFIX=""
fi

# 版本标识进包名与产物名；包名已经带同后缀时不重复加（-n glyphix-gpu --variant gpu）。
VARIANT_DASH=""
VARIANT_UNDERSCORE=""
if [[ -n "$VARIANT" ]]; then
  VARIANT_DASH="-$VARIANT"
  VARIANT_UNDERSCORE="_$VARIANT"
  case "$PKG_NAME" in
    *-"$VARIANT") ;;
    *) PKG_NAME="$PKG_NAME-$VARIANT" ;;
  esac
fi

echo "== 目标格式：${FORMATS[*]}（版本 $EDITION，包名 $PKG_NAME，标识 ${VARIANT:-未声明}）=="

echo "== 发布 $RID（$CONFIGURATION，自包含，版本 $EDITION）=="
if [[ "$SKIP_PUBLISH" -eq 0 ]]; then
  rm -rf "$STAGING"
  dotnet publish "$REPO_ROOT/src/Glyphix.Desktop/Glyphix.Desktop.csproj" \
    -c "$CONFIGURATION" \
    -r "$RID" \
    --self-contained true \
    -p:PublishReadyToRun=false \
    -p:DebugType=None \
    -p:DebugSymbols=false \
    -p:GlyphixEdition="$EDITION" \
    -o "$STAGING"
else
  [[ -f "$STAGING/Glyphix" ]] || fail "暂存目录没有发布产物：$STAGING（去掉 --skip-publish 先发布一次）"
  echo "  复用已有产物：$STAGING"
fi

if [[ "$KEEP_SYMBOLS" -eq 1 ]]; then
  echo "== 精简：已跳过（--keep-symbols）=="
else
  echo "== 精简包内容 =="
  before="$(du -sb "$STAGING" | cut -f1)"
  # 与 Windows 版一致：pdb 与调试器组件运行不需要；Linux 上对应 libmscordaccore/libmscordbi。
  # libcoreclrtraceptprovider.so 是 LTTng 追踪插件，硬依赖 liblttng-ust.so.0：
  # 留着会让 rpmbuild 生成 "需要 liblttng-ust.so.0()(64bit)"，在没装 lttng-ust 的机器上装不上。
  deleted="$(find "$STAGING" -maxdepth 1 -type f \
    \( -name '*.pdb' -o -name 'libmscordaccore.so*' -o -name 'libmscordbi.so*' \
       -o -name 'libcoreclrtraceptprovider.so' \) \
    -print -delete)"
  if [[ -n "$deleted" ]]; then
    echo "$deleted" | sed "s|^$STAGING/|  删除 |"
  else
    echo "  没有可删的文件"
  fi
  # 少删这一个文件，rpm 就会带上 "需要 liblttng-ust.so.0()(64bit)" 的假依赖，当场拦住。
  if [[ -e "$STAGING/libcoreclrtraceptprovider.so" ]]; then
    fail "精简失败：$STAGING/libcoreclrtraceptprovider.so 仍存在"
  fi
  after="$(du -sb "$STAGING" | cut -f1)"
  echo "  省 $(( (before - after) / 1024 / 1024 )) MB（未压缩）"
fi

echo "== 随包模型 =="
rm -rf "$STAGING/bundled-models"
bundled_copy_models "$BUNDLED_MODELS" "$STAGING/bundled-models" "$MODELS"
if [[ "${BUNDLED_SOURCE_EMPTY:-1}" -eq 1 ]]; then
  echo "  跳过：未找到素材目录 $BUNDLED_MODELS（清单里 bundled 的模型将需要联网安装）"
else
  echo "  已附带 ${BUNDLED_MODEL_COUNT:-0} 个模型（$(find "$STAGING/bundled-models" -type f 2>/dev/null | wc -l) 个文件，$(du -sh "$STAGING/bundled-models" 2>/dev/null | cut -f1)）"
  bundled_report_missing_models
fi

echo "== 随包运行时 =="
rm -rf "$STAGING/bundled-runtimes"
bundled_copy_runtimes "$BUNDLED_RUNTIMES" "$STAGING/bundled-runtimes" "$RUNTIMES" "$RID"
if [[ -n "${BUNDLED_RID_MISMATCH:-}" ]]; then
  fail "运行时包只能随当前架构（$RID），以下选择项不匹配：$BUNDLED_RID_MISMATCH"
fi
if [[ "${BUNDLED_SOURCE_EMPTY:-1}" -eq 1 ]]; then
  echo "  跳过：未找到素材目录 $BUNDLED_RUNTIMES（共享运行时将需要联网安装或导入运行时包）"
else
  echo "  已附带 ${BUNDLED_RUNTIME_COUNT:-0} 个运行时（$(find "$STAGING/bundled-runtimes" -type f 2>/dev/null | wc -l) 个文件，$(du -sh "$STAGING/bundled-runtimes" 2>/dev/null | cut -f1)）"
  bundled_report_missing_runtimes
fi

# 标识与内容一致：声明 gpu 就要求随包的运行时真带 GPU 后端库，否则分发包会误导用户
# （应用启动时会探测出 CPU 版运行时，-ngl 不生效，用户只会觉得「标了 GPU 还是慢」）。
if [[ -n "$VARIANT" ]]; then
  gpu_libs=""
  if [[ -d "$STAGING/bundled-runtimes" ]]; then
    # 末尾的 || true：目录为空时 find 返回非零，配合 set -o pipefail 会把脚本静默中断。
    gpu_libs="$(find "$STAGING/bundled-runtimes" -type f \
      \( -name 'libggml-cuda*' -o -name 'ggml-cuda.dll' \
         -o -name 'libggml-vulkan*' -o -name 'ggml-vulkan.dll' \
         -o -name 'libggml-metal.dylib' -o -name 'libggml-hip*' \) \
      2>/dev/null | head -n 3 || true)"
  fi
  if [[ "$VARIANT" == "gpu" ]]; then
    if [[ "${BUNDLED_RUNTIME_COUNT:-0}" -eq 0 ]]; then
      echo "  提示：标识为 gpu 但未随包运行时；GPU 版需用户自行导入，导入后启动即启用"
    elif [[ -z "$gpu_libs" ]]; then
      fail "标识为 gpu，但随包的运行时是 CPU 版（找不到 libggml-cuda / libggml-vulkan 等后端库）
  随包目录：$(find "$STAGING/bundled-runtimes" -maxdepth 3 -type d 2>/dev/null | tr '\n' ' ')
  改用 GPU 版运行时素材，或去掉 --variant gpu。"
    else
      echo "  标识 gpu：随包运行时含 GPU 后端库（$(echo "$gpu_libs" | tr '\n' ' ')）"
    fi
  elif [[ -n "$gpu_libs" ]]; then
    echo "  提示：标识为 cpu，但随包运行时含 GPU 后端库；应用启动时仍会探测并优先用 GPU"
  fi
fi

echo "== 校验原生库 =="
missing=()
for lib in libSkiaSharp.so libHarfBuzzSharp.so libonnxruntime.so libpdfium.so; do
  [[ -f "$STAGING/$lib" ]] || missing+=("$lib")
done
[[ -f "$STAGING/Glyphix" ]] || missing+=("Glyphix")
if (( ${#missing[@]} > 0 )); then
  fail "产物缺少：${missing[*]}
  常见原因：
    1) 复制/压缩时漏掉了 *.so；
    2) 拿的是 bin/$CONFIGURATION/... 中间目录，而不是 publish 输出目录；
    3) publish 失败被忽略。"
fi
echo "  四个原生库与主程序齐全"

echo "== 可执行权限与 rpath =="
chmod +x "$STAGING/Glyphix"
echo "  chmod +x Glyphix 完成"
if command -v patchelf >/dev/null 2>&1; then
  patchelf --set-rpath '$ORIGIN' "$STAGING/Glyphix"
  echo "  已设置 rpath=\$ORIGIN（优先加载同目录的 .so）"
else
  echo "  警告：未找到 patchelf，跳过 rpath 设置"
  echo "        安装后重跑本脚本：sudo dnf install patchelf / sudo apt install patchelf"
fi

echo "== 桌面集成文件 =="
ICON_SRC="$REPO_ROOT/.res/logos/logo.靛蓝 · 粉紫.no-bg.svg"
if [[ -f "$ICON_SRC" ]]; then
  cp "$ICON_SRC" "$STAGING/glyphix.svg"
  echo "  已附带图标：glyphix.svg"
else
  echo "  警告：找不到 .res/logos 下的 logo SVG，桌面条目将没有图标"
fi

# 写 .desktop：Exec/Icon 由调用方给出（deb/rpm 用系统路径，AppImage 用相对名）。
write_desktop() {
  local target="$1" exec_path="$2" icon="$3"
  cat > "$target" <<DESKTOP
[Desktop Entry]
Type=Application
Name=Glyphix
Name[zh_CN]=文眸
GenericName=OCR workspace
GenericName[zh_CN]=OCR 工作台
Comment=Local OCR for images and PDFs
Comment[zh_CN]=在本地识别图片与 PDF 中的文字
Exec=$exec_path
Icon=$icon
Terminal=false
Categories=Office;Graphics;
StartupNotify=true
StartupWMClass=Glyphix
DESKTOP
}

# tar 包内的自助安装脚本（AppImage/deb/rpm 已自带系统集成，不需要）。
write_install_script() {
  cat > "$1" <<'INSTALL'
#!/usr/bin/env bash
# 把 Glyphix 注册到桌面应用列表：GNOME Activities / Dock 显示图标，可直接搜索启动。
# 用法：./install-desktop.sh            安装
#       ./install-desktop.sh --remove   卸载
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
DATA_DIR="${XDG_DATA_HOME:-$HOME/.local/share}"
APPS_DIR="$DATA_DIR/applications"
ICONS_DIR="$DATA_DIR/icons/hicolor/scalable/apps"
TARGET="$APPS_DIR/glyphix.desktop"

if [[ "${1:-}" == "--remove" ]]; then
  rm -f "$TARGET" "$ICONS_DIR/glyphix.svg"
  if command -v update-desktop-database >/dev/null 2>&1; then
    update-desktop-database "$APPS_DIR" >/dev/null 2>&1 || true
  fi
  echo "已移除桌面条目"
  exit 0
fi

mkdir -p "$APPS_DIR" "$ICONS_DIR"
if [[ -f "$HERE/glyphix.svg" ]]; then
  cp "$HERE/glyphix.svg" "$ICONS_DIR/glyphix.svg"
fi

sed -e "s|@EXEC@|$HERE/Glyphix|g" -e "s|@ICON@|glyphix|g" "$HERE/Glyphix.desktop" > "$TARGET"
chmod +x "$TARGET"
if command -v update-desktop-database >/dev/null 2>&1; then
  update-desktop-database "$APPS_DIR" >/dev/null 2>&1 || true
fi

echo "已安装：$TARGET"
echo "在 Activities 里搜索 Glyphix（或 文眸）即可启动，Dock 会显示应用图标"
INSTALL
  chmod +x "$1"
}

# 系统包装脚本：从 /usr/bin/glyphix 启动 /opt/glyphix/Glyphix（比符号链接更稳，也能带参数）。
write_launcher() {
  cat > "$1" <<'LAUNCH'
#!/bin/sh
exec /opt/glyphix/Glyphix "$@"
LAUNCH
  chmod 755 "$1"
}

write_desktop "$STAGING/Glyphix.desktop" "@EXEC@" "@ICON@"
write_install_script "$STAGING/install-desktop.sh"

report() {
  local path="$1"
  [[ -f "$path" ]] || fail "没有生成产物：$path"
  echo "完成：$path（$(du -m "$path" | cut -f1) MB）"
  echo "SHA-256：$(sha256sum "$path" | cut -d' ' -f1)"
}

# ---------------------------------------------------------------- tar.gz

pack_tar() {
  echo "== 打包 tar.gz =="
  local archive="$OUTPUT_DIR/Glyphix_${VERSION}_${RID}${UNDERSCORE_SUFFIX}${VARIANT_UNDERSCORE}.tar.gz"
  rm -f "$archive"
  # --mode 让权限写进归档本身：Windows 的 Git Bash 里 chmod 不生效（NTFS 无权限位），
  # 但到 Linux 解压后必须能直接执行 ./Glyphix。
  tar -czf "$archive" --mode='u+rwx,go+rx' -C "$STAGING_ROOT" Glyphix
  report "$archive"
  echo "部署：tar -xzf $(basename "$archive") && cd Glyphix && ./Glyphix"
}

# ---------------------------------------------------------------- deb

pack_deb() {
  echo "== 打包 deb =="
  need_tool dpkg-deb "Debian/Ubuntu：sudo apt install dpkg-dev"
  local root="$WORK_DIR/deb"
  local out="$OUTPUT_DIR/${PKG_NAME}_${VERSION}${DASH_SUFFIX}_${DEB_ARCH}.deb"

  rm -rf "$root"
  install -d "$root/opt/glyphix" "$root/usr/bin" \
             "$root/usr/share/applications" \
             "$root/usr/share/icons/hicolor/scalable/apps" \
             "$root/DEBIAN"
  cp -a "$STAGING/." "$root/opt/glyphix/"
  rm -f "$root/opt/glyphix/install-desktop.sh" "$root/opt/glyphix/Glyphix.desktop"
  write_launcher "$root/usr/bin/glyphix"

  if [[ -f "$STAGING/glyphix.svg" ]]; then
    cp "$STAGING/glyphix.svg" "$root/usr/share/icons/hicolor/scalable/apps/glyphix.svg"
  fi
  write_desktop "$root/usr/share/applications/glyphix.desktop" "/usr/bin/glyphix" "glyphix"

  # Debian Policy §12.5：/usr/share/doc/<pkg>/copyright 必须存在，且随包提供许可全文。
  install -d "$root/usr/share/doc/$PKG_NAME"
  for doc in LICENSE NOTICE THIRD-PARTY-NOTICES.md; do
    [[ -f "$STAGING/$doc" ]] && cp "$STAGING/$doc" "$root/usr/share/doc/$PKG_NAME/"
  done
  if [[ -d "$STAGING/licenses" ]]; then
    cp -a "$STAGING/licenses" "$root/usr/share/doc/$PKG_NAME/licenses"
  fi
  cat > "$root/usr/share/doc/$PKG_NAME/copyright" <<COPYRIGHT
Format: https://www.debian.org/doc/packaging-manuals/copyright-format/1.0/
Upstream-Name: Glyphix
Source: https://www.koudingke.cn/
License: Apache-2.0
 Glyphix is licensed under the Apache License, Version 2.0.
 The full license text is in /usr/share/doc/$PKG_NAME/LICENSE and
 https://www.apache.org/licenses/LICENSE-2.0
 .
 Third-party components and their licenses are listed in
 /usr/share/doc/$PKG_NAME/THIRD-PARTY-NOTICES.md with full texts under
 /usr/share/doc/$PKG_NAME/licenses/.
COPYRIGHT

  local installed_kb
  installed_kb="$(du -sk "$root/opt" | cut -f1)"
  cat > "$root/DEBIAN/control" <<CONTROL
Package: $PKG_NAME
Version: $VERSION
Section: graphics
Priority: optional
Architecture: $DEB_ARCH
Maintainer: $MAINTAINER
Installed-Size: $installed_kb
Depends: libx11-6, libice6, libsm6, libfontconfig1, libfreetype6, libxext6, libxrandr2, libxi6, libxcursor1
Recommends: libwebkit2gtk-4.1-0
Description: Local OCR workspace for images and PDFs
 Glyphix runs OCR entirely on the local machine. This package bundles the
 .NET runtime and native libraries; only desktop libraries are required.
CONTROL

  rm -f "$out"
  dpkg-deb --root-owner-group --build "$root" "$out"
  report "$out"
  echo "安装：sudo dpkg -i $(basename "$out")   卸载：sudo apt remove $PKG_NAME"
}

# ---------------------------------------------------------------- rpm

pack_rpm() {
  echo "== 打包 rpm =="
  need_tool rpmbuild "sudo dnf install rpm-build / sudo apt install rpm"
  local top="$WORK_DIR/rpm"
  local spec="$top/SPECS/glyphix.spec"
  local desktop="$WORK_DIR/glyphix-rpm.desktop"
  local launcher="$WORK_DIR/glyphix-launcher.sh"

  rm -rf "$top"
  install -d "$top/BUILD" "$top/RPMS" "$top/SOURCES" "$top/SPECS" "$top/SRPMS"
  write_desktop "$desktop" "/usr/bin/glyphix" "glyphix"
  write_launcher "$launcher"

  cat > "$spec" <<SPEC
# libcoreclr 会 dlopen liblttng-ust-tracepoint.so.0（追踪用，缺失也不影响运行），
# 但 rpm 的 ELF 依赖生成器会把它当成硬依赖，导致没装 lttng-ust 的机器装不上。
# 即使精简步骤已删掉 libcoreclrtraceptprovider.so，这里再兜一层，避免回归。
%global __requires_exclude ^liblttng.*$
Name:           $PKG_NAME
Version:        $VERSION
Release:        1
Summary:        Local OCR workspace for images and PDFs
License:        Apache-2.0
URL:            https://www.koudingke.cn/
BuildArch:      $RPM_ARCH
Requires:       libX11 libICE libSM fontconfig freetype libXext libXrandr libXi libXcursor
Recommends:     webkit2gtk4.1

%description
Glyphix runs OCR entirely on the local machine. This package bundles the
.NET runtime and native libraries; only desktop libraries are required.

%install
rm -rf %{buildroot}
install -d %{buildroot}/opt/glyphix %{buildroot}/usr/bin %{buildroot}/usr/share/applications %{buildroot}/usr/share/icons/hicolor/scalable/apps
cp -a %{glyphix_staging}/. %{buildroot}/opt/glyphix/
rm -f %{buildroot}/opt/glyphix/install-desktop.sh %{buildroot}/opt/glyphix/Glyphix.desktop
install -m 755 %{glyphix_launcher} %{buildroot}/usr/bin/glyphix
install -m 644 %{glyphix_desktop} %{buildroot}/usr/share/applications/glyphix.desktop
%{__install_icon}
install -d %{buildroot}%{_licensedir}/glyphix %{buildroot}%{_docdir}/glyphix
for doc in LICENSE NOTICE; do
  if [ -f %{glyphix_staging}/$doc ]; then cp %{glyphix_staging}/$doc %{buildroot}%{_licensedir}/glyphix/; fi
done
if [ -f %{glyphix_staging}/THIRD-PARTY-NOTICES.md ]; then
  cp %{glyphix_staging}/THIRD-PARTY-NOTICES.md %{buildroot}%{_docdir}/glyphix/
fi
if [ -d %{glyphix_staging}/licenses ]; then
  cp -a %{glyphix_staging}/licenses %{buildroot}%{_docdir}/glyphix/
fi

%files
/opt/glyphix
/usr/bin/glyphix
/usr/share/applications/glyphix.desktop
/usr/share/icons/hicolor/scalable/apps/glyphix.svg
%license %{_licensedir}/glyphix/LICENSE %{_licensedir}/glyphix/NOTICE
%doc %{_docdir}/glyphix/THIRD-PARTY-NOTICES.md %{_docdir}/glyphix/licenses

%changelog
SPEC

  local icon_install=""
  if [[ -f "$STAGING/glyphix.svg" ]]; then
    icon_install="install -m 644 %{glyphix_icon} %{buildroot}/usr/share/icons/hicolor/scalable/apps/glyphix.svg"
  else
    icon_install=": no icon"
    # 没有图标时 %files 里不能列该路径，否则 rpmbuild 报“未打包文件”。
    sed -i '\|glyphix.svg|d' "$spec"
  fi
  sed -i "s|%{__install_icon}|$icon_install|" "$spec"

  rpmbuild -bb \
    --define "_topdir $top" \
    --define "_build_id_links none" \
    --define "glyphix_staging $STAGING" \
    --define "glyphix_desktop $desktop" \
    --define "glyphix_launcher $launcher" \
    --define "glyphix_icon $STAGING/glyphix.svg" \
    "$spec" 2>&1 | tail -n 15

  local built
  built="$(find "$top/RPMS" -name "$PKG_NAME-*.rpm" -type f | head -n1)"
  [[ -n "$built" ]] || fail "rpmbuild 没有产出 rpm"
  local out="$OUTPUT_DIR/${PKG_NAME}-${VERSION}-1${DASH_SUFFIX}.${RPM_ARCH}.rpm"
  cp "$built" "$out"
  # rpmbuild 自动从 /opt 下 ELF 的 DT_NEEDED 生成依赖：lttng 之类的可选库漏删会直接导致装不上。
  local reqs unexpected
  reqs="$(rpm -qpR "$out")" || fail "无法读取 rpm 依赖：$out"
  unexpected="$(echo "$reqs" | grep -E 'lttng|libmscordac' || true)"
  if [[ -n "$unexpected" ]]; then
    fail "rpm 带有非必需依赖，无法安装：
$unexpected
  现场：$(ls "$STAGING" | grep -i -E 'tracept|mscordac' | tr '\n' ' ')
  spec：$(grep -c '__requires_exclude' "$spec") 处 __requires_exclude
  排查：--keep-symbols 会保留该插件；否则请贴出上面「精简包内容」的删除清单。"
  fi
  echo "  依赖自检通过（未含 lttng）"
  report "$out"
  echo "安装：sudo dnf install ./$(basename "$out")   卸载：sudo dnf remove $PKG_NAME"
}

# ---------------------------------------------------------------- AppImage

pack_appimage() {
  echo "== 打包 AppImage =="
  need_tool appimagetool "https://github.com/AppImage/appimagetool/releases（需手动获取）"
  local appdir="$WORK_DIR/Glyphix.AppDir"
  local out="$OUTPUT_DIR/Glyphix-${VERSION}${DASH_SUFFIX}${VARIANT_DASH}-${APPI_ARCH}.AppImage"

  rm -rf "$appdir"
  install -d "$appdir/usr/lib/glyphix"
  cp -a "$STAGING/." "$appdir/usr/lib/glyphix/"
  rm -f "$appdir/usr/lib/glyphix/install-desktop.sh" "$appdir/usr/lib/glyphix/Glyphix.desktop"

  cat > "$appdir/AppRun" <<'APPRUN'
#!/bin/sh
HERE="$(dirname "$(readlink -f "$0")")"
exec "$HERE/usr/lib/glyphix/Glyphix" "$@"
APPRUN
  chmod +x "$appdir/AppRun"

  if [[ -f "$STAGING/glyphix.svg" ]]; then
    cp "$STAGING/glyphix.svg" "$appdir/glyphix.svg"
  fi
  write_desktop "$appdir/glyphix.desktop" "Glyphix" "glyphix"

  rm -f "$out"
  # appimagetool 自身若是 AppImage 且系统无 FUSE，用解包模式运行。
  ARCH="$APPI_ARCH" APPIMAGE_EXTRACT_AND_RUN=1 \
    appimagetool "$appdir" "$out"
  chmod +x "$out"
  report "$out"
  echo "运行：chmod +x $(basename "$out") && ./$(basename "$out")"
}

mkdir -p "$OUTPUT_DIR"
for format in "${FORMATS[@]}"; do
  case "$format" in
    tar) pack_tar ;;
    deb) pack_deb ;;
    rpm) pack_rpm ;;
    appimage) pack_appimage ;;
  esac
done

echo
echo "产物目录：$OUTPUT_DIR"
