# Models and runtimes

Glyphix runs fully offline: an **engine** does the recognition, a **model** provides its weights, and the
vision-language engines additionally need a shared **runtime** (llama.cpp). Nothing is bundled with the app —
you install what you need once, then recognition works without network.

[简体中文](models.zh-CN.md)

## Two kinds of packages

| | Model pack | Runtime pack |
| --- | --- | --- |
| Contains | model weights (`.onnx` / `.gguf`) plus a manifest | llama.cpp native binaries for one platform and backend |
| Needed by | every engine | vision-language engines only: MiniCPM-OCR, PaddleOCR-VL, PaddleOCR-VL 1.8, Xiaomi-OCR |
| Size | 6 MB – 2.3 GB | 25 MB (CPU) – 700 MB (CUDA, with libraries) |
| Platform specific | No, works on any platform | Yes, a Windows pack cannot run on Linux / macOS |
| Format | `.zip` produced by the app's Export | `.zip` produced by the app's Export |

## Where to download

- **International edition**: open **Engine Center** and use *Install* on the model or on the shared runtime;
  the app downloads from `huggingface.co` / `github.com` directly (set a proxy in **Settings → Proxy** if needed).
- **China edition**: in-app downloads are disabled. Download the offline `.zip` packs from
  [xkapps.cn](https://www.xkapps.cn/apps/glyphix/download) and import them.
- **Direct links**: every offline pack is also attached to the
  [`models` release](https://github.com/ke1020/Glyphix/releases/tag/models) (a proxy may be required for GitHub
  in mainland China).

All routes deliver the same `.zip` packages the app's own Export produces, so they can be imported the same way.

## Which model should I pick?

`PP-OCRv6` handles typical printed documents fastest. The vision-language models read tables, formulas,
key-value blocks and unusual layouts, at the cost of much larger downloads and slower runs.

| Engine | Good at | Variants (approx. size) | Runtime |
| --- | --- | --- | --- |
| PP-OCRv6 | plain printed text, fastest | Tiny 6.3 MB / Small 31 MB / Medium 139 MB | not needed (ONNX) |
| PP-DocLayout V3 / V4 | layout analysis for scanned pages (optional add-on) | V3 125 MB / V4 131 MB | not needed (ONNX) |
| MiniCPM-OCR | tables, formulas, key-value, complex pages | Q4_K_M 1.36 GB / Q6_K 1.46 GB / Q8_0 1.63 GB / F16 2.3 GB | llama.cpp |
| PaddleOCR-VL | same capabilities, alternative speed / quality | Q4_K_M 1.13 GB / Q6_K 1.21 GB / Q8_0 1.32 GB / F16 1.73 GB | llama.cpp |
| PaddleOCR-VL 1.8 | newer vision-language model | F16 1.73 GB | llama.cpp |
| Xiaomi-OCR | lighter vision-language model | Q4_K_M 703 MB / Q6_K 798 MB / BF16 1.64 GB | llama.cpp |

- Everyday text: **PP-OCRv6 Small**. Complex documents: a **Q4_K_M** vision-language model of your choice.
- One machine can hold several variants of the same engine; recognition uses the highest-precision one installed.

## How to install

1. **Model pack** — drag the `.zip` onto the window, or use **Engine Center → Import offline package**. The app
   recognises the pack type from its manifest.
2. **Runtime pack** — only needed by the vision-language engines. Use *Install runtime* in the shared-runtime
   section of Engine Center, or import a runtime `.zip` there. Install it once; all such engines share it.
3. Back in Engine Center the model shows *Installed* and can be selected for a task.

## Notes

- Downloads are verified against the `sha256` values in the app catalog, and imports validate the package
  content; an import that fails usually means an incomplete download — download again and retry.
- Leave roughly twice the pack size free on disk while importing.
- Runtime packs are per platform and per backend (CPU / Vulkan / CUDA); install the one matching your machine.
  CUDA packs additionally need the matching NVIDIA driver.
- GitHub release assets are limited to 2 GiB each, so the largest (F16) packs are distributed through the
  [xkapps.cn download page](https://www.xkapps.cn/apps/glyphix/download) rather than the `models` release.
