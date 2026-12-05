# 中国版与国际版的区别

每个版本都会为各平台提供两个构建：**中国版**（`cn`，文件名不带后缀）与**国际版**（`intl`，文件名含 `intl`）。
两者是同一个应用——OCR 引擎、功能、文件格式完全一致——区别只在模型 / 运行时的获取方式、应用内展示的链接，
以及界面初始语言。

[English](editions.md)

## 该下载哪个版本？

- **位于中国大陆** → 下载文件名**不含** `intl` 的包。
- **位于其它地区** → 下载文件名**含** `intl` 的包。

## 具体区别

| | 中国版（无后缀） | 国际版（`intl`） |
| --- | --- | --- |
| 适用网络 | 中国大陆 | 其它地区 |
| 模型 / 运行时 | 从 [xkapps.cn](https://www.xkapps.cn/apps/glyphix/download) 下载离线包后导入；应用内不提供在线下载 | 在「引擎中心」内直接从 `huggingface.co` / `github.com` 下载；也可导入离线包 |
| 界面初始语言 | 简体中文（`zh-CN`） | 英文（`en-US`） |
| GitHub 下载加速 | 默认开启（前缀 `https://gh-proxy.org/`） | 关闭，直连 |
| 官网 / 下载页 | [xkapps.cn](https://www.xkapps.cn/apps/glyphix/download) | [xkapp.dev](https://www.xkapp.dev/apps/glyphix/download) |

界面语言随时可在「设置 → 语言」中切换，版本只决定初始值；其余界面与功能完全一致。

## 安装包命名

`<version>` 为发布版本号，例如 `0.1.1`。

| 平台 | 中国版 | 国际版 | 启动方式 |
| --- | --- | --- | --- |
| Windows 10/11 x64（便携版） | `Glyphix_<version>_win-x64_portable.zip` | `Glyphix_<version>_win-x64_portable_intl.zip` | 解压后运行 `Glyphix\Glyphix.exe` |
| Linux x64（压缩包） | `Glyphix_<version>_linux-x64.tar.gz` | `Glyphix_<version>_linux-x64_intl.tar.gz` | `tar -xzf` 后执行 `./Glyphix/Glyphix` |
| Debian / Ubuntu 24.04+ | `glyphix_<version>_amd64.deb` | `glyphix_<version>-intl_amd64.deb` | `sudo apt install ./<文件>.deb`，然后运行 `glyphix` |
| Fedora 44+ / RHEL | `glyphix-<version>-1.x86_64.rpm` | `glyphix-<version>-1-intl.x86_64.rpm` | `sudo dnf install ./<文件>.rpm`，然后运行 `glyphix` |
| macOS 14+ | 暂无预编译包，需从源码构建 | 同左 | — |

所有构建都是自包含的 x64 包，无需预先安装 .NET 运行时。Release 附件里的 `update.json` 是应用内更新用的清单，
不是安装包。

## 首次使用

1. 启动应用，打开「引擎中心」。
2. 获取模型：
   - 中国版：从 [xkapps.cn](https://www.xkapps.cn/apps/glyphix/download) 下载离线模型包，再导入。
   - 国际版：直接在「引擎中心」内下载。
3. 若当前构建还需要共享运行时，用同样方式安装或导入。

## 常见问题

- 国际版在线下载卡住或失败 → 在「设置 → 代理」中配置代理。
- 中国版「引擎中心」没有下载按钮是正常的，请使用导入入口，导入从 [xkapps.cn](https://www.xkapps.cn/apps/glyphix/download) 下载的离线包。
- 换版本就是用另一个包替换应用；两个版本使用相同的用户级配置目录，设置与任务记录会保留。
