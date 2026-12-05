# Changelog

**English** | [简体中文](CHANGELOG.zh-CN.md)

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [0.1.1] - 2026-12-05

### Changed

- Faster startup: the brand icon is now rendered in the background instead of blocking the first frame, and a one-line startup timing summary is written to the log.

## [0.1.0] - 2026-12-04

### Added

- Batch recognition for PDF, PNG, JPG, WEBP and TIF, with per-task progress, cancellation and an inspectable task log.
- Pluggable OCR engines with on-demand model installation:
  - PP-OCRv6 (ONNX, CPU) in Tiny / Small / Medium tiers;
  - MiniCPM-OCR 1.0, PaddleOCR-VL 1.6 / 1.8 and Xiaomi-OCR quantized vision-language models running on llama.cpp;
  - PP-DocLayoutV4 auxiliary layout-analysis model.
- Layout preservation and reading-order reconstruction; tables, formulas and seals are recognized per region.
- Result preview (Markdown, text, blocks, raw text, source image) and export to TXT, Markdown, Word (`.docx`) and Excel (`.xlsx`).
- Optional AI post-processing with any OpenAI-compatible endpoint.
- Engine Center: online model installation, shared llama.cpp runtime (CPU or GPU backend), and offline model / runtime bundle import and export.
- Desktop integration: tray icon, single instance, light and dark themes, Chinese / English / Japanese UI, proxy settings and an about page.
- Two editions (`cn` / `intl`) that differ in model sources, in-app links and default UI language.
- Self-contained x64 packages for Windows, Linux and macOS.

### Fixed

- Release pipelines: re-tagged releases no longer turn into drafts, and attachments are no longer overwritten concurrently.
- Packaging: rebuilds no longer inflate the package size, and macOS packaging no longer fails on full-width punctuation.
- Runtime bundle import no longer fails on symlink entries.

[Unreleased]: https://github.com/ke1020/Glyphix/compare/v0.1.1...HEAD
[0.1.1]: https://github.com/ke1020/Glyphix/releases/tag/v0.1.1
[0.1.0]: https://github.com/ke1020/Glyphix/releases/tag/v0.1.0
