# Glyphix Linux 出包（AppImage / deb / rpm）

出包只需一条命令：`build/PackLinux.sh`。本文按「装工具 → 出包 → 验证 → 发布」四步走，只写必要内容。

> 三平台出包脚本与文档：Windows（[windows-package.md](windows-package.md)）｜Linux（本文）｜macOS（[macos-package.md](macos-package.md)）。三者随包参数与素材布局一致。

---

## 一、准备（仅首次）

在一台 Linux 机器上（Ubuntu/Debian 或 Fedora 均可交叉出全部格式），先装：

| 用途 | 工具 | Debian/Ubuntu | Fedora |
|---|---|---|---|
| 编译发布 | `dotnet`（.NET 10 SDK） | 官方脚本安装 | `sudo dnf install dotnet-sdk-10.0` |
| 设置 rpath | `patchelf` | `sudo apt install patchelf` | `sudo dnf install patchelf` |
| deb | `dpkg-deb` | `sudo apt install dpkg-dev` | `sudo dnf install dpkg-dev` |
| rpm | `rpmbuild` | `sudo apt install rpm` | `sudo dnf install rpm-build` |
| AppImage | `appimagetool` | 手动下载 | 手动下载 |

`appimagetool` **不自动下载**：从 <https://github.com/AppImage/appimagetool/releases> 取 `appimagetool-x86_64.AppImage`（arm64 取对应架构），放到 `~/.local/bin/` 并：

```bash
chmod +x ~/.local/bin/appimagetool-x86_64.AppImage
ln -s appimagetool-x86_64.AppImage ~/.local/bin/appimagetool
```

> 无 FUSE 的容器/最小化系统不必特殊处理，脚本已设 `APPIMAGE_EXTRACT_AND_RUN=1`。

---

## 二、出包

```bash
./build/PackLinux.sh -f appimage -f deb -f rpm
```

常用参数：

| 参数 | 说明 |
|---|---|
| `-f tar\|appimage\|deb\|rpm` | 目标格式，可重复；默认只出 `tar.gz` |
| `-r linux-arm64` | 架构，默认 `linux-x64` |
| `-v 0.1.0` | 覆盖版本号，默认取 `Directory.Build.props` 的 `<Version>` |
| `-c Debug` | 构建配置，默认 `Release` |
| `-e intl` | 国际版，去掉清单里的 `hf-mirror.com` 镜像（默认 `cn`，镜像优先） |
| `-b, --bundled-models <dir>` | 随包模型素材目录（默认 `<仓库>/.res/bundled-models`） |
| `-t, --bundled-runtimes <dir>` | 随包运行时素材目录（默认 `<仓库>/.res/bundled-runtimes`） |
| `-M, --models <list>` | 只随包指定模型，逗号分隔：`ppocr-v6-tiny` 或 `ppocr-v6/ppocr-v6-tiny` |
| `-R, --runtimes <list>` | 只随包指定运行时，逗号分隔：`llama.cpp` 或 `llama.cpp/linux-x64` |
| `-m "Name <mail>"` | deb/rpm 维护者字段 |
| `-n, --package-name <name>` | 包名（rpm `Name` / deb `Package`），默认 `glyphix`；用来标识这一包装了哪些模型 |
| `--variant cpu\|gpu` | 版本标识：进包名（`glyphix` → `glyphix-gpu`）与产物名；声明 `gpu` 会校验随包运行时确实含 GPU 后端库 |
| `--skip-publish` | 复用 `.tmp/linux/Glyphix`，只重新出包（调包格式时省时间） |
| `--keep-symbols` | 保留 pdb 与调试器组件（排障用） |

产物在 `.tmp/out/linux/`：

| 格式 | 文件名 | 安装/运行 |
|---|---|---|
| tar.gz | `Glyphix_<版本>_linux-x64.tar.gz` | `tar -xzf … && cd Glyphix && ./Glyphix` |
| AppImage | `Glyphix-<版本>-x86_64.AppImage` | `chmod +x … && ./…` |
| deb | `<包名>_<版本>_amd64.deb` | `sudo dpkg -i …`，卸载 `sudo apt remove <包名>` |
| rpm | `<包名>-<版本>-1.x86_64.rpm` | `sudo dnf install ./…`，卸载 `sudo dnf remove <包名>` |

包名默认 `glyphix`，`-n` 可改（tar / AppImage 文件名固定为 `Glyphix`）。用包名标识「这一包装了哪些模型」：

