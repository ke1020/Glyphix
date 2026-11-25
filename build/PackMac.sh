#!/usr/bin/env bash
# 打包 macOS 版本：publish → 组装 Glyphix.app →（可选签名）→ dmg / zip
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
STAGING_ROOT="$REPO_ROOT/.tmp/macos"
PUBLISH_DIR="$STAGING_ROOT/Glyphix"
APP_DIR="$STAGING_ROOT/Glyphix.app"
WORK_DIR="$STAGING_ROOT/pkg"
OUTPUT_DIR="$REPO_ROOT/.tmp/out/macos"
INFO_PLIST="$REPO_ROOT/build/macos/Info.plist"
ICNS="$REPO_ROOT/build/macos/AppIcon.icns"

# 随包资源的选择/复制逻辑由 build/lib/bundled.sh 提供（与 Linux 脚本共用）。
# shellcheck source=lib/bundled.sh
source "$REPO_ROOT/build/lib/bundled.sh"

RID="osx-arm64"
CONFIGURATION="Release"
EDITION="cn"
# 产物文件名前缀，只作用于 dmg / zip；.app 内部结构（Glyphix.app / 可执行文件名）不变。
NAME="Glyphix"
BUNDLE_ID="cn.koudingke.glyphix"
BUNDLED_MODELS="$REPO_ROOT/.res/bundled-models"
BUNDLED_RUNTIMES="$REPO_ROOT/.res/bundled-runtimes"
MODELS=""
RUNTIMES=""
VERSION=""
# 版本标识（cpu / gpu，留空表示不声明）。
VARIANT=""
SKIP_PUBLISH=0
KEEP_SYMBOLS=0
SIGN_IDENTITY=""
FORMATS=(dmg)

