# Glyphix Windows 出包（绿色版 zip）

Windows 只有一种分发形态：**绿色版**（免安装 zip）。一条命令 `pwsh build/PackWin.ps1`，解压后双击 `Glyphix.exe` 即可用——不需要安装、不需要代码签名证书，也不依赖 Windows SDK。

> 三平台出包脚本与文档：Windows（本文）｜[Linux](linux-package.md)｜[macOS](macos-package.md)。三者参数命名一致，随包素材布局相同。

---

## 一、准备（仅首次）

| 用途 | 工具 | 说明 |
|---|---|---|
| 编译发布 | .NET 10 SDK | `dotnet --version` 应为 10.x |
| 运行脚本 | PowerShell 7+（`pwsh`） | 系统自带 Windows PowerShell 5.1 也可，但建议 7 |

绿色版只需要这两样：不需要 Windows SDK、不需要 `makeappx` / `signtool`，也没有证书流程。脚本**不会自动下载**任何工具。

---

## 二、出包

```powershell
pwsh build/PackWin.ps1                                     # 默认 win-x64 / Release / 国内版
pwsh build/PackWin.ps1 -Runtime win-arm64                  # ARM64
pwsh build/PackWin.ps1 -Edition intl                       # 国际版（去掉 hf-mirror.com 镜像，文件名带 _intl）
pwsh build/PackWin.ps1 -SkipPublish                        # 复用 .tmp/win/pkg/Glyphix，只重新压缩
```

| 参数 | 说明 |
|---|---|
| `-Runtime win-x64\|win-arm64` | 目标架构，同时决定随包运行时只取哪个架构的包 |
| `-Configuration` | 默认 `Release` |
| `-Version` | 覆盖版本号，默认取 `Directory.Build.props` 的 `<Version>`（只用于文件名） |
| `-Edition cn\|intl` | 国内版 / 国际版 |
| `-BundledModels <dir>` | 随包模型素材目录，默认 `<仓库>/.res/bundled-models` |
| `-BundledRuntimes <dir>` | 随包运行时素材目录，默认 `<仓库>/.res/bundled-runtimes` |
| `-Models <list>` | 只随包指定模型，见第三节 |
| `-Runtimes <list>` | 只随包指定运行时，见第三节 |
| `-SkipPublish` | 跳过 publish，只重新压缩 |
| `-KeepDebugSymbols` | 保留 pdb 与调试器组件（体积约 +100 MB） |

产物在 `.tmp/out/win/`，结束时打印体积与 SHA-256：

| 文件 | 说明 |
|---|---|
| `Glyphix_<版本>_<rid>_portable.zip` | 绿色版（国内版） |
| `Glyphix_<版本>_<rid>_portable_intl.zip` | 国际版 |

zip 里只有顶层 `Glyphix/` 一个目录，解压不会散落一地：

```
Glyphix/
├── Glyphix.exe                             # 双击即用，无需安装
├── *.dll / *.json                          # 自包含 .NET 运行时与依赖
├── bundled-models/{engineId}/{modelId}/{version}/**
└── bundled-runtimes/{kind}/{rid}/**
```

脚本做的事：`dotnet publish`（自包含）→ 拷入随包模型 → 拷入随包运行时（跨架构直接报错）→ 精简（pdb / DAC / DiaSymReader，约省 100 MB）→ 压缩。

- 暂存目录 `.tmp/win/pkg/Glyphix`，换素材或调文案时可反复 `-SkipPublish`。
- 绿色版目录可写，模型与日志默认就留在解压目录（整个文件夹拷走即完成迁移）。
- 解压到只读位置（如 `Program Files`）时自动降级到 `%LOCALAPPDATA%\Glyphix`；也可用环境变量 `GLYPHIX_HOME` 指定位置。

---

## 三、随包资源（模型 / 共享运行时）

### 3.1 素材从哪来

默认读仓库里的 `.res/`（体积大、不进版本库，`.gitignore` 已忽略）：

```
<仓库>/.res/bundled-models/{engineId}/{modelId}/{version}/**
<仓库>/.res/bundled-runtimes/{kind}/{rid}/**
```

也可以直接把本机**已安装**的数据目录当素材（结构完全一致），免去手工拷贝：

```powershell
# 带版面模型、minicpm-ocr-1.0 与运行时
pwsh build/PackWin.ps1 -Models 'ppdoclayout-v3-onnx,minicpm-ocr-1-0-q4km' -Runtimes llama.cpp -BundledModels "$env:LOCALAPPDATA\Glyphix\models" -BundledRuntimes "$env:LOCALAPPDATA\Glyphix\tools"
```

