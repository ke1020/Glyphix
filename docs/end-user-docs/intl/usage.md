# User Guide

Applies to the **international build of Glyphix**. The UI defaults to English and can be switched to Chinese or Japanese in Settings.

- No models installed yet? Start with [Download and Install](download-and-install.md) and [Models and Runtimes](resources.md).
- Running into an error? Check the [FAQ](faq.md) first.

---

## 1. Layout

Sidebar entries:

| Entry | Purpose |
|---|---|
| Batch | Add files, set batch parameters, follow the queue and progress |
| Engines | Install or remove engines and model tiers, manage the shared runtime, import/export offline packages |
| Online Models | Configure an OpenAI-compatible endpoint for AI proofreading (only shown when the build enables it) |
| Logs | Recognition, download, update, and lifecycle events for troubleshooting |
| Settings | Language, theme, proxy, storage folders, update checks, debug mode |
| About | Version, licenses and third-party components, website and source links |

The shortest path: **Batch → add files → Start recognition → open result → export**.

---

## 2. Adding files

- Click **Add files**, or drop files or folders onto the window.
- Supported: PDF, PNG, JPG/JPEG, WEBP, TIF/TIFF. (BMP works in the engines but is not listed in the picker.)
- PDFs are recognised page by page. Each page produces its own result; **Merge pages** combines them on export.
- Formats can be mixed in one batch. Source files are read-only; results and exports are written elsewhere.
- Dropping a model or runtime `.zip` starts an import instead of adding it to the queue (see [Models and Runtimes](resources.md)).

---

## 3. Batch parameters

Batch parameters apply to every task in the queue; individual tasks can override them.

| Parameter | Description |
|---|---|
| Engine | Defaults to “follow the first available engine”; choose PP-OCRv6 / MiniCPM-OCR / PaddleOCR-VL / Xiaomi-OCR explicitly if several are installed |
| Language | Auto / Chinese / English / Japanese / Korean. Auto infers from the text |
| Concurrency | 1–3. Use 1 on low-memory machines with a VLM engine |
| Preserve layout | Runs PP-DocLayoutV3 first, then recognises in column/table order. Disabled with a hint when the layout model is not installed |

**Engine inference parameters** are collapsed by default and only show options the current engine accepts. Empty fields mean model defaults.

| Parameter | Description |
|---|---|
| Prompt | Overrides the engine prompt; usually leave untouched |
| temperature / top_p / top_k / repeat_penalty / max_tokens | Sampling settings for VLM engines. MiniCPM-OCR recommends 0.01 / 0.001 / 1 / 1.0 / 2048; **Fill recommended values** applies them |
| Layout confidence | Block filter threshold for PP-DocLayoutV3 |
| Text-box confidence | Detection box threshold for PP-OCRv6 |
| Recognise seals | Whether PP-OCRv6 extracts stamp text |

> These switches change accuracy and speed directly. Keep defaults until you have a specific document type to tune for.

---

## 4. Queue and per-task overrides

Columns: file, engine, language, status, progress, AI proofread, actions.

- Status sequence: Queued → Optimising image → Correcting orientation → Analysing layout → Recognising → Proofreading → Building result → Done. Errors show as Failed, Cancelled, or Skipped.
- Row actions: **Override** (engine, language, page range such as `1-8`, `1,3,5`, or all pages), **Open result**, **Cancel**, **Remove**.
- Toolbar: **Start recognition**, **Cancel**, **Retry failed**, **Clear queue**.
- A failed task never stops the batch; retry it and keep the completed results.
- The **AI proofread** column is a per-task switch (see section 7). Without a configured endpoint, the app offers **Configure** instead.

---

## 5. Result view and editing

Six view tabs share the same result data:

| View | Purpose |
|---|---|
| Markdown | Default and editable. Switch between **Edit / Preview / Split**; edits are written back on blur and marked as manually changed |
| HTML | Read-only rendering that follows Markdown edits. Shows a notice if WebView2/WebKitGTK is missing |
| Source image | Page image with bounding boxes; click a box to select its block. Engines without coordinates use estimated reading order and suggest enabling **Preserve layout** |
| Text | Plain text, handy for copying into other tools |
| Blocks | Block cards: edit text in place, drag or use ↑↓ to reorder, Ctrl+click for multi-select, Delete to remove, Ctrl+Z to undo; **Reset to layout order** restores the engine order |
| Raw | The engine JSON, for debugging or scripting |

- **Click-to-order** in the source image fixes reading order: click body blocks in sequence; headers, footers, and footnotes stay at the ends. **Confirm order** applies it.
- Blocks flagged **uncertain** by AI proofreading are prompts for review, not errors.
- If the source file was moved or deleted, the image view reports it, but results and export still work.

