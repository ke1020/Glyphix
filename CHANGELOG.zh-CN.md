# 更新日志

[English](CHANGELOG.md) | **简体中文**

本文件记录项目的所有重要变更。

格式基于 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/)，版本号遵循[语义化版本](https://semver.org/lang/zh-CN/)。

## [未发布]

## [0.1.1] - 2026-12-05

### 变更

- 启动更快：品牌图标改为后台渲染，不再阻塞首帧；日志新增一行启动阶段耗时汇总。

## [0.1.0] - 2026-12-04

### 新增

- 批量识别 PDF、PNG、JPG、WEBP、TIF，支持任务级进度、取消与可查看的任务日志。
- 可插拔 OCR 引擎，按需安装模型：
  - PP-OCRv6（ONNX，CPU），提供 Tiny / Small / Medium 三档；
  - MiniCPM-OCR 1.0、PaddleOCR-VL 1.6 / 1.8、Xiaomi-OCR 基于 llama.cpp 的量化视觉语言模型；
  - PP-DocLayoutV4 版面分析辅助模型。
- 版面还原与阅读顺序重建；表格、公式、印章按区域分别识别。
- 结果预览（Markdown / 文本 / 分块 / 原文 / 原图），导出 TXT、Markdown、Word（`.docx`）、Excel（`.xlsx`）。
- 可选 AI 后处理，支持任意 OpenAI 兼容接口。
- 引擎中心：在线安装模型、共享 llama.cpp 运行时（CPU / GPU 后端）、离线模型包与运行时包的导入导出。
- 桌面集成：托盘、单实例、深浅色主题、中文 / 英文 / 日文界面、代理设置与关于页。
- 两个构建版本（`cn` / `intl`），区别在于模型下载源、应用内链接与界面默认语言。
- Windows、Linux、macOS 的 x64 自包含安装包。

### 修复

- 发版流水线：重打 tag 后 Release 不再变成草稿，附件并发上传不再互相覆盖。
- 打包：重新打包不再导致包体膨胀，macOS 打包不再因全角标点报错。
- 运行时包导入不再因符号链接条目失败。

[未发布]: https://github.com/ke1020/Glyphix/compare/v0.1.1...HEAD
[0.1.1]: https://github.com/ke1020/Glyphix/releases/tag/v0.1.1
[0.1.0]: https://github.com/ke1020/Glyphix/releases/tag/v0.1.0
