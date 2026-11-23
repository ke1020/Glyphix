# Glyphix macOS 出包（.app / dmg / zip）

出包只需一条命令：`./build/PackMac.sh`。本文按「装工具 → 出包 → 随包资源 → 签名公证 → 验证」五步走。

> 三平台出包脚本与文档：Windows（[windows-package.md](windows-package.md)）｜Linux（[linux-package.md](linux-package.md)）｜macOS（本文）。随包参数命名一致，素材布局相同。

---

## 一、准备（仅首次）

| 用途 | 工具 | 说明 |
|---|---|---|
| 编译发布 | .NET 10 SDK | `dotnet --version` 应为 10.x |
| 签名 / dmg / zip | Xcode Command Line Tools | `xcode-select --install`；提供 `codesign`、`hdiutil`、`ditto` |
| 公证（正式发布） | Apple Developer 账号 + `notarytool` | 需要 Developer ID Application 证书 |

应用图标已入库（`build/macos/AppIcon.icns`），由 `dotnet run build/IconGen.cs` 从 `.res/logos/logo.靛蓝 · 粉紫.svg` 生成——**在任意平台都能生成**（Windows/Linux 也行），macOS 出包时直接复用，不依赖 SkiaSharp 在本机加载。换 logo 后记得重新生成并提交。

---

## 二、出包

```bash
./build/PackMac.sh                                        # 默认 osx-arm64 / Release / 国内版，出 dmg
./build/PackMac.sh -r osx-x64                             # Intel 版
./build/PackMac.sh -f app -f zip                          # 出 .app 与 zip（Sparkle 更新常用）
./build/PackMac.sh -e intl                                # 国际版（去掉 hf-mirror.com 镜像）
./build/PackMac.sh --sign "Developer ID Application: 你的名字 (TEAMID)"
./build/PackMac.sh --bundle-id cn.example.glyphix         # 换 Bundle ID（发布后不要再改）
```

| 参数 | 说明 |
|---|---|
| `-r, --rid osx-arm64\|osx-x64` | 目标架构，默认 `osx-arm64` |
| `-c, --configuration` | 默认 `Release` |
| `-v, --version` | 覆盖版本号；`CFBundleVersion` 只接受 `1.2` / `1.2.3` |
| `-e, --edition cn\|intl` | 国内版 / 国际版 |
| `-f, --format app\|dmg\|zip` | 可重复；默认 `dmg` |
| `--sign <identity>` | codesign 身份；`-` 表示 ad-hoc 签名 |
| `--bundle-id <id>` | 默认 `cn.koudingke.glyphix` |
| `-b, --bundled-models <dir>` | 随包模型素材目录（默认 `<仓库>/.res/bundled-models`） |
| `-t, --bundled-runtimes <dir>` | 随包运行时素材目录（默认 `<仓库>/.res/bundled-runtimes`） |
| `-M, --models <list>` | 只随包指定模型，逗号分隔：`ppocr-v6-tiny` 或 `ppocr-v6/ppocr-v6-tiny`；不传即全部随包 |
| `-R, --runtimes <list>` | 只随包指定运行时，逗号分隔：`llama.cpp` 或 `llama.cpp/osx-arm64`；不传即全部随包 |
| `--skip-publish` | 复用 `.tmp/macos/Glyphix`，只重新组装 |
| `--keep-symbols` | 保留 pdb 与调试器组件（排障用） |

产物在 `.tmp/out/macos/`：

| 文件 | 说明 |
|---|---|
| `Glyphix_<版本>_<rid>.dmg` | 国内版安装镜像（国际版文件名带 `_intl`） |
| `Glyphix_<版本>_<rid>.zip` | 应用压缩包（Sparkle / 内部分发） |
| `Glyphix.app` | 可直接拖进「应用程序」 |

暂存目录 `.tmp/macos`：`Glyphix`（publish 输出）、`Glyphix.app`（组装/签名结果）、`pkg/dmg`（dmg 暂存，含指向 `/Applications` 的软链接）。

---

## 三、.app 结构

```
Glyphix.app/
└── Contents/
    ├── Info.plist                 # 由 build/macos/Info.plist 替换版本号/Bundle ID 生成
    ├── PkgInfo                    # APPL????
    ├── MacOS/                     # publish 输出（自包含 .NET + 原生库 + bundled-*）
    │   ├── Glyphix
    │   ├── bundled-models/{engineId}/{modelId}/{version}/**
    │   └── bundled-runtimes/{kind}/{rid}/**
    └── Resources/
        └── AppIcon.icns
```

- 可执行文件与所有 .NET/原生依赖都放 `Contents/MacOS`，apphost 会在自己旁边找 dll/dylib。
- 改 `Info.plist` 模板即可调整显示名、最低系统版本（默认 macOS 12.0）、类别等；`CFBundleExecutable` 必须与 `Contents/MacOS/Glyphix` 对应。
- **签名必须在组装完成之后**（脚本顺序已保证）：签名后再改包内任何文件都会让签名失效。

---

## 四、随包资源（模型 / 运行时）

素材不进版本库（`.gitignore` 已忽略），布局与 Linux/Windows 完全一致：