---

## 6. Export

**Export result** supports seven formats:

| Format | Notes |
|---|---|
| TXT | Plain text, most portable |
| Markdown | Keeps headings, lists, and tables |
| HTML | Single-file page for sharing |
| Word (.docx) | For further editing |
| Excel (.xlsx) | Tabular output for review |
| CSV | Structured fields for scripts |
| JSON | Full structure with blocks, coordinates, and confidence, for integration |

Options:

- **Include coordinates** / **Include confidence** apply to structured formats (JSON, CSV).
- **Merge pages** combines PDF page results into one file.
- **Body text only** is the default and drops coordinate/confidence fields.
- **Restore defaults** resets the options; your last choices are remembered.

Other actions: **Copy text** copies the current view, **Open output folder** locates exported files.

> Export failures are usually a read-only target folder or an open file with the same name.

---

## 7. AI proofreading (optional)

AI proofreading asks an online model to review recognised text, fix typos and broken lines, and flag uncertain blocks. It never participates in recognition and can be turned off without affecting results.

Prerequisite: the build enables online proofreading (the **Online Models** entry exists). If the entry is missing, the feature is disabled in this release.

1. Open **Online Models → Add connection**.
2. Pick a preset (OpenAI, DeepSeek, Qwen-compatible, Zhipu GLM, Kimi, local Ollama, or custom OpenAI-compatible), then fill in the base URL, model name, and display name.
3. Paste the API key and click **Save key**. The key is stored in the OS credential store and never shown again. If saving fails, it stays valid for this session only.
4. Click **Test connection** to verify the endpoint, model, and key.
5. Adjust **Run settings** (timeout, concurrency cap, confidence threshold) and click **Set active**.
6. Back in Batch, enable **AI proofread** on the task, then start recognition.

Notes:

- Once enabled, **block text is sent to the active endpoint**. Make sure the document may leave your machine; local Ollama keeps it local.
- Usage is billed by the provider per token. Glyphix does not pay for it or track your bill.
- On failure or timeout the recognised text is kept and a warning is shown; no result is lost.
- Common errors: 401/403 invalid key, 404 wrong endpoint or model, 429 rate limiting, timeouts on slow models.

---

## 8. Settings

| Group | Contents |
|---|---|
| General | UI language (English / 简体中文 / 日本語, applied immediately), theme (system / light / dark), default engine, default language, default concurrency |
| Proxy | **Use proxy** switch, host, port. Only the HTTP proxy entered here is used; system proxy settings are ignored. Enter the host (IP or domain) on the left and the port on the right — no `http://`. If the address is invalid, the session connects directly and a validation error appears below the fields. Applies to model/runtime downloads, AI proofreading, and update checks |
| Storage | Open models folder, runtimes folder, log folder; default export format |
| Update | **Check for updates on startup**, current version, **Check now**; a **Download** button appears when a newer version exists |
| Other | Debug mode for more verbose logs while troubleshooting |

- Settings save immediately; there is no Save button.
- To move models, quit the app and relocate the `models` folder, or point `GLYPHIX_HOME` at a new data root.

---

## 9. Logs and feedback

- **Logs** records recognition, downloads, updates, tray, and single-instance events, filtered by level (info / warning / error).
- **Copy all** and **Clear** are available; **Settings → Storage → Open log folder** exposes the raw files.
- When reporting an issue, include: Glyphix version (About), OS and architecture, reproduction steps, relevant log lines, and the file type/source. You do not need to upload the document.

---

## 10. Tray, single instance, and closing

- When a system tray is available, closing the window keeps the app running in the tray. Tray menu: **Show main window**, **Open models folder**, **Quit**.
- Without a tray (some Linux desktops, minimal Windows shells), closing the window quits the app.
- Glyphix is single-instance: launching it again focuses the existing window.
- Killing the process interrupts running tasks; the queue is not restored on restart.

---

## 11. Performance tips

| Scenario | Advice |
|---|---|
| PP-OCRv6 only | CPU is enough; concurrency 2–3; keep scans at 200–300 DPI |
| VLM engines (MiniCPM-OCR / PaddleOCR-VL / Xiaomi-OCR) | 8 GB RAM or more; with an NVIDIA GPU, install the CUDA runtime variant in **Engines** |
| Tables, columns, reading order | Install PP-DocLayoutV3 and enable **Preserve layout**; each page costs an extra layout pass |
| Hundreds of pages | Test a few pages with a small tier, then switch to the larger tier for the whole batch |

See [Models and Runtimes](resources.md) for sizes and memory requirements.