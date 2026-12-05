# 模型与运行时

Glyphix 完全离线运行：**引擎**负责识别，**模型**提供权重，视觉语言类引擎还需要共享的**运行时**（llama.cpp）。
应用本身不带模型，装一次之后不再需要联网。

[English](models.md)

## 两类安装包

| | 模型包 | 运行时包 |
| --- | --- | --- |
| 内容 | 模型权重（`.onnx` / `.gguf`）加清单 | 某一平台与后端对应的 llama.cpp 原生库 |
| 谁需要 | 所有引擎 | 仅视觉语言类引擎：MiniCPM-OCR、PaddleOCR-VL、PaddleOCR-VL 1.8、Xiaomi-OCR |
| 体积 | 6 MB – 2.3 GB | 25 MB（CPU）– 700 MB（CUDA，含依赖库） |
| 是否区分平台 | 不区分，任何平台通用 | 区分，Windows 的包不能用于 Linux / macOS |
| 格式 | 应用「导出」生成的 `.zip` | 应用「导出」生成的 `.zip` |

## 从哪里下载

- **国际版**：打开「引擎中心」，在模型或共享运行时上点「安装」，应用直接从 `huggingface.co` / `github.com`
  下载（不稳定时在「设置 → 代理」配置代理）。
- **中国版**：应用内不提供在线下载，请从 [xkapps.cn](https://www.xkapps.cn/apps/glyphix/download) 下载离线包后导入。
- **直链下载**：所有离线包同时发布在 GitHub 的
  [`models` Release](https://github.com/ke1020/Glyphix/releases/tag/models)（国内访问 GitHub 可能需代理）。

几条途径给出的都是应用「导出」生成的同一种离线包，导入方式完全一致。

## 该选哪个模型？

`PP-OCRv6` 速度最快，适合常规印刷体文档；视觉语言模型能读表格、公式、键值与复杂版式，代价是包大、速度慢。

| 引擎 | 擅长 | 档位（约） | 运行时 |
| --- | --- | --- | --- |
| PP-OCRv6 | 常规印刷体，最快 | Tiny 6.3 MB / Small 31 MB / Medium 139 MB | 不需要（ONNX） |
| PP-DocLayout V3 / V4 | 扫描件版面分析（可选增强） | V3 125 MB / V4 131 MB | 不需要（ONNX） |
| MiniCPM-OCR | 表格、公式、键值、复杂版面 | Q4_K_M 1.36 GB / Q6_K 1.46 GB / Q8_0 1.63 GB / F16 2.3 GB | llama.cpp |
| PaddleOCR-VL | 同样的能力，速度 / 质量取向不同 | Q4_K_M 1.13 GB / Q6_K 1.21 GB / Q8_0 1.32 GB / F16 1.73 GB | llama.cpp |
| PaddleOCR-VL 1.8 | 更新的视觉语言模型 | F16 1.73 GB | llama.cpp |
| Xiaomi-OCR | 较轻量的视觉语言模型 | Q4_K_M 703 MB / Q6_K 798 MB / BF16 1.64 GB | llama.cpp |

- 日常文本用 **PP-OCRv6 Small**；复杂文档选任一 **Q4_K_M** 档视觉语言模型。
- 同一引擎可同时装多个档位，识别时默认用已安装档位中精度最高的那个。

## 怎么安装

1. **模型包**：把 `.zip` 拖到窗口任意位置，或在「引擎中心」点「导入离线包」。应用按包内清单自动识别类型。
2. **运行时包**：仅视觉语言类引擎需要。在「引擎中心」的共享运行时区块点「安装运行时」，或在该区块导入运行时
   `.zip`。装一次即可，该类引擎共用。
3. 回到「引擎中心」，对应模型显示「已安装」即可在任务中选择。

## 注意点

- 下载会按应用清单里的 `sha256` 校验，导入也会校验包内容；导入失败多为下载不完整，重新下载后再试。
- 导入期间磁盘需留出约两倍包体积的空间。
- 运行时包按平台和后端（CPU / Vulkan / CUDA）区分，要选与本机匹配的；CUDA 包还需要对应的 NVIDIA 驱动。
- GitHub Release 单个附件上限 2 GiB，因此最大的 F16 档走[官网下载页](https://www.xkapps.cn/apps/glyphix/download)分发，不在 `models` Release 里。
