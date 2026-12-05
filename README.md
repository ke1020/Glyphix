# Glyphix

[![Release](https://img.shields.io/github/v/release/ke1020/Glyphix?label=release)](https://github.com/ke1020/Glyphix/releases/latest) [![License](https://img.shields.io/github/license/ke1020/Glyphix)](LICENSE)

**English** | [简体中文](README.zh-CN.md)

A cross-platform desktop OCR tool that recognizes text in images and PDFs locally, with batch processing, layout reconstruction, and multi-format export.

> Recognition runs on your machine: images and results are never uploaded. Only models and runtimes are downloaded.

![OCR task list](docs/images/intl/ui-tasks.jpg)

## Download

| Item | Link |
| --- | --- |
| Application | [GitHub Releases](https://github.com/ke1020/Glyphix/releases/latest) — Windows 10/11 and Linux x64; pick `cn` builds in mainland China, `intl` builds elsewhere |
| Models and runtimes | [models release](https://github.com/ke1020/Glyphix/releases/tag/models) — offline bundles, imported from the in-app **Engine Center** |

## Features

- **Batch recognition**: drag and drop or pick files to build a queue; supports PDF, PNG, JPG, WEBP, and TIF; tasks can be cancelled and logs inspected.
- **Multiple OCR engines**: built-in pluggable engines with on-demand model installation.
  - **PP-OCRv6**: ONNX CPU inference with Tiny / Small / Medium tiers; lightweight and ready out of the box.
  - **MiniCPM-OCR, PaddleOCR-VL (1.6 / 1.8), Xiaomi-OCR**: quantized vision-language models running on llama.cpp; strong on tables, formulas, and key-value layouts.
  - **PP-DocLayoutV4**: auxiliary layout-analysis engine.
- **Layout and reading order**: optionally preserve the layout structure and output in reading order; table and formula handling depends on the selected engine.
- **Preview and export**: preview Markdown, text, blocks, raw text, and the source image; export to TXT, Markdown, Word (`.docx`), Excel (`.xlsx`), and more.
- **AI post-processing**: optionally connect an OpenAI-compatible online model for proofreading and structured post-processing.
- **Engine Center**: install or remove models online, install shared runtimes (CPU or GPU backend, chosen by hardware), or import offline model and runtime bundles.
- **Desktop integration**: tray icon, single instance, light and dark themes, multi-language UI, system proxy, and an about page.

## Editions

Two builds ship from the same code base with identical features. They differ only in how models and runtimes are obtained and which language the UI starts in.

**Use `cn` on Chinese networks; use `intl` elsewhere.**

| Edition | Network | Model / runtime source | Default UI language |
| --- | --- | --- | --- |
| `cn` (default) | Mainland China | Offline bundles from [xkapps.cn](https://www.xkapps.cn/apps/glyphix/download); no in-app downloads | Chinese (`zh-CN`) |
| `intl` | Other regions | In-app downloads direct from `huggingface.co` / `github.com`; offline bundles can also be imported | English (`en-US`) |

- Both editions import offline model / runtime bundles in Engine Center: `cn` gets them from
  [xkapps.cn](https://www.xkapps.cn/apps/glyphix/download), `intl` also downloads them in-app.
- If in-app downloads in `intl` stall, configure a proxy in **Settings → Proxy**.
- Build with `-p:GlyphixEdition=cn` (default) or `-p:GlyphixEdition=intl`.

## Platform Support

| Platform | Notes |
| --- | --- |
| Windows | Windows 10 / Windows 11 |
| Linux | Ubuntu 24.04+, Fedora 44+, and other mainstream distributions |
| macOS | macOS 14+ |

> Automated builds currently produce **x64** artifacts only (`win-x64` / `linux-x64` / `osx-x64`).

## Tech Stack

- .NET 10 (SDK 10.0.100, `rollForward: latestFeature`)
- Avalonia 12.1.4 (Fluent theme, compiled bindings) + CommunityToolkit.Mvvm 8.4.2
- Avalonia.Controls.WebView (Windows WebView2 / macOS WKWebView / Linux WebKitGTK)
- Inference: Microsoft.ML.OnnxRuntime (PP-OCR and layout models), llama.cpp (quantized vision-language models)
- Imaging and PDF: SkiaSharp, PDFtoImage (PDFium)
- Markdown: Markdig / Markdown.Avalonia / AvaloniaEdit
- Logging: Serilog

## Repository Layout

| Path | Responsibility |
| --- | --- |
| `src/Glyphix.Desktop` | Desktop host: Avalonia UI, MVVM, navigation, startup, and dependency injection |
| `src/Glyphix.Core` | Domain services: batch tasks, result ordering / normalization, export (TXT / Markdown / DOCX / XLSX), AI post-processing, update check |
| `src/Glyphix.Media` | Media and recognition adapters: PP-OCR (ONNX), llama.cpp engines, PDF rendering, layout analysis, orientation correction |
| `src/Glyphix.Ai` | Model catalog and download: manifest reading, catalog client, download and verification, proxy configuration |
| `src/Glyphix.Platform` | Platform abstractions: paths, tray, single instance, secret storage, themes, proxy, updates |
| `catalog/` | Engine, model, and runtime manifests (JSON, drives online installation) |
| `build/` | Packaging scripts and icon generation for the three platforms |
| `tests/Glyphix.Tests` | Unit tests (xUnit) |
| `docs/` | Usage, packaging, and design documents |

## Requirements

- .NET 10 SDK
- Packaging additionally requires, per platform:
  - Windows: PowerShell 7+ (`pwsh`)
  - Linux: `patchelf`; depending on the format, `dpkg-deb` / `rpmbuild` / `appimagetool`
  - macOS: Xcode Command Line Tools (`codesign` / `ditto` / `hdiutil`)
- The scripts never download tools automatically; when something is missing they only print how to install it.

## Build and Run

```bash
# Build the desktop app
dotnet build src/Glyphix.Desktop/Glyphix.Desktop.csproj

# Run
dotnet run --project src/Glyphix.Desktop

# Run unit tests
dotnet test tests/Glyphix.Tests/Glyphix.Tests.csproj
```

Build intermediates and outputs all land under `.tmp/`, keeping the repository root clean.

## Packaging and Release

Each platform has its own packaging script; every artifact is a self-contained x64 bundle, so target machines need no separate .NET installation. See the matching document under `docs/build/`:

```bash
# Windows: portable zip
pwsh build/PackWin.ps1

# Linux: tar.gz / deb / rpm
./build/PackLinux.sh -f tar -f deb -f rpm

# macOS: dmg / zip
./build/PackMac.sh -r osx-x64 -f dmg -f zip
```

Release flow:

1. Bump `<Version>` in `Directory.Build.props` and commit;
2. Push a `v<version>` tag (it must match `<Version>`), or trigger a packaging workflow manually in Actions;
3. GitHub Actions builds everything and attaches the artifacts plus the `update.json` manifest to the matching Release.

> The three workflows live in `.github/workflows/`; to pause a platform, move its workflow into `.github/workflows-disabled/`.

## Models and Runtimes

Installers **do not** bundle model weights or shared runtimes. On first use, install them online from the in-app **Engine Center**, or import offline bundles (model / runtime). Models and logs are written to the app's writable directory by default, falling back to the user directory when the install location is read-only; set `GLYPHIX_HOME` to override. See the [usage guide](https://xkapp.dev/apps/glyphix/docs/download-and-install/).

Model and runtime manifests live in `catalog/models.json` and `catalog/runtimes.json`; model licenses are listed under `license` / `licenseUrl`, and weights are not distributed with this product.

## Documentation

- [Installation and usage guide](https://xkapp.dev/apps/glyphix/docs/download-and-install/)
- [Windows packaging](docs/build/windows-package.md) / [Linux packaging](docs/build/linux-package.md) / [macOS packaging](docs/build/macos-package.md)
- [Design document](docs/designs/design.md)

## License

Released under the **Apache-2.0** license; see [LICENSE](LICENSE) for the full text and [NOTICE](NOTICE) for copyright and additional notices.

Third-party open-source components are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md), with full license texts under [licenses/](licenses/):

| File | Purpose |
| --- | --- |
| `LICENSE` / `NOTICE` | The project's own license and notices |
| `THIRD-PARTY-NOTICES.md` | Components bundled with the app (name, version, license, copyright, project URL) |
| `licenses/` | MIT / BSD-2 / BSD-3 / OFL-1.1 texts plus notices for the .NET runtime |

These files ship in the program directory (for macOS, `Glyphix.app/Contents/Resources`; for deb/rpm, an additional copy is installed to `/usr/share/doc/glyphix/`). The in-app **About** page also surfaces the app license, third-party components, and each model's license.
