# 构建运行时离线包

把 llama.cpp 官方运行时下载并转换成应用「导入离线包」可识别的格式（`glyphix-runtime.json` + `payload/`），用于离线分发。

> 在线安装与离线导入是两条独立路径：应用在线安装仍直接使用官方原始压缩包；本脚本产出的离线包只用于导入。

## 快速开始

```powershell
# 演练：只看会处理哪些包，不下载
pwsh build/BuildRuntimePacks.ps1 -DryRun

# 只做 Windows x64 的 CPU 与 CUDA 12.4
pwsh build/BuildRuntimePacks.ps1 -Rid win-x64 -Backend cpu,cuda-12.4

# 经 GitHub 镜像前缀下载（默认 https://gh-proxy.org/）
pwsh build/BuildRuntimePacks.ps1 -GithubMirror -Rid win-x64

# 全量生成，再发布到模型 Release
pwsh build/BuildRuntimePacks.ps1
pwsh build/PublishModels.ps1 -Tag models
```

产物默认落在 `C:\Users\ke\dev\llm-models\apps\Glyphix`，文件名形如 `llama-cpp-win-x64-cuda-12.4.zip`。

## 参数

| 参数 | 说明 |
| --- | --- |
| `-Rid` | 只处理指定平台（如 `win-x64`、`linux-x64`、`osx-x64`），省略为全部 |
| `-Backend` | 只处理指定后端（如 `cpu`、`cuda-12.4`、`vulkan`、`metal`），省略为全部 |
| `-Version` | 覆盖 llama.cpp 构建号（如 `b13000`），省略则用清单里的版本 |
| `-SourceDir` | 输出目录，默认与 PublishModels 的源目录一致 |
| `-Proxy` | 下载代理，默认直连；传地址（如 `http://127.0.0.1:1001`）启用，端口不通自动回退直连 |
| `-GithubMirror` | 把 GitHub 下载地址改写为「镜像前缀 + 原地址」，用于加速 |
| `-GithubMirrorPrefix` | 镜像前缀，默认 `https://gh-proxy.org/`；可省略协议与结尾斜杠，自动补齐 |
| `-Force` | 覆盖已存在的产物 |
| `-DryRun` | 只打印处理计划，不下载、不转换 |
| `-KeepIntermediates` | 保留解压中间产物（排查用） |

## 流程

```
读取 catalog/runtimes.json
  → 按 RID / 后端筛选
  → 下载主包 + 附属包（如 CUDA 运行库）
  → 校验大小与 sha256
  → 解压、摊平单层根目录、合并附属包
  → 逐文件算 sha256
  → 打包为 glyphix-runtime-package zip
```

## 规则

- 默认遍历清单里全部平台与后端；包多、总量大，建议用 `-Rid` / `-Backend` 分批处理。
- 已存在产物默认跳过，需 `-Force` 覆盖；已下载且校验通过的源包会复用，不重复下载。
- `-Version` 换构建号时，下载地址按旧版本号整体替换；清单哈希随之失效，脚本会跳过下载校验并提示。
- 单包不超过 2 GiB（GitHub Release 单个资产上限）。
- 发布清单片段输出在 `%TEMP%\glyphix-runtime-packs\catalog-fragment.json`，含文件名、RID、后端、大小与 sha256。
- 这些是离线导入包，**不要**写进 `catalog/runtimes.json` 的 `urls`，否则在线安装会解压失败。