```bash
./build/PackLinux.sh -f rpm -n glyphix-minicpm \
  -M 'minicpm-ocr-1-0-q4km' -R llama.cpp
# → .tmp/out/linux/glyphix-minicpm-0.1.0-1.x86_64.rpm
```

CPU / GPU 版本标识用 `--variant`：

```bash
./build/PackLinux.sh -f rpm -f tar --variant gpu \
  -t /path/to/bundled-runtimes -R llama.cpp
# → glyphix-gpu-0.1.0-1.x86_64.rpm、Glyphix_0.1.0_linux-x64_gpu.tar.gz
```

- 标识进**包名**（`glyphix` → `glyphix-gpu`，已带同后缀不重复加）与 **tar / AppImage 文件名**；deb/rpm 文件名由包名派生，不再重复。
- 声明 `gpu` 时脚本会检查随包运行时里有没有 GPU 后端库（`libggml-cuda*` / `libggml-vulkan*` / `ggml-vulkan.dll` 等）。**随包了 CPU 版运行时却标 gpu 会直接失败**，避免发出去误导用户；没随包运行时只提示（GPU 版由用户自行导入）。
- 标识只影响分发命名。推理实际走 GPU 还是 CPU 由应用启动时探测决定（GPU 优先、CPU 兜底），与标识无关。

> `-n` 只改包的身份与产物文件名，`/opt/glyphix`、`/usr/bin/glyphix`、desktop 与图标都不变。
> 因此**不同包名的变体装不进同一台机器**（文件冲突），换包名之前先卸载旧包；也让 `dnf` / `apt` 认得出这是不同的包，不会互相当作升级。

脚本结尾会打印每个包的体积与 SHA-256，发布时一起贴出去。

## 二·补、国内版 / 国际版

同一个清单、同一份代码，只有一个编译期开关：

| 版本 | 开关 | 下载地址 |
|---|---|---|
| 国内版（默认） | 不传 | 镜像优先：`hf-mirror.com` → 官方地址 |
| 国际版 | `-p:GlyphixEdition=intl`（脚本：`-e intl` / `-Edition intl`） | 只保留官方地址，镜像在清单解析后剔除 |

```bash
./build/PackLinux.sh -e intl -f rpm -f deb -f appimage
pwsh build/PackWin.ps1 -Edition intl
dotnet publish src/Glyphix.Desktop -c Release -p:GlyphixEdition=intl   # 手工发布
```

要点：

- 镜像过滤在**解析之后**做，所以远程清单（`catalogSource`）与本地缓存同样生效；缓存文件本身不改写。
- 某个模型的地址**全是镜像**时原样保留：宁可留着镜像，也不让条目变成不可下载。
- 国际版产物文件名带 `-intl`（tar.gz 为 `_intl`），与国内版不会互相覆盖；deb/rpm 的包名与版本号不变，两个版本不能同时安装。
- 启动日志第一行会打印「构建版本：cn / intl」，确认拿到的是哪一版。
- 界面默认语言同样跟版本走：国内版 `zh-CN`、国际版 `en-US`（设置里没选过语言时生效；选过之后以设置为准，不再随版本变化）。

## 二·再补、模型与日志落在哪里

模型（可几个 GB）与日志默认放**应用目录**，应用目录不可写时降级到 XDG 标准位置：

| 分发方式 | 应用目录可写 | 模型 | 日志 |
|---|---|---|---|
| `tar.gz` 解压运行 | 是 | `<解压目录>/Glyphix/models` | `<解压目录>/Glyphix/logs` |
| `--appimage-extract` 后 `AppRun` | 是 | `squashfs-root/models` | `squashfs-root/logs` |
| AppImage 直接运行 | 否（只读挂载） | `~/.local/share/Glyphix/models` | `~/.local/state/Glyphix/logs` |
| deb / rpm（`/opt/glyphix`） | 否（root 所有） | `~/.local/share/Glyphix/models` | `~/.local/state/Glyphix/logs` |

- 判定在启动时做：对目标目录写一个探测文件，写不进去就降级，并在日志里记一条警告（含原路径与降级路径）。
- 需要指定位置（便携 U 盘、大容量盘、内网共享）时设环境变量，优先级高于上面全部：

```bash
GLYPHIX_HOME=/data/glyphix ./Glyphix
GLYPHIX_HOME=/data/glyphix /opt/glyphix/Glyphix
```

