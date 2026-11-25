# 资源下载：模型与运行时

Glyphix 安装包不含识别模型。要开始识别，需要从**资源下载页**取两类资源，下载后拖进应用：

- **模型**：真正负责认字和看懂版面的部分（PP-OCRv6、MiniCPM-OCR、PaddleOCR-VL、Xiaomi-OCR、PP-DocLayoutV3）。不分系统，Windows / macOS / Linux 通用。
- **运行时**：只有视觉大模型（MiniCPM-OCR、PaddleOCR-VL、Xiaomi-OCR）才需要，相当于它们的工作环境。分系统和架构，Windows 的包不能拿到 macOS / Linux 用。

---

## 一、导入：把下载的包拖进应用

1. 启动 Glyphix。
2. 把 `.zip` 拖到窗口任意位置；也可以用「引擎中心」右上角的「导入离线包」选择文件，运行时用「共享运行时」里的「导入运行时包」。
3. 应用自动判断是模型包还是运行时包，确认文件完整后安装到本地。
4. 卡片显示「已安装」就能用了。

要注意：

- 只认应用打包好的离线包。自己把 `.gguf`、`.onnx` 压成 zip 不会被识别。
- 运行时包只适用于本平台，导入别的系统的包会提示「该运行时包面向其他平台」。
- 导入失败多半是下载不完整、磁盘空间不足或文件损坏，重新下载再试。

---

## 二、要不要装运行时

| 识别引擎 | 是否要装运行时 |
|---|---|
| PP-OCRv6、PP-DocLayoutV3 | 不用，导入模型即可 |
| MiniCPM-OCR、PaddleOCR-VL、Xiaomi-OCR | 要，先装运行时再导模型 |

打开「引擎中心」，看右侧「共享运行时」：

- 「已安装」：直接导入视觉大模型的模型包即可。
- 「未安装」：先按第三节表格导入本平台的运行时包。
- 「当前平台没有可安装的运行时包」：系统不是 x64，请换 64 位 x64 机器。

部分安装包自带运行时，首次启动就显示「已安装」，不用再导入。

---

## 三、资源包下载

### 运行时包

只有视觉大模型需要；一台机器装一个就够。没有独立显卡选 CPU 版，有显卡可选 CUDA、Vulkan 版。

| 序号 | 运行时包（文件名） | 大小 | 适用平台 | 夸克网盘 | 百度网盘 |
|---|---|---|---|---|---|
| 1 | `llama.cpp-cpu-b12675-win-x64.zip`（CPU 版，通用） | 约 24 MB | Windows x64 | 【待补充】 | 【待补充】 |
| 2 | `llama.cpp-vulkan-b12675-win-x64.zip`（Vulkan 版，有显卡更快） | 约 37 MB | Windows x64 | 【待补充】 | 【待补充】 |

- 版本号（`b12675`）会随应用升级变化，包名以资源下载页为准。
- 上面是 Windows x64 的例子；其他系统把 `win-x64` 换成 `linux-x64` / `osx-x64`，是否有对应包看下载页。
- 换版本前先在「共享运行时」移除旧的，再导入新的，别让两份同时存在。

### 模型包

列出的就是下载页上的文件名，拖进应用即可，不用解压、不用改名。大小为压缩包体积，内存是大概需求（页面越大、同时处理越多越吃内存）。

