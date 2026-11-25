# Models and Runtimes

The Glyphix application is small; recognition power comes from two kinds of resources:

- **Models** — the weights used by the engines (PP-OCRv6, MiniCPM-OCR, PaddleOCR-VL, Xiaomi-OCR, PP-DocLayoutV3). They are platform-independent: one download works on Windows, macOS, and Linux.
- **Shared runtime** — the llama.cpp subprocess (with a CPU or GPU backend) used by the VLM engines. It is platform-specific: a Windows package will not run on macOS or Linux.

Three ways to get them:

| Method | Best for | How |
|---|---|---|
| In-app install | Machines with internet access | **Engines** → pick engine → pick tier → **Install**; download, verify, extract are automatic |
| Offline package | Air-gapped networks, slow links, fleet deployment | Import a `.zip` exported elsewhere by dropping it onto the window |
| Mirror download | Restrictive networks | Distributor-provided packages (China build publishes a mirror table) |

---

## 1. In-app install (recommended)

### 1.1 Check the runtime first

Open **Engines** and look at the **Shared runtime** section:

- **Not installed**: click **Install runtime**. The default is the recommended variant for your platform (CPU on Windows/Linux, Metal on macOS).
- **Installed**: the runtime is ready. “Used by MiniCPM-OCR, PaddleOCR-VL…” lists dependent engines.
- **No runtime package for this platform**: the official manifest has no build for it (currently arm64 and some macOS versions). Import a matching package.

If you have a discrete GPU, choose a different backend under **Select variant** before installing (section 2). Switching or reinstalling replaces the current runtime; stop running tasks first.

### 1.2 Install models

Select an engine on the left (e.g. **MiniCPM-OCR**) to see its tiers:

- **Install** downloads with progress on the card; **Cancel download** stops it.
- Installed tiers offer **Update**, **Remove**, and **Export**; several tiers can coexist per engine.
- Recognition uses the **first installed tier in manifest order** (usually `Q4_K_M`). Remove tiers you do not want in order to change the default.
- Tiers marked **Bundled** ship with the installer and appear automatically on first run. If removed, they are not restored on the next launch; click **Install** to bring one back.

### 1.3 Layout model (optional)

**Preserve layout** depends on **PP-DocLayoutV3**. Without it the switch is disabled with a hint; with it, each page costs one extra layout pass.

---

## 2. Shared runtime and GPU backends

The runtime is llama.cpp `b12675`. Sizes below are compressed; extracted sizes are close. Keep roughly twice the size free before installing.

### Windows (x64)

| Backend | Size | Use |
|---|---|---|
| CPU | 24 MB | No GPU; best compatibility |
| CUDA 12.4 | 342 MB + 373 MB CUDA libraries | NVIDIA with CUDA 12.x drivers |
| CUDA 13.5 | 215 MB + 407 MB libraries | NVIDIA with newer drivers |
| Vulkan | 37 MB | Any NVIDIA / AMD / Intel GPU; slower than vendor backends |
| ROCm 10.0 | 271 MB | AMD GPUs (limited model support) |
| SYCL | 165 MB | Intel Arc / iGPU; needs oneAPI runtime |
| OpenVINO 2026.4.1 | 101 MB | Intel CPU / GPU / NPU |

### Linux (x64)

| Backend | Size | Use |
|---|---|---|
| CPU | 22 MB | Universal |
| CUDA 12.8 | 210 MB + 567 MB libraries | NVIDIA |
| CUDA 13.5 | 214 MB + 423 MB libraries | NVIDIA with newer drivers |
| Vulkan | 35 MB | Generic GPU acceleration |
| ROCm 10.0 | 263 MB | AMD |
| SYCL FP16 / FP32 | 66 MB each | Intel GPUs |
| OpenVINO 2026.4.1 | 118 MB | Intel |

### macOS

| Backend | Size | Use |
|---|---|---|
| Metal (osx-x64 package) | 12 MB | Intel Macs; Apple Silicon runs it through Rosetta |
| Native Apple Silicon package | — | Not in the manifest yet; import a matching runtime package |

> CUDA, ROCm, SYCL, and OpenVINO builds require the matching driver or runtime libraries. If a library is missing, the engine fails to start and the log states which one. Vulkan is the pragmatic fallback when vendor backends are unavailable.

---

## 3. Model tiers and sizes

Sizes are the sum of model files; memory figures are practical estimates including inference caches and vary with page size and concurrency.

