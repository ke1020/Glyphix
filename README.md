# 文眸 Glyphix

Windows / Linux / macOS 桌面 OCR 工具：本地模型推理 + 批量处理 + AI 后处理。

## 许可

本项目以 **Apache-2.0** 许可发布，正文见 [LICENSE](LICENSE)，版权与附加声明见 [NOTICE](NOTICE)。

第三方开源组件见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)，各许可全文见 [licenses/](licenses/)：

| 文件 | 用途 |
| --- | --- |
| `LICENSE` / `NOTICE` | 项目自身许可与声明 |
| `THIRD-PARTY-NOTICES.md` | 随包第三方组件清单（名称、版本、许可、版权、项目地址） |
| `licenses/` | MIT / BSD-2 / BSD-3 / OFL-1.1 正文与 .NET 运行时声明 |

发行包内这些文件放在程序目录（macOS 为 `Glyphix.app/Contents/Resources`，deb/rpm 另有一份装到 `/usr/share/doc/glyphix/`）。
应用内「关于」页同样展示应用许可、第三方组件与各模型许可。

模型权重不随本产品分发，许可由各模型发布方提供，清单见 `catalog/models.json` 的 `license` / `licenseUrl`。