usage() {
  cat <<'EOF'
打包 macOS 版本，可选 .app / dmg / zip。

用法：
  ./build/PackMac.sh                          # 默认 osx-arm64 + Release，出 dmg
  ./build/PackMac.sh -r osx-x64               # Intel 版
  ./build/PackMac.sh -f app -f zip            # 同时出 .app 目录与 zip（Sparkle 常用）
  ./build/PackMac.sh -e intl                  # 国际版：去掉清单里的 hf-mirror.com 镜像
  ./build/PackMac.sh --sign "Developer ID Application: Name (TEAMID)"
  ./build/PackMac.sh --bundle-id cn.example.glyphix
  ./build/PackMac.sh --skip-publish           # 复用 .tmp/macos/Glyphix，只重新组装
  ./build/PackMac.sh --keep-symbols           # 保留 pdb / 调试组件
  ./build/PackMac.sh --variant gpu            # 声明为 GPU 版：产物名加 _gpu，并校验随包运行时确有 GPU 后端
  ./build/PackMac.sh -n Glyphix-Nightly       # 自定义产物文件名前缀（只改 dmg/zip 名字，.app 内部结构不变）

选项：
  -r, --rid RID                 osx-arm64（默认）| osx-x64
  -c, --configuration NAME      Release（默认）| Debug
  -v, --version VERSION         覆盖版本号（默认取 Directory.Build.props 的 <Version>）
  -e, --edition EDITION         cn（默认）| intl
  -n, --name NAME               产物文件名前缀（默认 Glyphix）；只影响 dmg/zip，不改 .app 内部
      --bundle-id ID            Bundle ID（默认 cn.koudingke.glyphix）
      --variant cpu|gpu         版本标识，只进产物名，不改变推理路径
      --sign IDENTITY           签名身份；"-" 表示 ad-hoc（不写则跳过签名）
  -f, --format app|dmg|zip      可重复；不传则只出 dmg
      --skip-publish            复用 .tmp/macos/Glyphix，只重新组装
      --keep-symbols            保留 pdb / 调试组件
  -h, --help                    显示本帮助

随包资源（可选，默认全部随包；素材不进版本库）：
  -b, --bundled-models DIR     随包模型素材目录（默认 <仓库>/.res/bundled-models）
  -t, --bundled-runtimes DIR   随包运行时素材目录（默认 <仓库>/.res/bundled-runtimes）
  -M, --models LIST            只随包指定模型，逗号分隔：
                                 ppocr-v6-tiny             按 modelId
                                 ppocr-v6/ppocr-v6-tiny    按 engineId/modelId
  -R, --runtimes LIST          只随包指定运行时，逗号分隔：
                                 llama.cpp                 该运行时在本架构（--rid）的包
                                 llama.cpp/osx-arm64       显式 rid，必须与 --rid 一致
  选择表达式用 * 或不传表示全部。运行时只打当前架构的包；素材缺失只告警。

格式：app | dmg | zip
产物：.tmp/out/macos/
  <名称>_<版本>_<rid>.dmg                 后缀依次为版本（_intl）与标识（_gpu）
  <名称>_<版本>_<rid>.zip                 例：Glyphix_1.2.3_osx-arm64_intl_gpu.zip
  Glyphix.app                             （-f app，可直接拖进“应用程序”；名称固定）


依赖：macOS + Xcode Command Line Tools（codesign / ditto / hdiutil 均由系统自带）；
      跨平台交叉发布也可以出未签名 .app/zip，但 dmg 与签名必须在 macOS 上做。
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
    app|dmg|zip) return 0 ;;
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
    -n|--name) NAME="${2:-}"; shift 2
      # 只做产物文件名，不能带空格/斜杠，也不能以符号开头（否则命令行里像选项）。
      [[ "$NAME" =~ ^[A-Za-z0-9][A-Za-z0-9._-]*$ ]] \
        || fail "产物名只允许字母、数字、点、下划线和连字符，且不能以符号开头：$NAME" ;;
    -b|--bundled-models) BUNDLED_MODELS="${2:-}"; shift 2 ;;
    -t|--bundled-runtimes) BUNDLED_RUNTIMES="${2:-}"; shift 2 ;;
    -M|--models) MODELS="${2:-}"; shift 2 ;;
    -R|--runtimes) RUNTIMES="${2:-}"; shift 2 ;;
    --bundle-id) BUNDLE_ID="${2:-}"; shift 2 ;;
    --variant) VARIANT="${2:-}"; shift 2
      case "$VARIANT" in
        cpu|gpu) ;;
        *) fail "不支持的版本标识：$VARIANT（cpu | gpu）" ;;
      esac ;;
    --sign) SIGN_IDENTITY="${2:-}"; shift 2 ;;
    -f|--format) ADD_FORMAT="${2:-}"; shift 2
      valid_format "$ADD_FORMAT" || fail "不支持的格式：$ADD_FORMAT（app | dmg | zip）"
      if [[ "$FORMATS_SET" -eq 0 ]]; then FORMATS=(); FORMATS_SET=1; fi
      FORMATS+=("$ADD_FORMAT") ;;
    --skip-publish) SKIP_PUBLISH=1; shift ;;
    --keep-symbols) KEEP_SYMBOLS=1; shift ;;
    -h|--help) usage; exit 0 ;;
    *) fail "未知参数：$1（--help 查看用法）" ;;
  esac
