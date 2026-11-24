#!/usr/bin/env bash
# 随包资源的选择与复制（Linux / macOS 出包脚本共用）。
#
# 源目录布局（与应用运行时读取的布局一致，不进版本库；随包素材统一放在 .res 下）：
#   .res/bundled-models/{engineId}/{modelId}/{version}/**
#   .res/bundled-runtimes/{kind}/{rid}/**
#
# 运行时还额外接受「应用里导出的运行时包」目录，免去手工摊 payload：
#   .res/bundled-runtimes/<任意名字>/glyphix-runtime.json + payload/**
# 按清单里的 kind/rid 落到 {kind}/{rid}/，只取本平台（--rid）的包；.zip 形式的需先解压。
#
# 选择表达式（--models / --runtimes）：
#   *                    全部（默认）
#   模型：ppocr-v6-tiny              按 modelId
#         ppocr-v6/ppocr-v6-tiny     按 engineId/modelId
#   运行时：llama.cpp                 该运行时在本平台的包（自动按 --rid 过滤）
#           llama.cpp/linux-x64       显式指定 rid（必须与 --rid 一致，否则报错）
#
# 约定：函数结果放在全局变量里，调用方读取；本文件兼容 macOS 自带的 bash 3.2
# （不使用 mapfile / declare -A）。

# 把逗号分隔的选择表达式规范化为空格分隔的项，写入 BUNDLED_SELECTORS（全局字符串）。
# 空表达式或 * 视为 *。
bundled_parse_selectors() {
  local spec="${1:-}"
  spec="$(printf '%s' "$spec" | tr -d '[:space:]')"
  if [[ -z "$spec" || "$spec" == "*" ]]; then
    BUNDLED_SELECTORS="*"
    return 0
  fi
  BUNDLED_SELECTORS="$(printf '%s' "$spec" | tr ',' ' ')"
}

# bundled_copy_models <源目录> <目标目录> <选择表达式>
# 结果：BUNDLED_MODEL_COUNT / BUNDLED_MISSING / BUNDLED_SOURCE_EMPTY
bundled_copy_models() {
  local src="$1" dest="$2" spec="${3:-}"
  BUNDLED_MODEL_COUNT=0
  BUNDLED_MISSING=""
  BUNDLED_SOURCE_EMPTY=0

  # 只拷贝被显式选择到的 {engine}/{model} 目录（version 目录整体保留）。
  if [[ ! -d "$src" ]]; then
    BUNDLED_SOURCE_EMPTY=1
    return 0
  fi

  bundled_parse_selectors "$spec"
  local selectors="$BUNDLED_SELECTORS"
  local engine_dir model_dir engine model selector matched
  for engine_dir in "$src"/*/; do
    [[ -d "$engine_dir" ]] || continue
    engine="$(basename "$engine_dir")"
    for model_dir in "$engine_dir"*/; do
      [[ -d "$model_dir" ]] || continue
      model="$(basename "$model_dir")"
      matched=0
      for selector in $selectors; do
        if [[ "$selector" == "*" || "$selector" == "$model" || "$selector" == "$engine/$model" ]]; then
          matched=1
          break
        fi
      done
      [[ "$matched" -eq 1 ]] || continue

      mkdir -p "$dest/$engine"
      cp -a "$model_dir" "$dest/$engine/"
      BUNDLED_MODEL_COUNT=$((BUNDLED_MODEL_COUNT + 1))
      echo "  模型：$engine/$model"
    done
  done

  # 显式选择但源目录里没有的项：逐个报出来，避免“以为打进去了”。
  for selector in $selectors; do
    [[ "$selector" == "*" ]] && continue
    local found=0
    for engine_dir in "$src"/*/; do
      [[ -d "$engine_dir" ]] || continue
      engine="$(basename "$engine_dir")"
      for model_dir in "$engine_dir"*/; do
        [[ -d "$model_dir" ]] || continue
        model="$(basename "$model_dir")"
        if [[ "$selector" == "$model" || "$selector" == "$engine/$model" ]]; then
          found=1
          break 2
        fi
      done
    done
    [[ "$found" -eq 1 ]] || BUNDLED_MISSING="$BUNDLED_MISSING $selector"
  done
}