| Engine | Tier | Size | Memory | Notes |
|---|---|---|---|---|
| PP-OCRv6 | Tiny | 6.3 MB | 1 GB | Fast, good for a first try; weaker on small or dense text |
| PP-OCRv6 | Small | 31.2 MB | 1–2 GB | **Everyday choice**; best speed/accuracy balance |
| PP-OCRv6 | Medium | 138.7 MB | 2 GB | Better on dense small text and poor scans |
| PP-DocLayoutV3 | — | 124.5 MB | 1 GB | Layout analysis for **Preserve layout** |
| MiniCPM-OCR | Q4_K_M | 1363.9 MB | 4–6 GB | **Recommended**; balanced |
| MiniCPM-OCR | Q6_K | 1459.7 MB | 6–8 GB | Higher accuracy |
| MiniCPM-OCR | Q8_0 | 1633.3 MB | 8–10 GB | Near-lossless |
| MiniCPM-OCR | F16 | 2305.3 MB | 12–16 GB | Maximum accuracy, heavy |
| PaddleOCR-VL | Q4_K_M | 1127.2 MB | 4–6 GB | **Recommended**; strong on tables and formulas |
| PaddleOCR-VL | Q6_K | 1208.4 MB | 6–8 GB | Higher accuracy |
| PaddleOCR-VL | Q8_0 | 1316.2 MB | 8–10 GB | Near-lossless |
| PaddleOCR-VL | F16 | 1733.3 MB | 12–16 GB | Maximum accuracy |
| Xiaomi-OCR | Q4_K_M | 702.5 MB | 4 GB | **Recommended**; smallest and fastest |
| Xiaomi-OCR | Q6_K | 798.3 MB | 6 GB | Higher accuracy |
| Xiaomi-OCR | BF16 | 1644.2 MB | 12 GB+ | Maximum accuracy |

- All models are Apache-2.0. Review the upstream license and training-data terms before commercial use.
- VLM engines (MiniCPM-OCR / PaddleOCR-VL / Xiaomi-OCR) require the shared runtime. PP-OCRv6 and PP-DocLayoutV3 use the bundled ONNX Runtime and do not.
- Start with PP-OCRv6 Small to validate your workflow, then add a VLM engine if needed.

---

## 4. Download sources, proxies, and mirrors

- The international build downloads directly from **Hugging Face** and **GitHub**. No mirror is used.
- **Settings → Proxy**: enable **Use proxy**, enter the host (e.g. `127.0.0.1`) on the left and the port (e.g. `7890`) on the right — no `http://`. Glyphix uses only this HTTP proxy; system proxy settings are ignored. It applies to model/runtime downloads, AI proofreading, and update checks. SOCKS proxies are not supported.
- Interrupted downloads resume where possible when you click **Install** again; verification failures restart the affected file.
- The hint bar at the top of **Engines** shows the active download route and can expand the package URL list.

Model pages (for sizes, licenses, or manual inspection):

| Engine | Page |
|---|---|
| MiniCPM-OCR | <https://huggingface.co/openbmb/MiniCPM-OCR-1.0-gguf> |
| PaddleOCR-VL | <https://huggingface.co/PaddlePaddle/PaddleOCR-VL-1.6-GGUF> |
| Xiaomi-OCR | <https://huggingface.co/xiaomi-research/Xiaomi-OCR-0> |
| PP-OCRv6 | <https://huggingface.co/PaddlePaddle/PP-OCRv6_small_det_onnx> (tiny / medium in sibling repos) |
| PP-DocLayoutV3 | <https://huggingface.co/PaddlePaddle/PP-DocLayoutV3_onnx> |

> In-app installs verify the SHA-256 of every file. If you download manually, compare against the hashes published on the model page. Do not drop raw `.gguf` or `.onnx` files into the models folder: Glyphix only loads packages that carry a manifest.

---

## 5. Offline packages: import and export

### Import

1. Drop the `.zip` anywhere on the window, or use **Engines → Import offline package** in the top-right corner.
2. Glyphix reads the manifest and decides whether it is a model or runtime package.
3. After “Model package imported / Runtime package imported”, the card shows as installed.

- Only packages **exported by Glyphix** can be imported this way; self-made archives of `.gguf` or `.onnx` files are rejected.
- Runtime packages are platform-checked; a cross-platform package is reported as intended for another platform.
- Most import failures come from incomplete downloads or insufficient disk space.

### Export

- **Export** on a model card produces a distributable `.zip` that works on any platform and contains no runtime.
- **Export runtime package** in the runtime section produces a package for the current platform only.
- Exported packages are ideal for deploying to air-gapped machines or sharing with colleagues.

---

## 6. Storage and disk cleanup

| Content | Default location |
|---|---|
| Models | `models/` inside the app folder |
| Runtimes | `runtimes/` inside the app folder |
| Logs | `%AppData%\Glyphix` (Windows), `~/Library/Logs/Glyphix` (macOS), `~/.local/share/glyphix` (Linux) |

- With `GLYPHIX_HOME` set, models, runtimes, and settings all live under that folder.
- Interrupted installs may leave temporary files; the app cleans them on the next start. If removing by hand, delete only unfinished temporary folders, never the manifest of an installed model.
- Typical footprint: PP-OCRv6 Small plus the layout model ≈ 160 MB; MiniCPM-OCR Q4 with the CPU runtime ≈ 1.4 GB; add ≈ 0.7 GB for the CUDA variant.
- To free space safely, use **Remove** on a tier in **Engines** rather than deleting folders manually.