done
[[ ${#FORMATS[@]} -gt 0 ]] || fail "没有指定打包格式"

case "$RID" in
  osx-arm64|osx-x64) ;;
  *) fail "不支持的架构：$RID（仅 osx-arm64 / osx-x64）" ;;
esac

[[ -n "$BUNDLE_ID" ]] || fail "Bundle ID 不能为空"
[[ "$BUNDLE_ID" =~ ^[A-Za-z0-9.-]+$ ]] || fail "Bundle ID 只允许字母、数字、点和连字符：$BUNDLE_ID"

if [[ -z "$VERSION" ]]; then
  VERSION="$(awk -F'[<>]' '/<Version>/ { print $3; exit }' "$REPO_ROOT/Directory.Build.props" | tr -d '[:space:]')"
fi
[[ -n "$VERSION" ]] || fail "没有版本号：请在 Directory.Build.props 声明 <Version> 或用 -v 指定。"
# CFBundleVersion / CFBundleShortVersionString 只接受两到三段点分数字。
[[ "$VERSION" =~ ^[0-9]+(\.[0-9]+){1,2}$ ]] || fail "macOS 版本号必须是 1.2 或 1.2.3 形式（当前：$VERSION）"

if [[ "$EDITION" == "intl" ]]; then
  UNDERSCORE_SUFFIX="_intl"
else
  UNDERSCORE_SUFFIX=""
fi

# 版本标识（cpu / gpu）只进产物名，用于区分分发物；推理走哪条路径由应用启动时探测决定。
VARIANT_UNDERSCORE=""
if [[ -n "$VARIANT" ]]; then
  VARIANT_UNDERSCORE="_$VARIANT"
fi

need_tool dotnet "安装 .NET 10 SDK：https://dotnet.microsoft.com/download"
if [[ ! -f "$INFO_PLIST" ]]; then
  fail "缺少 Info.plist 模板：$INFO_PLIST"
fi

echo "== 目标格式：${FORMATS[*]}（版本 $EDITION，$RID，标识 ${VARIANT:-未声明}，名称 $NAME）=="

echo "== 发布 $RID（$CONFIGURATION，自包含，版本 $EDITION）=="
if [[ "$SKIP_PUBLISH" -eq 0 ]]; then
  rm -rf "$PUBLISH_DIR" "$APP_DIR"
  dotnet publish "$REPO_ROOT/src/Glyphix.Desktop/Glyphix.Desktop.csproj" \
    -c "$CONFIGURATION" \
    -r "$RID" \
    --self-contained true \
    -p:PublishReadyToRun=false \
    -p:DebugType=None \
    -p:DebugSymbols=false \
    -p:GlyphixEdition="$EDITION" \
    -o "$PUBLISH_DIR"
else
  [[ -f "$PUBLISH_DIR/Glyphix" ]] || fail "暂存目录没有发布产物：$PUBLISH_DIR（去掉 --skip-publish 先发布一次）"
  echo "  复用已有产物：$PUBLISH_DIR"
fi

if [[ "$KEEP_SYMBOLS" -eq 1 ]]; then
  echo "== 精简：已跳过（--keep-symbols）=="
else
  echo "== 精简包内容 =="
  before="$(du -sk "$PUBLISH_DIR" | cut -f1)"
  deleted="$(find "$PUBLISH_DIR" -maxdepth 1 -type f \
    \( -name '*.pdb' -o -name 'libmscordaccore.dylib' -o -name 'libmscordbi.dylib' \
       -o -name 'libcoreclrtraceptprovider.dylib' \) \
    -print -delete)"
  if [[ -n "$deleted" ]]; then
    echo "$deleted" | sed "s|^$PUBLISH_DIR/|  删除 |"
  else
    echo "  没有可删的文件"
  fi
  after="$(du -sk "$PUBLISH_DIR" | cut -f1)"
  echo "  省 $(( (before - after) / 1024 )) MB（未压缩）"
fi

echo "== 随包模型 =="
rm -rf "$PUBLISH_DIR/bundled-models"
bundled_copy_models "$BUNDLED_MODELS" "$PUBLISH_DIR/bundled-models" "$MODELS"
if [[ "${BUNDLED_SOURCE_EMPTY:-1}" -eq 1 ]]; then
  echo "  跳过：未找到素材目录 $BUNDLED_MODELS（清单里 bundled 的模型将需要联网安装）"
else
  echo "  已附带 ${BUNDLED_MODEL_COUNT:-0} 个模型（$(find "$PUBLISH_DIR/bundled-models" -type f 2>/dev/null | wc -l | tr -d ' ') 个文件，$(du -sh "$PUBLISH_DIR/bundled-models" 2>/dev/null | cut -f1)）"
  bundled_report_missing_models
fi

echo "== 随包运行时 =="
rm -rf "$PUBLISH_DIR/bundled-runtimes"
bundled_copy_runtimes "$BUNDLED_RUNTIMES" "$PUBLISH_DIR/bundled-runtimes" "$RUNTIMES" "$RID"
if [[ -n "${BUNDLED_RID_MISMATCH:-}" ]]; then
  fail "运行时包只能随当前架构（$RID），以下选择项不匹配：$BUNDLED_RID_MISMATCH"
fi
if [[ "${BUNDLED_SOURCE_EMPTY:-1}" -eq 1 ]]; then
  echo "  跳过：未找到素材目录 $BUNDLED_RUNTIMES（共享运行时将需要联网安装或导入运行时包）"
else
  echo "  已附带 ${BUNDLED_RUNTIME_COUNT:-0} 个运行时（$(find "$PUBLISH_DIR/bundled-runtimes" -type f 2>/dev/null | wc -l | tr -d ' ') 个文件，$(du -sh "$PUBLISH_DIR/bundled-runtimes" 2>/dev/null | cut -f1)）"
  bundled_report_missing_runtimes
fi

# 标识与内容一致：标了 gpu 就必须真的带 GPU 后端库。
# 注意 macOS 的 llama.cpp 官方构建一律自带 libggml-metal.dylib，所以 cpu 标识不告警——
# 在 Apple 平台上「有 GPU 后端」是常态，标 cpu 只表示不承诺性能。
if [[ -n "$VARIANT" ]]; then
  gpu_libs=""
  if [[ -d "$PUBLISH_DIR/bundled-runtimes" ]]; then
    gpu_libs="$(find "$PUBLISH_DIR/bundled-runtimes" -type f \
      \( -name 'libggml-metal.dylib' -o -name 'ggml-metal.metal' \
         -o -name 'libggml-cuda*' -o -name 'libggml-vulkan*' -o -name 'libggml-hip*' \) \
      2>/dev/null | head -n 3 || true)"
  fi
  if [[ "$VARIANT" == "gpu" ]]; then
    if [[ "${BUNDLED_RUNTIME_COUNT:-0}" -eq 0 ]]; then
      echo "  提示：标识为 gpu 但未随包运行时；GPU 版需用户自行导入，导入后启动即启用"
    elif [[ -z "$gpu_libs" ]]; then
      fail "标识为 gpu，但随包的运行时里找不到 GPU 后端库（libggml-metal.dylib 等）
  随包目录：$(find "$PUBLISH_DIR/bundled-runtimes" -maxdepth 3 -type d 2>/dev/null | tr '\n' ' ')
  改用 GPU 版运行时素材，或去掉 --variant gpu。"
    else
      echo "  标识 gpu：随包运行时含 GPU 后端库（$(echo "$gpu_libs" | tr '\n' ' ')）"
    fi
  fi
fi

echo "== 组装 Glyphix.app =="
rm -rf "$APP_DIR"
mkdir -p "$APP_DIR/Contents/MacOS" "$APP_DIR/Contents/Resources"
cp -a "$PUBLISH_DIR/." "$APP_DIR/Contents/MacOS/"

COPYRIGHT="Copyright © $(date +%Y) koudingke"
sed -e "s|__VERSION__|$VERSION|g" -e "s|__BUNDLE_ID__|$BUNDLE_ID|g" \
  -e "s|__COPYRIGHT__|$COPYRIGHT|g" \
  "$INFO_PLIST" > "$APP_DIR/Contents/Info.plist"
printf 'APPL????' > "$APP_DIR/Contents/PkgInfo"

if [[ -f "$ICNS" ]]; then
  cp "$ICNS" "$APP_DIR/Contents/Resources/AppIcon.icns"
  echo "  已附带图标：Contents/Resources/AppIcon.icns"
else
  echo "  警告：缺少 $ICNS"
  echo "        先在任意平台运行 dotnet run build/IconGen.cs 生成并入库（macOS 出包不依赖 SkiaSharp）"
fi

# 许可与第三方声明按 Apple 约定放 Contents/Resources（可执行目录只放程序与其依赖）
mkdir -p "$APP_DIR/Contents/Resources/licenses"
for doc in LICENSE NOTICE THIRD-PARTY-NOTICES.md; do
  if [[ -f "$APP_DIR/Contents/MacOS/$doc" ]]; then
    mv "$APP_DIR/Contents/MacOS/$doc" "$APP_DIR/Contents/Resources/"
  fi
done
if [[ -d "$APP_DIR/Contents/MacOS/licenses" ]]; then
  cp -a "$APP_DIR/Contents/MacOS/licenses/." "$APP_DIR/Contents/Resources/licenses/"
  rm -rf "$APP_DIR/Contents/MacOS/licenses"
fi
echo "  已附带许可文件：Contents/Resources/{LICENSE,NOTICE,THIRD-PARTY-NOTICES.md,licenses/}"

chmod +x "$APP_DIR/Contents/MacOS/Glyphix"
# 让 Finder/LaunchServices 重新读取新图标（只影响本机）。
touch "$APP_DIR" 2>/dev/null || true

# 模型与运行时在 .app 内是只读素材：应用启动后复制到 ~/Library/Application Support/Glyphix，
# 不写签名包内部（写进去会破坏代码签名并让公证校验失败）。
if [[ -d "$APP_DIR/Contents/MacOS/bundled-models" || -d "$APP_DIR/Contents/MacOS/bundled-runtimes" ]]; then
  echo "  随包资源位于 Contents/MacOS，首次启动就位到 ~/Library/Application Support/Glyphix"
fi

if [[ -n "$SIGN_IDENTITY" ]]; then
  echo "== 签名 =="
  need_tool codesign "安装 Xcode Command Line Tools：xcode-select --install"
  if [[ "$SIGN_IDENTITY" == "-" ]]; then
    codesign --force --deep --sign - "$APP_DIR"
  else
    codesign --force --deep --options runtime --timestamp --sign "$SIGN_IDENTITY" "$APP_DIR"
  fi
  codesign --verify --deep --strict --verbose=2 "$APP_DIR"
  echo "  已签名：$SIGN_IDENTITY"
else
  echo "== 签名：已跳过（未签名的包分发给他人会被 Gatekeeper 拦截）=="
fi

sha256_of() {
  if command -v shasum >/dev/null 2>&1; then
    shasum -a 256 "$1" | cut -d' ' -f1
  else
    sha256sum "$1" | cut -d' ' -f1
  fi
}

report() {
  local path="$1"
  [[ -e "$path" ]] || fail "没有生成产物：$path"
  echo "完成：$path（$(du -m "$path" | cut -f1) MB）"
  [[ -f "$path" ]] && echo "SHA-256：$(sha256_of "$path")"
}

mkdir -p "$OUTPUT_DIR"

pack_app() {
  echo "== 输出 .app =="
  # .app 目录名是 bundle 身份的一部分（与 Info.plist / 可执行名绑定），不随 --name 改变。
  local out="$OUTPUT_DIR/Glyphix.app"
  if [[ "$NAME" != "Glyphix" ]]; then
    echo "  提示：--name 只改 dmg/zip 文件名，.app 目录仍为 Glyphix.app"
  fi
  rm -rf "$out"
  cp -a "$APP_DIR" "$out"
  report "$out"
  echo "部署：拖进“应用程序”（或任意目录）后双击"
}

pack_zip() {
  echo "== 打包 zip =="
  need_tool ditto "macOS 自带；请在 macOS 上出 zip"
  local out="$OUTPUT_DIR/${NAME}_${VERSION}_${RID}${UNDERSCORE_SUFFIX}${VARIANT_UNDERSCORE}.zip"
  rm -f "$out"
  ditto -c -k --sequesterRsrc --keepParent "$APP_DIR" "$out"
  report "$out"
  echo "解压：unzip $(basename "$out") → 把 Glyphix.app 拖进“应用程序”"
}

pack_dmg() {
  echo "== 打包 dmg =="
  need_tool hdiutil "macOS 自带；dmg 只能在 macOS 上打"
  local root="$WORK_DIR/dmg"
  local out="$OUTPUT_DIR/${NAME}_${VERSION}_${RID}${UNDERSCORE_SUFFIX}${VARIANT_UNDERSCORE}.dmg"

  rm -rf "$root"
  mkdir -p "$root"
  cp -a "$APP_DIR" "$root/"
  ln -s /Applications "$root/Applications"

  rm -f "$out"
  hdiutil create -volname "Glyphix" -srcfolder "$root" -ov -format UDZO "$out"
  report "$out"
  echo "安装：打开 dmg，把 Glyphix 拖进 Applications"
}

for format in "${FORMATS[@]}"; do
  case "$format" in
    app) pack_app ;;
    zip) pack_zip ;;
    dmg) pack_dmg ;;
  esac
done

echo
echo "产物目录：$OUTPUT_DIR"
