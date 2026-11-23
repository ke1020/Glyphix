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
