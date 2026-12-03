# Glyphix Windows 出包（绿色版 zip）

Windows 只有一种分发形态：**绿色版**（免安装 zip）。一条命令 `pwsh build/PackWin.ps1`，解压后双击 `Glyphix.exe` 即可用——不需要安装、不需要代码签名证书，也不依赖 Windows SDK。

> 三平台出包脚本与文档：Windows（本文）｜[Linux](linux-package.md)｜[macOS](macos-package.md)。三者参数命名一致，安装包都不含模型与运行时。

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
| `-Runtime win-x64\|win-arm64` | 目标架构 |
| `-Configuration` | 默认 `Release` |
| `-Version` | 覆盖版本号，默认取 `Directory.Build.props` 的 `<Version>`（只用于文件名） |
| `-Edition cn\|intl` | 国内版 / 国际版 |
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
└── *.dll / *.json                          # 自包含 .NET 运行时与依赖
```

脚本做的事：`dotnet publish`（自包含 + 部分裁剪）→ 精简（pdb / DAC / DiaSymReader，约省 100 MB）→ 压缩。安装包不含模型与运行时。

裁剪参数写在 `Directory.Build.props`，在「Release + 自包含发布」下对**三端**生效：`TrimMode=partial` 只裁带 `IsTrimmable` 标记的程序集（.NET 框架 + Avalonia），本项目程序集整份保留，XAML / JSON 反射不受影响；Windows 实测解压后 135 MB → 79 MB，zip 约 60 MB → 35 MB。改裁剪相关参数后，三端都要重跑各自的「验证」清单。

- 暂存目录 `.tmp/win/pkg/Glyphix`，调文案时可反复 `-SkipPublish`。
- 压缩时排除运行期目录：`models/`、`tools/`、`logs/`、`Glyphix.exe.WebView2/`（`*.WebView2`）。试跑过暂存目录再 `-SkipPublish`，否则这些目录会把包从 35 MB 撑到 GB 级。
- 精简还删掉 `createdump.exe`（运行时崩溃转储工具）：DAC 已随包删掉，留着也分析不了转储。
- 绿色版目录可写，模型与日志默认就留在解压目录（整个文件夹拷走即完成迁移）。
- 解压到只读位置（如 `Program Files`）时自动降级到 `%LOCALAPPDATA%\Glyphix`；也可用环境变量 `GLYPHIX_HOME` 指定位置。

---

## 三、模型与运行时

安装包**不含**模型与共享运行时：用户在引擎中心联网安装，或导入离线包（模型包 / 运行时包）。这样包体积稳定在 35 MB 左右，也不需要在出包机上准备素材。

落点（绿色版目录可写时跟着解压目录走，只读时降级）：

| 资源 | 落点（解压目录可写） | 解压目录只读时 |
|---|---|---|
| 模型 | `<解压目录>\models\{engineId}\{modelId}\{version}\` | `%LOCALAPPDATA%\Glyphix\models\...` |
| 运行时 | `<解压目录>\tools\{kind}\{rid}\` | `%LOCALAPPDATA%\Glyphix\tools\{kind}\{rid}\` |

---

## 四、验证（发布前）

在**干净**的 Windows 10 2004+ / Windows 11 虚拟机（或另一台机器）里解压一次：

- [ ] 解压得到单个 `Glyphix/` 目录，双击 `Glyphix.exe` 能启动（无缺失 DLL 报错）
- [ ] 断网启动无报错；联网后引擎中心能安装模型与共享运行时
- [ ] 「引擎中心」能导入离线包，完成一次图片识别
- [ ] 把整个目录复制到另一路径仍可运行（无绝对路径依赖）
- [ ] 删除目录后系统里没有残留注册表项 / 服务（绿色版应做到零安装痕迹）

---

## 五、常见问题

| 现象 | 原因 / 处理 |
|---|---|
| 双击提示「Windows 已保护你的电脑」 | 未签名的 exe 走 SmartScreen；点「更多信息 → 仍要运行」 |
| 启动后模型目录是空的 | 解压目录只读（`Program Files` 等），已降级到 `%LOCALAPPDATA%\Glyphix`；设 `GLYPHIX_HOME` 可固定位置 |
| 绿色版升级 | 解压新 zip 覆盖旧目录（保留 `models/`、`tools/`、`logs/` 即可），无需卸载 |
| 包体积异常大 | 检查是否带了 `-KeepDebugSymbols`（保留 pdb 会多出约 100 MB） |
| 启动报缺失方法 / 类型（`MissingMethodException`、`NotSupportedException`） | 裁剪裁掉了反射用到的成员：public 方法若只被反射调用，补 `[DynamicDependency]`，或把该程序集从裁剪中排除（`<TrimmerRootAssembly Include="..." />`） |