- 模型默认不随包安装：deb/rpm 卸载只会删 `/opt/glyphix` 下的程序文件（含随包的 `bundled-models` / `bundled-runtimes`），不会碰用户目录里下载或导入的模型/运行时；但反过来，用户目录里的内容在卸载后仍占空间，需要手动清理。
- 同一台机器上 rpm/deb 版与 AppImage 版共用同一份 `~/.local/share/Glyphix/models`，装一次两边都能用。

## 二·叁、随包模型（免下载）

清单里标了 `"bundled": true` 的模型（当前是 `ppocr-v6-tiny`、`ppdoclayout-v3-onnx`）随安装包分发，用户装完即可用，不联网。

**素材目录**（布局必须和模型目录一致，且**不进版本库**、已加入 `.gitignore`）：

```
<仓库>/.res/bundled-models/
├── ppocr-v6/ppocr-v6-tiny/6.0.0/{det.onnx,rec.onnx,keys.txt}
└── ppdoclayout-v3/ppdoclayout-v3-onnx/1.0.0/...
```

素材怎么来（任选）：

- 在开发机上先跑一次应用，安装这两个模型，然后从模型目录整份复制；`keys.txt` 必须是转换后的字典（安装流程已把 `inference.yml` 转成字符表，不要拿原始 yml）；
- 或者从已导出的模型包 zip 解开，按上面的层级摆好。

**打包脚本行为**：

1. `PackLinux.sh` 按 `--models` 选择复制到产物里的 `bundled-models/`（不传则全部）：

```bash
./build/PackLinux.sh --models ppocr-v6-tiny            # 只带这一个（按 modelId）
./build/PackLinux.sh --models ppocr-v6/ppocr-v6-tiny   # 按 engineId/modelId 精确指定
./build/PackLinux.sh --models 'ppocr-v6-tiny,ppdoclayout-v3-onnx'  # 多个
```

2. 应用**清单就绪后**把 `{App}/bundled-models/{engineId}/{modelId}/{version}/` 复制到模型目录（约 137 MB，一次），之后按普通已安装模型处理；
3. 找不到素材目录时只告警——包仍然能出，但这两个模型会显示「未安装」并可联网安装；
4. 这两个模型可以卸载：卸载后在 `{Model}/.state/uninstalled-bundled.json` 记一条 `{modelId: version}`，之后启动不再自动复制；重新点「安装」即可恢复并清除标记。随安装包升级到更高版本时标记失效，新版权重仍会自动就位。

校验：断网启动应用，引擎中心里这两个模型应显示「已安装」，点安装也不会联网。

## 二·肆、随包运行时（免下载）

清单里声明的共享运行时（当前只有 llama.cpp）也可以随包分发，用户装完即可用，不联网。只放**本平台**的包（`win-x64` / `osx-x64` / `linux-x64` 各放各的；清单目前只发 x64）。

**素材目录**（不进版本库，已加入 `.gitignore`），两种摆法都认：

```
<仓库>/.res/bundled-runtimes/
├── llama.cpp/linux-x64/{llama-server, llama-cli, *.so}       # 手写布局
└── llama-cpp-b12675-linux-x64/                              # 应用里「导出运行时包」解开的目录
    ├── glyphix-runtime.json
    └── payload/llama-b12675/{llama-server, *.so}
```

后者按清单里的 `kind` / `rid` 自动落到 `{kind}/{rid}/`，并上移 `payload` 里的单层根目录，无需手工摊平；只取本平台的包，其它平台的目录留在素材里不会被打进产物。`.zip` 形式的导出包要先手工解压（脚本不自动解压）。

**行为**：

1. `PackLinux.sh` 按 `--runtimes` 选择、并**只复制当前架构（`--rid`）的包**，写入产物里的 `bundled-runtimes/`：

```bash
./build/PackLinux.sh --runtimes llama.cpp        # 只带 llama.cpp 在本架构的包
./build/PackLinux.sh --runtimes llama.cpp/linux-x64   # 显式 rid，必须与 --rid 一致
```