> `.staging`（下载暂存）、`.state`（卸载标记）这类点目录会自动跳过，不会被当成素材打进包。
>
> 应用侧不看清单的 `"bundled"` 标记：只要 `Glyphix/bundled-models/{engineId}/{modelId}/{version}/` 里有这一版权重，首次启动就会复制到 `models/` 并当作已安装。所以 `-Models` 想挑哪几个都行，不必改 `catalog/models.json`。

### 3.2 选择表达式（`-Models` / `-Runtimes`）

匹配键是 **modelId** 或 **engineId/modelId**，两者都行：

| 写法 | 结果 |
|---|---|
| `-Models 'ppocr-v6-tiny'` | 按 modelId 匹配（不区分引擎） |
| `-Models 'ppocr-v6/ppocr-v6-tiny'` | 按 engineId/modelId 匹配（推荐，无歧义） |
| `-Models 'ppocr-v6'` | **不匹配**：engineId 不是选择键 → `已附带 0 个模型` + 告警 |
| `-Models 'ppocr-v6-tiny,minicpm-ocr-1-0-q4km'` | 逗号分隔多个（也可重复传参） |
| 不传 `-Models` | 全部随包 |

运行时同理，且 rid 必须与 `-Runtime` 一致：

| 写法 | 结果 |
|---|---|
| `-Runtimes llama.cpp` | 取 `llama.cpp/<当前 rid>` |
| `-Runtimes llama.cpp/win-x64` | 显式 rid；写成 `win-arm64` 而 `-Runtime win-x64` 会直接报错 |
| 不传 `-Runtimes` | 全部（每种运行时只取当前 rid） |

不知道有哪些 id 时，列一下本机已安装的：

```powershell
Get-ChildItem "$env:LOCALAPPDATA\Glyphix\models" -Directory | ForEach-Object {
    $engine = $_.Name
    Get-ChildItem $_.FullName -Directory | ForEach-Object { "$engine/$($_.Name)" }
}
```

出包后**先看这两行**，`0 个模型` 就说明选择项没命中：

```
已附带 1 个模型（3 个文件，124.5 MB）
已附带 1 个运行时（53 个文件，60.1 MB）
```

### 3.3 应用侧落点

随包资源只读取，清单就绪后复制到数据目录：

| 资源 | 落点（解压目录可写） | 解压目录只读时 |
|---|---|---|
| 模型 | `<解压目录>\models\{engineId}\{modelId}\{version}\` | `%LOCALAPPDATA%\Glyphix\models\...` |
| 运行时 | `<解压目录>\tools\{kind}\{rid}\` | `%LOCALAPPDATA%\Glyphix\tools\{kind}\{rid}\` |

---

## 四、验证（发布前）

在**干净**的 Windows 10 2004+ / Windows 11 虚拟机（或另一台机器）里解压一次：

- [ ] 解压得到单个 `Glyphix/` 目录，双击 `Glyphix.exe` 能启动（无缺失 DLL 报错）
- [ ] 首次启动后 `<解压目录>\models`、`<解压目录>\tools` 有内容（随包资源已就位）
- [ ] 断网启动无报错；引擎中心里随包模型/运行时显示「已安装」
- [ ] 「引擎中心」能导入离线包，完成一次图片识别
- [ ] 把整个目录复制到另一路径仍可运行（无绝对路径依赖）
- [ ] 删除目录后系统里没有残留注册表项 / 服务（绿色版应做到零安装痕迹）

---

## 五、常见问题

| 现象 | 原因 / 处理 |
|---|---|
| `已附带 0 个模型` + 告警 | `-Models` 写成了 engineId；改成 `engineId/modelId` 或 modelId，见 3.2 |
| 运行时选择报错「只能随当前架构」 | `-Runtimes` 里写了别的 rid；去掉 rid 或与 `-Runtime` 保持一致 |
| 双击提示「Windows 已保护你的电脑」 | 未签名的 exe 走 SmartScreen；点「更多信息 → 仍要运行」 |
| 启动后模型目录是空的 | 解压目录只读（`Program Files` 等），已降级到 `%LOCALAPPDATA%\Glyphix`；设 `GLYPHIX_HOME` 可固定位置 |
| 绿色版升级 | 解压新 zip 覆盖旧目录（保留 `models/`、`tools/`、`logs/` 即可），无需卸载 |
| 包体积异常大 | 源目录混入了其他平台/多个版本；用 `-Models` / `-Runtimes` 限定，或检查是否带了 `-KeepDebugSymbols` |