```
<仓库>/.res/bundled-models/{engineId}/{modelId}/{version}/**
<仓库>/.res/bundled-runtimes/{kind}/{rid}/**
```

```bash
./build/PackMac.sh -M ppocr-v6-tiny -R llama.cpp          # 只带小模型 + llama.cpp
./build/PackMac.sh -M 'ppocr-v6-tiny,minicpm-ocr-1b'      # 多个模型
./build/PackMac.sh -R llama.cpp/osx-arm64                 # 显式 rid，必须与 -r 一致
```

- 运行时只打**当前架构**的包（`osx-arm64` / `osx-x64`）；显式指定别的 rid 会直接报错。
- 选择项在素材目录里找不到时只告警，不中断出包。
- 复制与选择的实现放在 `build/lib/bundled.sh`，与 Linux 脚本共用，改动一处两端同步。

**应用侧行为**：`.app` 内资源是只读素材，应用启动后复制到用户目录（写进 `.app` 会破坏签名与公证）：

| 资源 | 落点 |
|---|---|
| 模型 | `~/Library/Application Support/Glyphix/models/{engineId}/{modelId}/{version}/` |
| 运行时 | `~/Library/Application Support/Glyphix/tools/{kind}/{rid}/` |
| 日志 | `~/Library/Logs/Glyphix` |
| 缓存 | `~/Library/Caches/Glyphix` |

用户主动卸载/移除后写标记（`.state/uninstalled-bundled.json`），下次启动不再复制；重新安装或导入离线包会清除标记。

---

## 五、签名与公证

不加 `--sign` 也能出包，但只适合本机自用；分发给他人会提示「无法验证开发者」或「已损坏」。

```bash
# 1) 签名（Developer ID Application 证书需已在钥匙串里）
./build/PackMac.sh --sign "Developer ID Application: Your Name (TEAMID)" -f dmg

# 2) 公证（首次先存凭据：App 专用密码，不是 Apple ID 密码）
xcrun notarytool store-credentials glyphix \
    --apple-id "you@example.com" --team-id "TEAMID" --password "app-specific-password"
xcrun notarytool submit .tmp/out/macos/Glyphix_0.1.0_osx-arm64.dmg \
    --keychain-profile glyphix --wait

# 3) 装订票据（离线也能通过校验）
xcrun stapler staple .tmp/out/macos/Glyphix_0.1.0_osx-arm64.dmg
xcrun stapler staple .tmp/macos/Glyphix.app

# 4) 本机验收
spctl -a -vvv -t exec .tmp/macos/Glyphix.app
codesign --verify --deep --strict --verbose=2 .tmp/macos/Glyphix.app
```

要点：

- 公证的是**分发文件**（dmg / zip），装订后用户离线安装也不会被拦。
- 出 zip 时：先 `stapler staple` 已公证的 `.app`，再重新 `ditto` 打包，否则用户解压后拿到的仍是「未装订」的包（公证记录仍在 Apple，但离线校验会失败）。
- 公证需要对 .app 内所有可执行文件签名；脚本用 `--deep` 覆盖 apphost 与随包运行时，若将来引入更多辅助可执行文件，建议改为逐个签名。
- 未启用 Hardened Runtime 的包无法公证，脚本签名时已带 `--options runtime`。
- ad-hoc（`--sign -`）只解决本机运行，不能公证、不能分发。

---

## 六、验证（发布前）

在干净的用户账号（或虚拟机）里装一次：

```bash
hdiutil attach .tmp/out/macos/Glyphix_0.1.0_osx-arm64.dmg
cp -R /Volumes/Glyphix/Glyphix.app /Applications/
open /Applications/Glyphix.app
```

- [ ] 首次启动无「无法验证开发者」提示（已签名+公证）
- [ ] 图标为 Glyphix logo，Dock / 应用列表显示正常
- [ ] 断网启动，随包模型/运行时显示「已安装」
- [ ] 「引擎中心」能导入模型包并完成一次识别
- [ ] `~/Library/Application Support/Glyphix/models` 与 `.../tools` 有内容
- [ ] 应用目录内没有被写入 models/logs（`ls /Applications/Glyphix.app/Contents/MacOS` 无运行期新增目录）

---

## 七、常见问题

| 现象 | 原因 / 处理 |
|---|---|
| 「Glyphix 已损坏，无法打开」 | 未签名或公证后未装订；或用户机器拦截了未公证的包。按第五节重签+公证 |
| 「无法验证开发者」 | 已签名但未经公证（或公证失败） |
| 双击无反应 | 未签名包的 quarantine；`xattr -dr com.apple.quarantine /Applications/Glyphix.app` 可临时绕过（仅排障） |
| Intel 机器打不开 | 出的是 `osx-arm64` 包；用 `-r osx-x64` 重出，或分发 Universal（当前脚本不合并） |
| 装完仍提示下载模型 | 素材目录或 `-M` 选择项写错；看日志里「已附带 N 个模型」逐条列表 |
| 打包机是 Windows/Linux | 可以 publish 与组装 `.app`/`zip`，但 `codesign`/`hdiutil` 不可用，正式产物请在 macOS 上出 |
