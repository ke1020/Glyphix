# Glyphix Linux 出包（AppImage / deb / rpm）

出包只需一条命令：`build/PackLinux.sh`。本文按「装工具 → 出包 → 验证 → 发布」四步走，只写必要内容。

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
| `-m "Name <mail>"` | deb/rpm 维护者字段 |
| `--skip-publish` | 复用 `.tmp/linux/Glyphix`，只重新出包（调包格式时省时间） |
| `--keep-symbols` | 保留 pdb 与调试器组件（排障用） |

产物在 `.tmp/out/linux/`：

| 格式 | 文件名 | 安装/运行 |
|---|---|---|
| tar.gz | `Glyphix_<版本>_linux-x64.tar.gz` | `tar -xzf … && cd Glyphix && ./Glyphix` |
| AppImage | `Glyphix-<版本>-x86_64.AppImage` | `chmod +x … && ./…` |
| deb | `glyphix_<版本>_amd64.deb` | `sudo dpkg -i …`，卸载 `sudo apt remove glyphix` |
| rpm | `glyphix-<版本>-1.x86_64.rpm` | `sudo dnf install ./…`，卸载 `sudo dnf remove glyphix` |

脚本结尾会打印每个包的体积与 SHA-256，发布时一起贴出去。

## 二·补、国内版 / 国际版

同一个清单、同一份代码，只有一个编译期开关：

| 版本 | 开关 | 下载地址 |
|---|---|---|
| 国内版（默认） | 不传 | 镜像优先：`hf-mirror.com` → 官方地址 |
| 国际版 | `-p:GlyphixEdition=intl`（脚本：`-e intl` / `-Edition intl`） | 只保留官方地址，镜像在清单解析后剔除 |

```bash
./build/PackLinux.sh -e intl -f rpm -f deb -f appimage
pwsh build/PackMsix.ps1 -Edition intl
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

- 模型不随包安装，deb/rpm 卸载只会删 `/opt/glyphix` 下的程序文件，不会碰用户目录里的模型；但反过来，用户目录里的模型在卸载后仍占空间，需要手动清理。
- 同一台机器上 rpm/deb 版与 AppImage 版共用同一份 `~/.local/share/Glyphix/models`，装一次两边都能用。

## 二·叁、随包模型（免下载）

清单里标了 `"bundled": true` 的模型（当前是 `ppocr-v6-tiny`、`ppdoclayout-v3-onnx`）随安装包分发，用户装完即可用，不联网。

**素材目录**（布局必须和模型目录一致，且**不进版本库**、已加入 `.gitignore`）：

```
<仓库>/bundled-models/
├── ppocr-v6/ppocr-v6-tiny/6.0.0/{det.onnx,rec.onnx,keys.txt}
└── ppdoclayout-v3/ppdoclayout-v3-onnx/1.0.0/...
```

素材怎么来（任选）：

- 在开发机上先跑一次应用，安装这两个模型，然后从模型目录整份复制；`keys.txt` 必须是转换后的字典（安装流程已把 `inference.yml` 转成字符表，不要拿原始 yml）；
- 或者从已导出的模型包 zip 解开，按上面的层级摆好。

**打包脚本行为**：

1. `PackLinux.sh` / `PackMsix.ps1` 把该目录整体复制到产物里的 `bundled-models/`；
2. 应用首次启动把 `{App}/bundled-models/{engineId}/{modelId}/{version}/` 复制到模型目录（约 137 MB，一次），之后按普通已安装模型处理；
3. 找不到素材目录时只告警——包仍然能出，但这两个模型会显示「未安装」并可联网安装；
4. 这两个模型不显示「卸载」按钮（删了下次启动还会复制回来）。

校验：断网启动应用，引擎中心里这两个模型应显示「已安装」，点安装也不会联网。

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
- [ ] `ldd /opt/glyphix/Glyphix | grep "not found"` 无输出
- [ ] `rpm -qpR glyphix-*.rpm | grep -E "lttng|mscordac"` 无输出（auto 依赖漏清会导致 `dnf install` 报冲突）

---

## 五、发布

1. 改 `Directory.Build.props` 的 `<Version>` 并提交（三包同版本）。
2. 出全部格式，记录体积与 SHA-256。
3. 上传到发行页，附 `docs/usage.md` 的 Linux 部分与最低系统要求（自包含发布，需 glibc 与 .NET 10 支持矩阵一致；建议 Ubuntu 22.04+ / Fedora 36+ 起，以实测为准）。

> 注意：`appconfig.json` 会随包分发，部署方可在安装目录编辑 `features.hideInstall` 等开关，无需重新打包。