# bundled_unpack_payload <payload 目录> <目标目录>
# payload 里常带一层发行包根目录（llama-b11960/）：上移一层，与在线安装、包导入的布局对齐。
bundled_unpack_payload() {
  local payload="$1" dst="$2"
  # runtime.json 是导出那台机器的安装记录：不参与「单层根目录」判断，也不随包走——
  # 少了它，payload/llama-b11960/ 这种单层根目录才能被识别并上移。
  local entries only
  entries="$(find "$payload" -mindepth 1 -maxdepth 1 ! -name 'runtime.json' | wc -l | tr -d '[:space:]')"
  only="$(find "$payload" -mindepth 1 -maxdepth 1 ! -name 'runtime.json' -print -quit)"

  if [[ "$entries" -eq 1 && -d "$only" ]]; then
    cp -a "$only"/. "$dst"/
    return 0
  fi

  find "$payload" -mindepth 1 -maxdepth 1 ! -name 'runtime.json' -exec cp -a {} "$dst"/ \;
}

# bundled_copy_exported_runtimes <源目录> <目标目录> <选择表达式> <目标RID>
# 支持把「应用里导出的运行时包」直接当随包素材，不必手工摊 payload：
#   <src>/<任意名字>/glyphix-runtime.json + payload/**
# 清单里记着 kind 与 rid，据此落到 dest/{kind}/{rid}/，与手写布局一致。
# 结果：BUNDLED_RUNTIME_COUNT / BUNDLED_EXPORTED
bundled_copy_exported_runtimes() {
  local src="$1" dest="$2" spec="$3" target_rid="$4"
  BUNDLED_RUNTIME_COUNT=0
  BUNDLED_EXPORTED=""

  bundled_parse_selectors "$spec"
  local selectors="$BUNDLED_SELECTORS"
  local pkg manifest kind rid selector matched
  for pkg in "$src"/*/; do
    [[ -d "$pkg" ]] || continue
    manifest="$pkg/glyphix-runtime.json"
    [[ -f "$manifest" ]] || continue
    [[ -d "$pkg/payload" ]] || continue

    # 清单是机器生成的扁平结构，直接取首个 kind/rid（不引入 jq 依赖）。
    kind="$(sed -n 's/.*"kind"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' "$manifest" | head -n1)"
    rid="$(sed -n 's/.*"rid"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' "$manifest" | head -n1)"
    if [[ -z "$kind" || -z "$rid" ]]; then
      echo "  警告：导出包清单缺少 kind/rid，已跳过：$(basename "$pkg")"
      continue
    fi

    # 导出包按平台区分：别的平台的包留在素材目录里也不要紧，本次不出。
    [[ "$rid" == "$target_rid" ]] || continue

    matched=0
    for selector in $selectors; do
      case "$selector" in
        '*'|"$kind"|"$kind/$rid") matched=1 ;;
      esac
    done
    [[ "$matched" -eq 1 ]] || continue

    mkdir -p "$dest/$kind/$rid"
    bundled_unpack_payload "$pkg/payload" "$dest/$kind/$rid"
    # 导出包里的 runtime.json 是导出那台机器的安装记录，随包时由应用重新生成。
    rm -f "$dest/$kind/$rid/runtime.json"
    BUNDLED_RUNTIME_COUNT=$((BUNDLED_RUNTIME_COUNT + 1))
    BUNDLED_EXPORTED="$BUNDLED_EXPORTED $kind/$rid"
    echo "  运行时：$kind/$rid（来自导出包 $(basename "$pkg")）"
  done
}

# bundled_copy_runtimes <源目录> <目标目录> <选择表达式> <目标RID>
# 结果：BUNDLED_RUNTIME_COUNT / BUNDLED_MISSING / BUNDLED_RID_MISMATCH / BUNDLED_SOURCE_EMPTY
# 只拷贝 {kind}/{target-rid}：运行时按平台分发，跨平台的二进制放进去也用不上。
bundled_copy_runtimes() {
  local src="$1" dest="$2" spec="${3:-}" target_rid="$4"
  BUNDLED_RUNTIME_COUNT=0
  BUNDLED_MISSING=""
  BUNDLED_RID_MISMATCH=""
  BUNDLED_SOURCE_EMPTY=0

  if [[ ! -d "$src" ]]; then
    BUNDLED_SOURCE_EMPTY=1
    return 0
  fi

  # 先吃「应用导出的运行时包」目录，再按手写的 {kind}/{rid} 布局补齐。
  bundled_copy_exported_runtimes "$src" "$dest" "$spec" "$target_rid"
  local exported_count="$BUNDLED_RUNTIME_COUNT"
  local exported="$BUNDLED_EXPORTED"
  BUNDLED_RUNTIME_COUNT=0

  bundled_parse_selectors "$spec"
  local selectors="$BUNDLED_SELECTORS"
  local kind_dir kind selector rid selected matched

  for kind_dir in "$src"/*/; do
    [[ -d "$kind_dir" ]] || continue
    kind="$(basename "$kind_dir")"
    selected=""
    matched=0

    for selector in $selectors; do
      case "$selector" in
        '*'|"$kind")
          matched=1
          selected="$selected $target_rid"
          ;;
        "$kind"/*)
          matched=1
          rid="${selector#*/}"
          if [[ "$rid" == "$target_rid" ]]; then
            selected="$selected $rid"
          else
            BUNDLED_RID_MISMATCH="$BUNDLED_RID_MISMATCH $selector"
          fi
          ;;
      esac
    done
    [[ "$matched" -eq 1 ]] || continue

    # 去重后逐个复制
    local seen=""
    for rid in $selected; do
      [[ " $seen " == *" $rid "* ]] && continue
      seen="$seen $rid"

      if [[ ! -d "$kind_dir/$rid" ]]; then
        # 已经由「导出的运行时包」补上的，不再算缺失。
        if [[ " $exported " == *" $kind/$rid "* ]]; then
          continue
        fi
        BUNDLED_MISSING="$BUNDLED_MISSING $kind/$rid"
        continue
      fi

      mkdir -p "$dest/$kind"
      cp -a "$kind_dir/$rid" "$dest/$kind/"
      BUNDLED_RUNTIME_COUNT=$((BUNDLED_RUNTIME_COUNT + 1))
      echo "  运行时：$kind/$rid"
    done
  done

  BUNDLED_RUNTIME_COUNT=$((BUNDLED_RUNTIME_COUNT + exported_count))

  # 一个都没打包到、素材目录里却只有 .zip：说明是导出包还没解压。
  if [[ "$BUNDLED_RUNTIME_COUNT" -eq 0 ]] && compgen -G "$src/*.zip" >/dev/null; then
    echo "  提示：素材目录里只有 .zip 形式的运行时包，脚本不解压；先解压成目录再随包。"
  fi
}

# bundled_report_models / bundled_report_runtimes：统一打印结果与告警。
# 摘要里的体积由调用方用 du 统计（脚本各自的 STAGING 布局不同）。
bundled_report_missing_models() {
  [[ -n "${BUNDLED_MISSING:-}" ]] || return 0
  echo "  警告：源目录里找不到这些模型选择项：$BUNDLED_MISSING"
}

bundled_report_missing_runtimes() {
  [[ -n "${BUNDLED_MISSING:-}" ]] || return 0
  echo "  警告：源目录里找不到这些运行时选择项：$BUNDLED_MISSING"
}
