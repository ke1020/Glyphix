# 第三方组件声明（Third-Party Notices）

文眸 Glyphix 以 Apache-2.0 许可发布（见 [LICENSE](LICENSE)、[NOTICE](NOTICE)）。
发行包内包含下列第三方组件，其版权归各自作者所有，使用受各自许可约束。

分发时请把本文件、`LICENSE`、`NOTICE` 与 `licenses/` 目录一并附上（打包脚本已自动复制）。

## 1. 随包托管组件

| 组件 | 版本 | 许可 | 版权 | 项目地址 |
| --- | --- | --- | --- | --- |
| Avalonia / Avalonia.Desktop / Avalonia.Themes.Fluent / Avalonia.Fonts.Inter / Avalonia.Controls.WebView | 12.1.4 / 12.1.1 | MIT | Copyright 2013-2026 © The AvaloniaUI Project | https://avaloniaui.net |
| FluentIcons.Avalonia / FluentIcons.Common / FluentIcons.Resources | 2.1.345 | MIT | Copyright © davidxuang | https://github.com/davidxuang/FluentIcons |
| Svg.Skia（含 Svg.Model） | 4.1.0 | MIT | Copyright © Wiesław Šoltés | https://github.com/wieslawsoltes/Svg.Skia |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | Copyright (c) .NET Foundation and Contributors | https://github.com/CommunityToolkit/dotnet |
| Microsoft.Extensions.DependencyInjection / Logging / Logging.Abstractions | 10.0.9 / 10.0.13 | MIT | Copyright © Microsoft Corporation | https://github.com/dotnet/runtime |
| Markdown.Avalonia | 12.0.2 | MIT | Copyright (c) 2010 Bevan Arps, 2020 whistyun | https://github.com/whistyun/Markdown.Avalonia |
| Avalonia.AvaloniaEdit | 12.0.0 | MIT | Copyright 2017-2026 © The AvaloniaUI Project | https://github.com/AvaloniaUI/AvaloniaEdit |
| Markdig | 1.5.1 | BSD-2-Clause | Copyright (c) Alexandre Mutel | https://github.com/xoofx/markdig |
| Serilog / Serilog.Extensions.Logging / Serilog.Sinks.File | 4.3.0 / 10.0.0 / 7.0.0 | Apache-2.0 | Copyright © Serilog Contributors | https://serilog.net |
| Downloader | 5.10.1 | MIT | Copyright (C) 2019-2026 Behzad Khosravifar | https://github.com/bezzad/Downloader |
| Microsoft.ML.OnnxRuntime（onnxruntime 原生库） | 1.24.1 | MIT | Copyright © Microsoft Corporation | https://github.com/microsoft/onnxruntime |
| SkiaSharp / SkiaSharp.NativeAssets（libSkiaSharp 原生库） | 4.154.0 | MIT | Copyright © Microsoft Corporation | https://github.com/mono/SkiaSharp |
| Skia（libSkiaSharp 内嵌的 Skia 代码） | — | BSD-3-Clause | Copyright 2011 Google Inc. | https://skia.org |
| PDFtoImage（pdfium 原生库） | 5.4.0 | MIT | Copyright © David Sungaila | https://github.com/sungaila/PDFtoImage |
| PDFium（pdfium 原生库内的 PDFium 代码） | — | BSD-3-Clause | Copyright 2014 The PDFium Authors | https://pdfium.googlesource.com/pdfium |
| Inter 字体（Avalonia.Fonts.Inter 内嵌） | — | OFL-1.1 | Copyright (c) 2016 The Inter Project Authors | https://github.com/rsms/inter |
| .NET Runtime 10.0（自包含发布） | 10.0 | MIT | Copyright © .NET Foundation and Contributors | https://github.com/dotnet/runtime |

- MIT 正文：`licenses/MIT.txt`；BSD-2-Clause：`licenses/BSD-2-Clause.txt`；BSD-3-Clause：`licenses/BSD-3-Clause.txt`；OFL-1.1：`licenses/OFL-1.1.txt`；Apache-2.0：`LICENSE`。
- .NET 运行时自带的完整声明见 `licenses/dotnet-LICENSE.txt` 与 `licenses/dotnet-ThirdPartyNotices.txt`。

## 2. 由平台或用户自行提供的组件（不随本包分发）

| 组件 | 许可 | 说明 |
| --- | --- | --- |
| WebView2 Runtime（Windows） | Microsoft 软件许可条款 | 由系统或用户安装，本产品只调用 |
| WebKitGTK（Linux）、WKWebView（macOS） | 系统组件各自许可 | 由操作系统提供 |
| llama.cpp 运行时（用户安装或导入） | MIT | 应用按需下载或由用户导入，运行时包内可能自带 `LICENSE` |
| NVIDIA CUDA 运行时库（cudart-llama-* 随 llama.cpp GPU 版提供） | NVIDIA CUDA Toolkit EULA | GPU 版运行时由用户自行安装，再分发须遵守 NVIDIA 条款 |
| 第三方 OCR 模型权重（PaddleOCR-VL、MiniCPM-OCR、Xiaomi OCR、PP-OCRv6、PP-DocLayoutV3 等） | 见各模型许可 | 不随本包分发；应用内「关于」页按 catalog 显示各模型许可与来源 |

## 3. 备注

- 项目自身代码为 Apache-2.0，`licenses/` 中的第三方许可文本不得被替换或删除。
- 新增依赖时请同步更新本文件（`licenses/README.md` 说明了文本来源与更新方式）。
