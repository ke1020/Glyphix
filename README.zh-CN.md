# 文眸 Glyphix

[![Release](https://img.shields.io/github/v/release/ke1020/Glyphix?label=release)](https://github.com/ke1020/Glyphix/releases/latest) [![License](https://img.shields.io/github/license/ke1020/Glyphix)](LICENSE)

[English](README.md) | **简体中文**

跨平台桌面 OCR 工具：在本地完成图片 / PDF 文字识别，支持批量任务、版面还原与多格式导出。

> 识别在本机进行，图片与识别结果不上传；仅下载模型 / 运行时。

![OCR 任务列表](docs/images/cn/ui-tasks.jpg)

## 下载

| 内容 | 地址 |
| --- | --- |
| 应用安装包 | [GitHub Releases](https://github.com/ke1020/Glyphix/releases/latest) —— Windows 10/11 与 Linux x64；中国大陆选 `cn` 版，其它地区选 `intl` 版 |
| 模型与运行时 | [models Release](https://github.com/ke1020/Glyphix/releases/tag/models) —— 离线包，在应用「引擎中心」导入 |

## 功能特性

- **批量识别**：拖拽或选择文件加入队列，支持 PDF、PNG、JPG、WEBP、TIF；任务可取消、可查看日志。
- **多 OCR 引擎**：内置可插拔引擎，按需安装模型。
  - **PP-OCRv6**：ONNX CPU 推理，提供 Tiny / Small / Medium 三档模型，轻量、开箱即用。
  - **MiniCPM-OCR、PaddleOCR-VL（1.6 / 1.8）、Xiaomi-OCR**：基于 llama.cpp 的量化视觉语言模型，擅长表格、公式、键值对等复杂版面。
  - **PP-DocLayoutV4**：版面分析辅助引擎。
- **版面与阅读顺序**：可保留版面结构，按阅读顺序输出；表格、公式等能力随所选引擎而定。
- **结果预览与导出**：预览 Markdown / 文本 / 分块 / 原文 / 原图，导出 TXT、Markdown、Word（`.docx`）、Excel（`.xlsx`）等格式。
- **AI 后处理**：可选接入 OpenAI 兼容的在线模型，做校对与结构化后处理。
- **引擎中心**：在线安装 / 删除模型、安装共享运行时（按硬件选择 CPU / GPU 后端），也可导入离线模型包与运行时包。
- **桌面集成**：托盘、单实例、深浅色主题、多语言界面、系统代理、关于页。

## 版本说明（cn / intl）

两个版本代码与功能完全一致，区别只在模型 / 运行时的获取方式与界面默认语言。

**中国网络用户建议使用 `cn` 版，其它地区建议使用 `intl` 版。**

| 版本       | 适用网络环境 | 模型 / 运行时获取方式                                         | 界面默认语言      |
| -------- | ------ | --------------------------------------------------- | ----------- |
| `cn`（默认） | 中国大陆网络 | 从 [xkapps.cn](https://www.xkapps.cn/apps/glyphix/download) 下载离线包后导入，应用内不提供在线下载 | 中文（`zh-CN`） |
| `intl`   | 其它地区网络 | 应用内下载直连 `huggingface.co` / `github.com`，也可自行下载离线包导入 | 英文（`en-US`） |

- 两个版本都支持在「引擎中心」导入离线模型包 / 运行时包：`cn` 版从 [xkapps.cn](https://www.xkapps.cn/apps/glyphix/download) 下载离线包，`intl` 版可在应用内在线下载。
- `intl` 版在线下载卡住或失败时，可在「设置 → 代理」中配置代理。
- 构建参数：`-p:GlyphixEdition=cn`（默认）/ `-p:GlyphixEdition=intl`。

## 平台支持

| 平台      | 说明                              |
| ------- | ------------------------------- |
| Windows | Windows 10 / Windows 11         |
| Linux   | Ubuntu 24.04+、Fedora 44+ 等主流发行版 |
| macOS   | macOS 14+                       |

> 自动构建当前仅提供 **x64** 产物（`win-x64` / `linux-x64` / `osx-x64`）。

## 技术栈

- .NET 10（SDK 10.0.100，`rollForward: latestFeature`）
- Avalonia 12.1.4（Fluent 主题、编译绑定）+ CommunityToolkit.Mvvm 8.4.2
- Avalonia.Controls.WebView（Windows WebView2 / macOS WKWebView / Linux WebKitGTK）
- 推理：Microsoft.ML.OnnxRuntime（PP-OCR / 版面模型）、llama.cpp（量化视觉语言模型）
- 图像与 PDF：SkiaSharp、PDFtoImage（PDFium）
- Markdown：Markdig / Markdown.Avalonia / AvaloniaEdit
- 日志：Serilog

## 仓库结构

| 路径                     | 职责                                                                |
| ---------------------- | ----------------------------------------------------------------- |
| `src/Glyphix.Desktop`  | 桌面宿主：Avalonia UI、MVVM、导航、启动与依赖注入                                  |
| `src/Glyphix.Core`     | 领域服务：批量任务、结果排序 / 归一化、导出（TXT / Markdown / DOCX / XLSX）、AI 后处理、更新检查 |
| `src/Glyphix.Media`    | 媒体与识别适配：PP-OCR（ONNX）、llama.cpp 引擎、PDF 渲染、版面分析、方向校正                |
| `src/Glyphix.Ai`       | 模型目录与下载：清单读取、模型目录客户端、下载与校验、代理配置                                   |
| `src/Glyphix.Platform` | 平台抽象：路径、托盘、单实例、密钥存储、主题、代理、更新等接口                                   |
| `catalog/`             | 引擎、模型、运行时清单（JSON，驱动在线安装）                                          |
| `build/`               | 三平台打包脚本与图标生成                                                      |
| `tests/Glyphix.Tests`  | 单元测试（xUnit）                                                       |
| `docs/`                | 使用、打包与设计文档                                                        |

## 环境要求

- .NET 10 SDK
- 打包按平台另需：
  - Windows：PowerShell 7+（`pwsh`）
  - Linux：`patchelf`；按格式另需 `dpkg-deb` / `rpmbuild` / `appimagetool`
  - macOS：Xcode Command Line Tools（`codesign` / `ditto` / `hdiutil`）
- 脚本不会自动下载任何工具，缺失时只提示安装方式。

## 构建与运行

```bash
# 构建桌面应用
dotnet build src/Glyphix.Desktop/Glyphix.Desktop.csproj

# 运行
dotnet run --project src/Glyphix.Desktop

# 运行单元测试
dotnet test tests/Glyphix.Tests/Glyphix.Tests.csproj
```

构建中间产物与输出统一落在 `.tmp/` 下，保持仓库根目录干净。

## 打包发布

三平台各有打包脚本，产物均为 x64 的自包含包（运行机器无需另装 .NET），详见 `docs/build/` 下对应文档：

```bash
# Windows：绿色版 zip
pwsh build/PackWin.ps1

# Linux：tar.gz / deb / rpm
./build/PackLinux.sh -f tar -f deb -f rpm

# macOS：dmg / zip
./build/PackMac.sh -r osx-x64 -f dmg -f zip
```

发版流程：

1. 修改 `Directory.Build.props` 中的 `<Version>` 并提交；
2. 打 tag `v<版本号>`（需与 `<Version>` 一致），或在 Actions 中手动触发打包工作流；
3. GitHub Actions 构建并将制品与版本清单 `update.json` 挂到对应 Release。

> 三平台工作流位于 `.github/workflows/`；如需暂停某平台，可将对应工作流移入 `.github/workflows-disabled/`。

## 模型与运行时

安装包**不包含**模型权重与共享运行时：首次使用时在应用内「引擎中心」联网安装，或导入离线包（模型包 / 运行时包）。模型与日志默认写在程序可写目录，只读位置下自动降级到用户目录；也可用环境变量 `GLYPHIX_HOME` 指定。详见[使用文档](https://xkapp.dev/apps/glyphix/docs/download-and-install/)。

模型与运行时清单见 `catalog/models.json`、`catalog/runtimes.json`；模型许可见清单中的 `license` / `licenseUrl`，权重不随本产品分发。

## 文档

- [安装与使用指南](https://xkapp.dev/apps/glyphix/docs/download-and-install/)
- [Windows 出包](docs/build/windows-package.md) / [Linux 出包](docs/build/linux-package.md) / [macOS 出包](docs/build/macos-package.md)
- [设计文档](docs/designs/design.md)

## 许可

本项目以 **Apache-2.0** 许可发布，正文见 [LICENSE](LICENSE)，版权与附加声明见 [NOTICE](NOTICE)。

第三方开源组件见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)，各许可全文见 [licenses/](licenses/)：

| 文件                       | 用途                                           |
| ------------------------ | -------------------------------------------- |
| `LICENSE` / `NOTICE`     | 项目自身许可与声明                                    |
| `THIRD-PARTY-NOTICES.md` | 随包第三方组件清单（名称、版本、许可、版权、项目地址）                  |
| `licenses/`              | MIT / BSD-2 / BSD-3 / OFL-1.1 正文与 .NET 运行时声明 |

发行包内这些文件放在程序目录（macOS 为 `Glyphix.app/Contents/Resources`，deb/rpm 另有一份装到 `/usr/share/doc/glyphix/`）。应用内「关于」页同样展示应用许可、第三方组件与各模型许可。
