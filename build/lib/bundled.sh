#!/usr/bin/env bash
# 随包资源的选择与复制（Linux / macOS 出包脚本共用）。
#
# 源目录布局（与应用运行时读取的布局一致，不进版本库；随包素材统一放在 .res 下）：
#   .res/bundled-models/{engineId}/{modelId}/{version}/**
#   .res/bundled-runtimes/{kind}/{rid}/**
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
        BUNDLED_MISSING="$BUNDLED_MISSING $kind/$rid"
        continue
      fi

      mkdir -p "$dest/$kind"
      cp -a "$kind_dir/$rid" "$dest/$kind/"
      BUNDLED_RUNTIME_COUNT=$((BUNDLED_RUNTIME_COUNT + 1))
      echo "  运行时：$kind/$rid"
    done
  done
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