2. 应用**清单就绪后**把 `{App}/bundled-runtimes/{kind}/{rid}/` 复制到 `{Data}/tools/{kind}/{rid}/`（约 24 MB，一次），之后按普通已安装运行时处理；
3. 应用目录只读不影响——deb/rpm 的 `/opt/glyphix`、AppImage 的 squashfs、macOS 的 `.app` 都只**读**，写入全部落在用户可写的数据目录（见「二·再补」表格）；
4. 复制与导入后会兜底补齐可执行位（`chmod +x`）与 `libX.so.MAJOR` 这类 SONAME 链接（zip 存不了软链接、tar 解压历史上会跳过链接）；不会出现 `Permission denied` 或 `cannot open shared object file`；
5. 用户点「移除」后在 `{Data}/tools/.state/uninstalled-bundled.json` 记一条 `{runtimeId: version}`，之后启动不再复制；重新「安装」或导入同平台的运行时包即可恢复；
6. 素材缺失只告警：该运行时显示「未安装」，可联网安装或导入运行时包。
7. 导出的运行时包不含 `runtime.json`（本机安装记录：来源地址、安装时间），导入与随包复制时按实际来源重新生成；导入后的目录结构与在线安装一致（单层根目录会被上移）。
8. 随包与清单里的运行时都是 **CPU 版**。GPU 版由用户自行导入：把 GPU 版 llama.cpp 作为运行时包导入，或直接放进 `~/.local/share/Glyphix/tools/llama.cpp/linux-x64/`。应用启动时探测该目录里的后端库（`libggml-cuda.so` / `libggml-vulkan.so`）与系统驱动，两者都就绪才传 `-ngl 999`；否则 `-ngl 0`，GPU 启动失败还会原地回落 CPU 重试。

校验：断网启动，引擎中心「共享运行时」应显示「已安装」，选中依赖 llama.cpp 的引擎能正常识别。装了 GPU 版运行时的话，日志里应出现 `运行时 GPU 探测：后端 CUDA，... → -ngl 999`。

---

## 三、脚本做了什么

1. `dotnet publish` 自包含发布到 `.tmp/linux/Glyphix`（不依赖用户机器上的 .NET）。
2. 删除 `*.pdb`、`libmscordaccore.so*`、`libmscordbi.so*`、`libcoreclrtraceptprovider.so`（运行不需要；最后一个会带来 `liblttng-ust.so.0` 的假依赖）。spec 里另有 `__requires_exclude ^liblttng.*` 兜底，防止回归。
3. 校验 `Glyphix` + `libSkiaSharp.so`、`libHarfBuzzSharp.so`、`libonnxruntime.so`、`libpdfium.so` 齐全，缺任何一个直接失败。
4. `chmod +x Glyphix` 并 `patchelf --set-rpath '$ORIGIN'`，保证从任意目录启动都能加载同目录 `.so`。
5. 从 `.res` 取 logo 生成 `glyphix.svg` 与 `Glyphix.desktop`（`Name=Glyphix`、`Name[zh_CN]=文眸`）。
6. 按格式组装：deb/rpm 装到 `/opt/glyphix` + `/usr/bin/glyphix` 启动器；AppImage 用 `AppRun`；tar.gz 附带 `install-desktop.sh`。

---

## 四、验证（发布前）

在**干净**的系统或容器里各装一次，逐项确认：

```bash
sudo dpkg -i glyphix_0.1.0_amd64.deb        # 或 sudo dnf install ./glyphix-0.1.0-1.x86_64.rpm
glyphix                                     # 能启动
./Glyphix-0.1.0-x86_64.AppImage              # 能启动
```

- [ ] 启动无报错（尤其无 `libSkiaSharp` 版本不兼容的警告）
- [ ] 应用列表里能搜到「Glyphix」/「文眸」，图标正常
- [ ] 引擎中心能导入模型包并完成一次识别
- [ ] 随包运行时显示「已安装」（断网也能识别 llama.cpp 系引擎）
- [ ] `ldd /opt/glyphix/Glyphix | grep "not found"` 无输出
- [ ] `rpm -qpR glyphix-*.rpm | grep -E "lttng|mscordac"` 无输出（auto 依赖漏清会导致 `dnf install` 报冲突）

---

## 五、发布

1. 改 `Directory.Build.props` 的 `<Version>` 并提交（三包同版本）。
2. 出全部格式，记录体积与 SHA-256。
3. 上传到发行页，附 `docs/usage.md` 的 Linux 部分与最低系统要求（自包含发布，需 glibc 与 .NET 10 支持矩阵一致；建议 Ubuntu 22.04+ / Fedora 36+ 起，以实测为准）。

> 注意：全局配置在构建时按版本嵌入程序集（`appconfig.cn.json` / `appconfig.intl.json`），安装目录里没有可编辑的 `appconfig.json`；要改 `features.enableInstall` 等开关或链接，改对应源码文件后重新构建打包。
