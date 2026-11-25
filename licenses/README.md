# licenses/

发行包随附的第三方许可正文。打包脚本会把本目录整体复制进产物。

| 文件 | 内容 | 来源 |
| --- | --- | --- |
| `MIT.txt` | MIT 许可正文（各组件版权见 THIRD-PARTY-NOTICES.md） | SPDX 标准文本 |
| `BSD-2-Clause.txt` | BSD 2-Clause 正文（Markdig） | SPDX 标准文本 |
| `BSD-3-Clause.txt` | BSD 3-Clause 正文（Skia、PDFium） | SPDX 标准文本 |
| `OFL-1.1.txt` | SIL Open Font License 1.1（Inter 字体） | Inter 仓库 LICENSE.txt |
| `dotnet-LICENSE.txt` | .NET 运行时许可 | `$(dotnet root)/LICENSE.txt` |
| `dotnet-ThirdPartyNotices.txt` | .NET 运行时第三方声明 | `$(dotnet root)/ThirdPartyNotices.txt` |

维护约定：

1. 升级依赖时，先看该包 nuspec 的 `license` / `authors` / `copyright` / `projectUrl`，
   把变化同步到 `THIRD-PARTY-NOTICES.md`；新出现的许可类型才需要在本文目录新增正文。
2. 项目自身的许可正文在仓库根 `LICENSE`（Apache-2.0），不要复制进本目录。
3. `dotnet-*` 两个文件来自本机安装的 .NET SDK/运行时，升级 .NET 后重新复制：

```powershell
Copy-Item "$env:ProgramFiles\dotnet\LICENSE.txt" licenses\dotnet-LICENSE.txt -Force
Copy-Item "$env:ProgramFiles\dotnet\ThirdPartyNotices.txt" licenses\dotnet-ThirdPartyNotices.txt -Force
```