| 序号 | 模型包（文件名） | 大小 | 内存 | 夸克网盘 | 百度网盘 |
|---|---|---|---|---|---|
| 1 | `ppocr-v6-tiny-6.0.0.zip`（PP-OCRv6 Tiny，最快，小字略弱） | 6.3 MB | 1 GB | 【待补充】 | 【待补充】 |
| 2 | `ppocr-v6-small-6.0.0.zip`（PP-OCRv6 Small，**日常推荐**，又快又准） | 31.2 MB | 1–2 GB | 【待补充】 | 【待补充】 |
| 3 | `ppocr-v6-medium-6.0.0.zip`（PP-OCRv6 Medium，小字、扫描件更稳） | 138.7 MB | 2 GB | 【待补充】 | 【待补充】 |
| 4 | `ppdoclayout-v3-onnx-1.0.0.zip`（PP-DocLayoutV3，分栏排版必备） | 124.5 MB | 1 GB | 【待补充】 | 【待补充】 |
| 5 | `minicpm-ocr-1-0-q4km-1.0.0.zip`（MiniCPM-OCR Q4，**推荐**，体积与精度平衡） | 1363.9 MB | 4–6 GB | 【待补充】 | 【待补充】 |
| 6 | `minicpm-ocr-1-0-q6k-1.0.0.zip`（MiniCPM-OCR Q6，更准） | 1459.7 MB | 6–8 GB | 【待补充】 | 【待补充】 |
| 7 | `minicpm-ocr-1-0-q8-1.0.0.zip`（MiniCPM-OCR Q8，接近原版） | 1633.3 MB | 8–10 GB | 【待补充】 | 【待补充】 |
| 8 | `minicpm-ocr-1-0-f16-1.0.0.zip`（MiniCPM-OCR F16，最准，内存要求高） | 2305.3 MB | 12–16 GB | 【待补充】 | 【待补充】 |
| 9 | `paddleocr-vl-16-gguf-q4km-1.6.0.zip`（PaddleOCR-VL Q4，**推荐**，表格公式好） | 1127.2 MB | 4–6 GB | 【待补充】 | 【待补充】 |
| 10 | `paddleocr-vl-16-gguf-q6k-1.6.0.zip`（PaddleOCR-VL Q6，更准） | 1208.4 MB | 6–8 GB | 【待补充】 | 【待补充】 |
| 11 | `paddleocr-vl-16-gguf-q8-1.6.0.zip`（PaddleOCR-VL Q8，接近原版） | 1316.2 MB | 8–10 GB | 【待补充】 | 【待补充】 |
| 12 | `paddleocr-vl-16-gguf-1.6.0.zip`（PaddleOCR-VL F16，最准，内存要求高） | 1733.3 MB | 12–16 GB | 【待补充】 | 【待补充】 |
| 13 | `xiaomi-ocr-0-gguf-q4km-1.0.0.zip`（Xiaomi-OCR Q4，**推荐**，体积小、速度快） | 702.5 MB | 4 GB | 【待补充】 | 【待补充】 |
| 14 | `xiaomi-ocr-0-gguf-q6k-1.0.0.zip`（Xiaomi-OCR Q6，更准） | 798.3 MB | 6 GB | 【待补充】 | 【待补充】 |
| 15 | `xiaomi-ocr-0-gguf-bf16-1.0.0.zip`（Xiaomi-OCR BF16，最准） | 1644.2 MB | 12 GB+ | 【待补充】 | 【待补充】 |

- 第 5 行起是视觉大模型，要先装好运行时再导入。
- 刚开始只装第 2 行就够用；要识别表格、公式，再装第 9 行。
- 同一引擎装了多个档位时，应用优先用体积小的那个；想换档位，卸载不用的即可。
- 模型均为 Apache-2.0 许可，商用前请自行确认。

---

## 四、存储位置与清理

| 内容 | 默认位置 |
|---|---|
| 模型 | Windows 绿色包（免安装版）：程序目录下 `models/`；macOS：`~/Library/Application Support/Glyphix/models`；Linux：`~/.local/share/glyphix/models` |
| 运行时 | 同上，在 `runtimes/` 目录 |
| 日志 | `%AppData%\Glyphix`（Windows）、`~/Library/Logs/Glyphix`（macOS）、`~/.local/share/glyphix`（Linux） |

- 设置过 `GLYPHIX_HOME` 时，模型、运行时、配置都在该目录下。
- 清理最安全的做法：在「引擎中心」对应档位点「卸载」。手动删只需删程序目录里的 `models` / `runtimes`，别删正在用的模型。
- 占用估算：PP-OCRv6 Small + 版面模型约 160 MB；MiniCPM-OCR Q4 加 CPU 运行时约 1.4 GB；换 CUDA 版再加约 0.7 GB。