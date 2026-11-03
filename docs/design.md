# 文眸 Glyphix 设计文档（跨平台版）

> 依据：《Avalonia 12 + .NET 10 + MVVM 编码规范》（下称“规范”）。
> 本文为全新设计文档，覆盖应用定位、跨平台矩阵、架构、领域模型、服务接口、平台抽象、页面设计、下载安装、批量任务、导出、本地化、配置、测试与原型拆解。
> 占位符取值：`{Project}=Glyphix`，`{App}=Glyphix.Desktop`，`{Root}=Glyphix`。
> 原型状态：HTML 原型已存在（1400 × 860，深色主题，自绘标题栏）。本文附录 A 为其结构拆解；视觉细节以原型为唯一真相源（规范 §9.1）。

---

## 1. 文档信息

| 项 | 内容 |
|---|---|
| 应用中文名 | 文眸 |
| 应用英文名 | Glyphix |
| 应用类型 | Avalonia 12 跨平台桌面 OCR 应用，.NET 10，CommunityToolkit.Mvvm |
| 支持平台 | Windows 10/11（x64、arm64）、macOS 13+（Apple Silicon、Intel）、Linux（x64、arm64，X11 与 Wayland） |
| 核心能力 | 多 OCR 引擎、JSON 清单驱动的模型在线下载安装、代理配置、批量任务与单任务参数覆盖、多语言、结果预览与指定格式导出 |
| 架构基线 | 规范 §2 五条总原则、§3 依赖单向、§6 分层职责、§13 异步线程、§14 错误反馈 |
| UI 基线 | 编译绑定、设计令牌、FluentIcons、自绘标题栏、一页一个 UserControl、统一圆角设计 |
| 跨平台基线 | 平台差异收敛到 `IPlatformService` 及其子接口；VM 与 Core 零平台分支；打包与签名按平台分别交付 |
| 原型基线 | HTML 原型已确认；附录 A 为结构拆解，差异按附录 B 报告 |
| 工程基线 | .NET 10（SDK 10.0.100，`rollForward: latestFeature`）、Avalonia 12.1.4、CommunityToolkit.Mvvm 8.4.2、SkiaSharp 4.154.0、Downloader 5.10.1 |
| 清单基线 | 引擎与模型使用 JSON 清单，下载源、镜像与包地址通过清单配置，便于替换下载源 |
| 视觉基线 | 应用界面使用圆角设计；窗口、卡片、按钮、输入框、浮层、Chips 均走全局圆角令牌 |

---

## 2. 应用定位

**文眸 Glyphix** 是一款面向端侧文档处理的跨平台 OCR 桌面应用。它把“引擎选择、模型安装、批量识别、结果导出”收进一个工作流：引擎与模型可在应用内在线下载安装，下载走用户配置的代理；批量任务支持批次级参数与单任务覆盖；识别结果可预览并按指定格式导出。

设计上遵循四条产品判断：

1. **端侧优先**：引擎以本地推理为主，不依赖云端服务即可完成识别；在线部分只用于 JSON 清单、模型目录与安装包下载。
2. **引擎可插拔**：同一套任务、预览、导出流程适用于不同引擎，引擎差异由能力标志与适配层吸收，不进入 ViewModel。
3. **平台习惯优先**：窗口按钮位置、快捷键修饰键、托盘行为、字体族遵循各平台习惯；品牌一致性体现在配色、排版、圆角语言与图标语义，而不是强行统一所有系统外壳行为。
4. **失败可行动**：下载、安装、识别、导出的失败都必须给用户可操作动作，而不是只显示“失败”。

---

## 3. 目标与非目标

### 3.1 目标

1. **跨平台一致的功能集**：Windows、macOS、Linux 上提供相同的引擎管理、批量任务、预览导出能力；平台差异只体现在外壳与系统集成。
2. **多引擎可插拔**：内置多款端侧 OCR 引擎，用户可在引擎中心查看状态、设为默认、安装/更新/卸载模型。
3. **JSON 清单驱动模型目录**：引擎清单与模型清单均为 JSON，下载源、镜像、相对包路径、SHA-256、RID 列表可在清单中配置，替换下载源不需要改代码。
4. **模型在线安装与更新**：模型目录、下载、SHA-256 校验、staging 解包、活动版本切换形成闭环；代理配置对下载生效。
5. **批量任务可靠执行**：批次级参数 + 单任务覆盖，执行可取消、可观察、失败可重试。
6. **结果可预览、可导出**：结构化结果按页展示，支持 TXT / JSON / CSV / Markdown 导出，导出选项可配置。
7. **多语言可切换且不重启**：所有界面文案走本地化键，语言切换后 VM 缓存文案刷新。
8. **平台原生集成**：系统代理、系统钥匙串、文件关联、单实例、托盘、深浅色主题按平台实现。
9. **统一圆角视觉**：应用界面使用圆角设计，窗口、卡片、按钮、输入框、浮层、Chips 由全局圆角令牌统一控制，平台系统圆角优先。
10. **符合规范可评审**：所有绑定编译、视觉令牌化、依赖注入、失败落地、原型优先。

### 3.2 非目标

- 不定义 OCR 算法精度指标与模型训练。
- 不覆盖 CI/CD 流水线、发布打包细节（规范 §1）；本文只定义交付物形态与平台要求。
- 不在本文决定最终视觉稿；原型到位后按 §9 补充结构拆解与差异报告（已见附录 A）。
- 不支持移动端（Android/iOS）与 WebAssembly；端侧指桌面端。

---

## 4. 支持平台矩阵

| 维度 | Windows | macOS | Linux |
|---|---|---|---|
| 最低版本 | Windows 10 1809+ | macOS 13 Ventura+ | Ubuntu 22.04+ / Fedora 38+ 等主流发行版 |
| 架构 | x64、arm64 | Apple Silicon、Intel x64 | x64、arm64 |
| 显示服务 | Win32 | Cocoa | X11、Wayland |
| 窗口装饰 | 自绘三按钮（右） | 系统 traffic lights（左）+ 自绘标题栏内容 | 自绘三按钮（右）；Wayland 下优先使用系统装饰 |
| 窗口圆角 | Windows 11 系统圆角优先；自绘时 12px | 系统圆角优先 | 自绘 `Border` 12px；最大化归零 |
| 托盘 | 通知区域 | 菜单栏（模板图标） | StatusNotifierItem；不可用时降级 |
| 系统代理 | WinINET / WinHTTP | SystemConfiguration | 环境变量 + GNOME/KDE 设置 |
| 凭证存储 | DPAPI / Credential Manager | Keychain | Secret Service（libsecret） |
| 应用数据 | `%AppData%\Glyphix` | `~/Library/Application Support/Glyphix` | `$XDG_CONFIG_HOME/Glyphix` 等 |
| 字体 | Segoe UI / Microsoft YaHei UI | SF Pro / PingFang SC | Inter / Noto Sans CJK SC |
| 推理后端 | CPU / DirectML（可选） | CPU / CoreML（可选） | CPU / CUDA（可选） |
| 打包 | MSIX + zip | .app + dmg（签名 + 公证） | AppImage + deb；可选 Flatpak |
| 更新 | MSIX App Installer / 自更新 | Sparkle 或自建 | AppImage 自更新 / 包管理器 |
| 快捷键修饰键 | Ctrl | Cmd | Ctrl |
| 路径大小写 | 不敏感 | 默认不敏感（APFS 可配置） | 敏感 |

**平台分级**：

- **Tier 1（必须发布、必须全功能）**：Windows x64、macOS Apple Silicon、Linux x64（X11）。
- **Tier 2（必须发布、功能可降级）**：Windows arm64、macOS Intel、Linux arm64、Linux Wayland。
- **Tier 3（社区支持）**：其他发行版与架构。

Tier 2 的降级项必须在引擎中心与设置页明示，不允许静默缺失。

---

## 5. 总体架构

### 5.1 解决方案结构

```text
Glyphix/
├── src/
│   ├── Glyphix.Desktop/                  # 唯一 UI 程序集，AssemblyName=Glyphix.Desktop
│   │   ├── Assets/
│   │   ├── Controls/
│   │   ├── Converters/
│   │   ├── Localization/                 # Strings.zh-CN.json / Strings.en-US.json / Strings.ja-JP.json
│   │   ├── Services/
│   │   │   ├── Platform/                 # IPlatformService 实现与平台分支
│   │   │   │   ├── Windows/
│   │   │   │   ├── MacOS/
│   │   │   │   ├── Linux/
│   │   │   │   └── Fallback/
│   │   │   ├── Dialog/
│   │   │   ├── Shell/
│   │   │   ├── Settings/
│   │   │   ├── Secrets/
│   │   │   ├── Update/
│   │   │   └── AppIcon.cs
│   │   ├── Styles/
│   │   ├── ViewModels/
│   │   └── Views/
│   │       ├── MainWindow.axaml          # 外壳：标题栏 + 导航 + 内容宿主
│   │       ├── ChromeWindow.cs           # 自绘窗口基类（三件套 / 圆角 / 拖动 / 边缘 resize）
│   │       ├── ResultPreviewWindow.axaml # 结果预览子窗口（继承 ChromeWindow）
│   │       └── Pages/                    # EngineCenter / Batch / ResultPreview / TaskLog / Settings
│   ├── Glyphix.Core/                     # 纯领域：参数合并、导出格式化、版本比较、JSON 清单解析、路径安全
│   ├── Glyphix.Media/                    # OCR 引擎适配、本地运行时/原生库/进程封装
│   ├── Glyphix.Ai/                       # 模型市场、JSON 清单客户端、下载客户端、远端清单获取
│   ├── Glyphix.Platform/                 # 跨平台抽象：IPlatformService 及子接口、RID 探测、路径规范
│   └── Glyphix.Cli/                      # 可选：无 UI 批量入口
├── tests/Glyphix.Tests/                  # 只引用 Core / Media / Ai / Platform 的纯逻辑
├── build/                                # IconGen、打包脚本、签名配置
├── .tmp/                                 # 调试与测试临时产物，不入库
└── .res/logo.svg                         # 品牌唯一真源
```

依赖方向严格单向：

```text
Glyphix.Desktop → Glyphix.Media / Glyphix.Ai → Glyphix.Core
Glyphix.Desktop → Glyphix.Platform → Glyphix.Core
Glyphix.Cli     → Glyphix.Media / Glyphix.Ai → Glyphix.Core
Glyphix.Cli     → Glyphix.Platform → Glyphix.Core
```

- `Media` 与 `Ai` 不互相引用。
- `Core` 不引用 Avalonia、`Process`、`HttpClient`、`Dispatcher`、任何平台 SDK。
- `Platform` 只依赖 BCL 与平台 SDK，不引用 UI 类型；对外只暴露接口与 POCO。
- `Desktop` 是唯一引用 Avalonia 的程序集；平台分支实现放在 `Desktop/Services/Platform`，由 `Glyphix.Platform` 定义接口。
- 底层程序集不引用 UI 类型；跨线程进度用 `IProgress<T>`（规范 §3、§13）。
- 每个非 App 程序集提供 `AddXxx(this IServiceCollection, ...)`，由 `Desktop` 与 `Cli` 各自组装（规范 §3、§11）。
- `Downloader 5.10.1` 只在 `Glyphix.Ai` 的下载实现内部使用，对外暴露 `IDownloadService`；VM 不直接引用 Downloader 类型。
- `SkiaSharp 4.154.0` 用于 `AppIcon`、托盘图标、Logo 高 DPI 渲染与必要的图像预览缩放；不进入 Core 领域逻辑。

### 5.2 逻辑分层

| 层 | 本应用职责 |
|---|---|
| View | 页面布局、样式类、编译绑定、可视化状态；不写业务判断（规范 §6） |
| code-behind | 指针拖拽、窗口边缘 resize、尺寸记忆、焦点、快捷键；仅一行式转调 VM（规范 §8.6、§16.1） |
| ViewModel | 页面状态、命令、校验、调用服务、面向 UI 的派生属性；不引用控件、`Process`、`HttpClient`、`Dispatcher` |
| Service | 下载、安装、代理、对话框、Shell、导出落盘、配置存储、调度 |
| Platform | 系统代理、凭证、文件关联、单实例、托盘、路径、主题、DPI、原生依赖探测 |
| Core | 参数合并规则、导出序列化、版本比较、路径安全校验、JSON 清单解析与校验 |
| Media | OCR 引擎适配、原生库/进程封装、推理调用 |
| Ai | JSON 清单客户端、模型目录客户端、下载 HTTP 客户端、远端清单获取、Downloader 封装 |

### 5.3 工程基线

`global.json`：

```json
{
  "sdk": {
    "version": "10.0.100",
    "rollForward": "latestFeature"
  }
}
```

`Directory.Packages.props` 关键版本：

```xml
<Project>
  <PropertyGroup>
    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
    <TargetFramework>net10.0</TargetFramework>
  </PropertyGroup>
  <ItemGroup>
    <PackageVersion Include="Avalonia" Version="12.1.4" />
    <PackageVersion Include="Avalonia.Desktop" Version="12.1.4" />
    <PackageVersion Include="Avalonia.Themes.Fluent" Version="12.1.4" />
    <PackageVersion Include="CommunityToolkit.Mvvm" Version="8.4.2" />
    <PackageVersion Include="SkiaSharp" Version="4.154.0" />
    <PackageVersion Include="Downloader" Version="5.10.1" />
  </ItemGroup>
</Project>
```

- 所有项目 `TargetFramework=net10.0`，不混用多目标框架。
- SDK 使用 `10.0.100`，`rollForward=latestFeature` 允许在同类 feature band 内前滚。
- Avalonia 12.1.4 为 UI 唯一版本；SkiaSharp 4.154.0 与 Avalonia 渲染栈版本对齐，避免原生库冲突。
- CommunityToolkit.Mvvm 8.4.2 提供 `[ObservableProperty]`、`[RelayCommand]`、`ObservableObject` 等；VM 统一继承 `ViewModelBase`。
- Downloader 5.10.1 封装在 `Glyphix.Ai` 的 `DownloadService` 中，支持断点续传与代理；不得在 VM 出现 Downloader 类型。

### 5.4 组合根

`App.axaml.cs` 是唯一组装点（规范 §11）：

```csharp
var services = new ServiceCollection();

// 平台抽象：按 OperatingSystem 选择实现，缺失时用 Fallback
services.AddGlyphixPlatform();          // IPlatformService / ISecretStore / IProxyResolver / ISingleInstance / IFileAssociation / IThemeService

services.AddSingleton<IUiDispatcher, AvaloniaUiDispatcher>();
services.AddSingleton<IDialogService, FileDialogService>();
services.AddSingleton<IShellService, ShellService>();
services.AddSingleton<ILocalizer, JsonLocalizer>();
services.AddSingleton<ISettingsStore>(sp => new JsonSettingsStore(sp.GetRequiredService<IAppPaths>()));

services.AddGlyphixCore();
services.AddGlyphixMedia();
services.AddGlyphixAi();

services.AddSingleton<IModelInstallService, ModelInstallService>();
services.AddSingleton<IBatchRunner, BatchRunner>();
services.AddSingleton<IExportService, ExportService>();
services.AddSingleton<MainViewModel>();
services.AddSingleton<MainWindow>();
```

- 页面级 VM 用 `Transient`；根 VM、无状态服务、主窗口用 `Singleton`；`HttpClient` 走短生命周期或 `IHttpClientFactory`，并保证代理变更后生效（规范 §11）。
- 平台实现按 RID 编译条件或运行时分支注册；不允许在 VM 里写 `if (OperatingSystem.IsWindows())`。
- 平台服务缺失时使用 `Fallback` 实现并记录一次警告，不允许启动崩溃。
- `ICatalogSourceProvider` 与 `IModelCatalogClient` 在 `AddGlyphixAi()` 注册；JSON 清单源地址来自配置或默认内置地址，可被设置页覆盖。

---

## 6. 平台抽象设计

### 6.1 接口总览

| 接口 | 职责 | Windows | macOS | Linux |
|---|---|---|---|---|
| `IPlatformService` | 平台标识、RID、能力探测 | Win32 | Cocoa | X11/Wayland |
| `IAppPaths` | 配置/数据/缓存/日志/模型/下载目录 | `%AppData%` | `~/Library/...` | XDG |
| `IProxyResolver` | 读取系统代理 | WinINET | SystemConfiguration | 环境变量 + GSettings |
| `ISecretStore` | 凭证存取 | Credential Manager | Keychain | libsecret |
| `ISingleInstance` | 单实例与参数转发 | 命名 Mutex + 管道 | 文件锁 + Unix socket | 文件锁 + Unix socket |
| `IFileAssociation` | 文件关联与打开方式 | 注册表 | Info.plist | .desktop |
| `IThemeService` | 深浅色与系统主题 | 注册表 | NSAppearance | GSettings |
| `ITrayService` | 托盘图标与菜单 | NotifyIcon | NSStatusItem | StatusNotifierItem |
| `INativeDependencyProbe` | 原生库/GPU 可用性 | DirectML | CoreML/Metal | CUDA/CPU |
| `IUpdateService` | 更新检查与安装 | MSIX/自更新 | Sparkle | AppImage/包管理器 |

### 6.2 `IPlatformService`

```csharp
public interface IPlatformService
{
    PlatformKind Kind { get; }              // Windows / MacOS / Linux
    Architecture Architecture { get; }      // X64 / Arm64
    string RuntimeIdentifier { get; }       // win-x64 / osx-arm64 / linux-x64 ...
    PlatformCapabilities Capabilities { get; }
}

[Flags]
public enum PlatformCapabilities
{
    None = 0,
    Tray = 1,
    SystemProxy = 2,
    SecretStore = 4,
    FileAssociation = 8,
    NativeTitleBar = 16,
    Wayland = 32,
    GpuAcceleration = 64
}
```

- ViewModel 只读 `PlatformCapabilities` 决定功能入口是否可见/可用，不判断具体平台。
- 能力不可用时，对应入口显示为禁用并附 `ToolTip.Tip` 说明原因。

### 6.3 `IAppPaths`

```csharp
public interface IAppPaths
{
    string ConfigDirectory { get; }
    string DataDirectory { get; }
    string CacheDirectory { get; }
    string LogDirectory { get; }
    string ModelDirectory { get; }
    string DownloadDirectory { get; }
    string StagingDirectory { get; }
}
```

| 目录 | Windows | macOS | Linux |
|---|---|---|---|
| Config | `%AppData%\Glyphix` | `~/Library/Application Support/Glyphix` | `$XDG_CONFIG_HOME/Glyphix`（默认 `~/.config/Glyphix`） |
| Data | `%LocalAppData%\Glyphix` | `~/Library/Application Support/Glyphix` | `$XDG_DATA_HOME/Glyphix` |
| Cache | `%LocalAppData%\Glyphix\Cache` | `~/Library/Caches/Glyphix` | `$XDG_CACHE_HOME/Glyphix` |
| Log | `%AppData%\Glyphix\logs` | `~/Library/Logs/Glyphix` | `$XDG_STATE_HOME/Glyphix/logs` |
| Model | `{Data}\models` | `{Data}/models` | `{Data}/models` |
| Download | `{Data}\downloads` | `{Data}/downloads` | `{Data}/downloads` |
| Staging | `{Data}\models\.staging` | `{Data}/models/.staging` | `{Data}/models/.staging` |

- 路径必须在启动时创建，失败时降级到用户主目录并记录警告。
- Linux 路径大小写敏感：所有内部路径比较使用 `StringComparison.Ordinal`；模型 ID 只允许小写字母、数字、连字符（清单校验）。
- 路径中不允许出现用户可编辑的显示名，避免非法字符问题。

### 6.4 `IProxyResolver`

```csharp
public interface IProxyResolver
{
    Task<ProxyResolution> ResolveAsync(ProxyMode mode, ProxySettings manual, CancellationToken token);
}

public sealed record ProxyResolution(
    bool Enabled,
    Uri? HttpProxy,
    Uri? HttpsProxy,
    IReadOnlyList<string> BypassList,
    string SourceDescription);
```

- `System` 模式下，各平台读取系统代理；读取失败回退为直连并记录警告。
- `Manual` 模式下使用配置的主机/端口/绕过列表。
- 认证凭证不进入 `ProxyResolution`；由 `ISecretStore` 在构造请求时取出。
- 下载客户端在每次新建时调用 `ResolveAsync`，保证代理变更即时生效。

### 6.5 `ISecretStore`

```csharp
public interface ISecretStore
{
    Task<SecretResult> SaveAsync(string key, string secret, CancellationToken token);
    Task<SecretReadResult> ReadAsync(string key, CancellationToken token);
    Task DeleteAsync(string key, CancellationToken token);
    bool IsAvailable { get; }
}
```

| 平台 | 实现 | 不可用时 |
|---|---|---|
| Windows | Credential Manager（`CredWrite`/`CredRead`），DPAPI 加密后备 | 内存会话级存储 + 提示“凭证不会持久化” |
| macOS | Keychain（`SecItemAdd`/`SecItemCopyMatching`） | 同上 |
| Linux | Secret Service（libsecret），检测 `DBUS_SESSION_BUS_ADDRESS` | 同上 |

- `IsAvailable=false` 时，代理认证开关仍然可用，但保存时提示“凭证仅本次会话有效”。
- 凭证不写入配置文件、不写入日志、不进入 `DownloadRequest`（规范 §3、§11）。

### 6.6 `ISingleInstance`

```csharp
public interface ISingleInstance
{
    bool TryAcquire(out IInstanceChannel? channel);
    Task ForwardAsync(IReadOnlyList<string> args, CancellationToken token);
}

public interface IInstanceChannel
{
    event EventHandler<InstanceMessage>? MessageReceived;
    Task SendAsync(InstanceMessage message, CancellationToken token);
}
```

- Windows：命名 Mutex + 命名管道。
- macOS/Linux：`{ConfigDirectory}/.instance.lock` 文件锁 + Unix domain socket（`{CacheDirectory}/ipc.sock`）。
- 第二实例把文件路径参数转发给第一实例，第一实例追加到批量队列并激活窗口。
- 锁文件在异常退出后可能残留，启动时尝试连接；连接失败视为无主实例并接管。

### 6.7 `IFileAssociation`

- Windows：安装时写注册表 `HKCU\Software\Classes\Glyphix.Document`，支持 `.pdf`、`.png`、`.jpg`、`.tiff`。
- macOS：`Info.plist` 声明 `CFBundleDocumentTypes`；打包时写入 `.app`。
- Linux：`.desktop` 声明 `MimeType`；AppImage 提供可选安装脚本，deb 由包管理器注册。
- 文件关联失败不阻塞启动；设置页显示“文件关联：已注册 / 未注册 / 不支持”。

### 6.8 `IThemeService`

- 读取系统深浅色偏好：Windows 注册表 `AppsUseLightTheme`；macOS `NSAppearance`；Linux `gsettings get org.gnome.desktop.interface color-scheme`。
- 应用提供 `System / Light / Dark` 三选项，默认 `System`。
- 原型为深色主题；浅色主题需要独立的令牌集（附录 E 列出差异键）。
- 切换主题通过替换资源字典实现，不逐控件改属性（规范 §8.2）。

### 6.9 `ITrayService`

- Windows：通知区域图标 + 右键菜单。
- macOS：菜单栏模板图标（单色，自动适配深浅色），菜单项包含“显示主窗口 / 退出”。
- Linux：StatusNotifierItem；不可用时隐藏托盘入口，关闭主窗口即退出（`ShutdownMode.OnMainWindowClose`）。
- 托盘图标必须来自 `.res/logo.svg` 经 SkiaSharp 渲染（规范 §8.5.2），macOS 使用模板模式。

### 6.10 `INativeDependencyProbe`

```csharp
public interface INativeDependencyProbe
{
    Task<NativeCapabilities> ProbeAsync(CancellationToken token);
}

public sealed record NativeCapabilities(
    bool CpuOk,
    bool GpuAvailable,
    string GpuBackend,          // DirectML / CoreML / CUDA / None
    IReadOnlyList<string> MissingLibraries);
```

- 引擎中心在启动后探测一次，结果缓存；GPU 不可用时引擎仍以 CPU 运行，并在引擎详情中标注“CPU 模式”。
- 缺失原生库时，对应引擎显示“不可用”并给出安装提示（Linux 常见为 `libssl`、`libgomp`）。

### 6.11 `IUpdateService`

| 平台 | 方案 | 说明 |
|---|---|---|
| Windows | MSIX App Installer 或自更新 zip | 自更新需代码签名；失败回退手动下载 |
| macOS | Sparkle 2 / 自建 appcast | 必须签名 + 公证；更新失败给下载页链接 |
| Linux | AppImage 自更新 / 包管理器 | deb 由用户通过包管理器更新；应用内只提示新版本 |

- 更新检查必须可关闭（设置页开关），默认开启。
- 更新下载走同一代理设置。
- 更新失败不阻塞使用，提示“前往下载页”或“使用包管理器更新”。

---

## 7. 引擎与模型矩阵

应用首批支持的引擎与推荐端侧 OCR 模型如下。引擎清单以能力标志表达差异，ViewModel 只消费语义枚举。引擎与模型元数据均由 JSON 清单驱动。

### 7.1 引擎清单

| 引擎 | 版本 | 参数量/体量 | 定位 | 能力标志 | Windows | macOS | Linux |
|---|---|---|---|---|---|---|---|
| **PP-OCRv5 Mobile** | 5.0.2 | 0.07B | 极致轻量、规整印刷体、实时取词 | `PrintedText, MultiLanguage` | x64/arm64 | AS/Intel | x64/arm64 |
| **MiniCPM-OCR 1.0** | 1.0.0 | 0.75B | 复杂版面、弯曲/翻拍、表格/公式；GGUF + llama.cpp | `PrintedText, Table, Formula, KeyValue, MultiLanguage` | x64/arm64 | AS/Intel | x64/arm64 |
| **Xiaomi-OCR-0** | 0.8.0 | 0.8B | 轻量全能：版面、KIE、VQA | `PrintedText, Table, KeyValue, MultiLanguage` | x64/arm64 | AS/Intel | x64/arm64 |
| **GLM-OCR** | 0.9.0 | 0.9B | 公式、印章、代码文档 | `PrintedText, Formula, Table, MultiLanguage` | x64/arm64 | AS/Intel | x64/arm64 |
| **LFM2.5-VL-450M** | 0.4.5 | 0.45B | 超低延迟多模态、视频逐帧 OCR | `PrintedText, MultiLanguage` | x64/arm64 | AS/Intel | x64/arm64 |
| **Qwen3-VL-2B** | 3.0.0 | 2B | 多语言 OCR、GUI 元素、通用视觉理解 | `PrintedText, MultiLanguage, KeyValue` | x64/arm64 | AS/Intel | x64/arm64 |
| **PaddleOCR-VL 1.6** | 1.6.0 | 0.9B | 端到端文档解析：表格/公式/图表/印章 | `PrintedText, Table, Formula, KeyValue, MultiLanguage` | x64/arm64 | AS/Intel | x64/arm64 |

> 说明：`PP-OCRv5 Mobile` 随应用内置基础模型，保证首次启动即可用；其余引擎默认按需下载。所有引擎的模型包均提供 ONNX 或 GGUF 格式，按 RID 分发对应运行时。
> `adapter` 字段决定推理实现：`ppocr-onnx` 走进程内 ONNX Runtime；`paddleocr-vl-llamacpp` 由 `Glyphix.Media` 拉起本机 `llama-server` 子进程（`--mmproj` 加载视觉投影，OpenAI 兼容接口），运行时缺失时报 `Engine.Error.LlamaServerMissing`。运行组件是**共享运行时**：清单 `runtimes.json` 中按 `id` 定义一份（支持 zip / tar.gz 的 RID 包），引擎用 `runtimeId` 引用。引擎中心把运行组件单列为「共享运行时」区块，与模型分开安装/升级/卸载；引擎卡片只显示引用标签。多个引擎共用同一份安装，落盘 `{Data}/tools/{kind}/{rid}/`（如 `tools/llama.cpp/win-x64/`），一次安装对全部引用方生效；也可手工放置或用模型目录的 `paddleocr-vl.meta.json` 指定路径。

### 7.2 JSON 清单设计

引擎与模型使用 JSON 清单，目录结构与下载源解耦：

```text
catalog/
├── catalog.json                    # 根索引：下载源、镜像、清单文件名
├── engines.json                    # 全部引擎清单（单文件，内含 engines 数组）
├── models.json                     # 全部模型清单（单文件，内含 models 数组）
├── runtimes.json                   # 共享运行时清单（llama.cpp 等，按 runtimeId 被多个引擎引用）
└── schema.json                     # 四份清单共用的 JSON Schema（$defs 内分派）
```

引擎、模型与共享运行时各只有一个清单文件，新增引擎/模型/运行时只改对应文件的数组，不再新增文件。

`catalog.json` 示例：

```json
{
  "schemaVersion": 1,
  "generatedAt": "2026-11-02T00:00:00Z",
  "downloadBaseUrl": "https://models.example.com/glyphix/",
  "mirrors": [
    "https://mirror1.example.com/glyphix/",
    "https://mirror2.example.com/glyphix/"
  ],
  "mirrorRules": [
    { "from": "https://huggingface.co/", "to": "https://hf-mirror.com/" }
  ],
  "engines": "engines.json",
  "models": "models.json"
}
```

`engines.json` 示例（节选：`engines` 数组内含全部引擎）：

```json
{
  "schemaVersion": 1,
  "engines": [
    {
      "schemaVersion": 1,
      "id": "ppocr-v5-mobile",
      "displayNameKey": "Engine.PpOcrV5Mobile.Name",
      "version": "5.0.2",
      "runtimeKind": "NativeCpu",
      "capabilities": ["PrintedText", "MultiLanguage"],
      "supportedRids": ["win-x64", "win-arm64", "osx-arm64", "osx-x64", "linux-x64", "linux-arm64"],
      "models": [
        "ppocr-v5-mobile-cn",
        "ppocr-v5-mobile-multi",
        "ppocr-v5-table",
        "ppocr-v5-handwriting"
      ],
      "defaults": {
        "language": "auto",
        "preserveLayout": true
      }
    }
  ]
}
```

需要本地可执行运行时的引擎只声明 `runtimeId`，不再各自内嵌一份运行时包（`paddleocr-vl-16` 与 `minicpm-ocr` 共用 `llama-cpp`）：

```json
{
  "schemaVersion": 1,
  "id": "paddleocr-vl-16",
  "adapter": "paddleocr-vl-llamacpp",
  "runtimeId": "llama-cpp"
}
```

`runtimes.json` 示例（`runtimes` 数组内含全部共享运行时，按 RID 分发）：

```json
{
  "schemaVersion": 1,
  "runtimes": [
    {
      "id": "llama-cpp",
      "kind": "llama.cpp",
      "version": "b11960",
      "packages": [
        {
          "rid": "win-x64",
          "url": "https://github.com/ggml-org/llama.cpp/releases/download/b11960/llama-b11960-bin-win-cpu-x64.zip",
          "size": 24407745,
          "sha256": "73f9...",
          "format": "zip"
        }
      ]
    }
  ]
}
```

`models.json` 示例（节选：`models` 数组内含全部模型）：

```json
{
  "schemaVersion": 1,
  "models": [
    {
      "schemaVersion": 1,
      "modelId": "ppocr-v5-mobile-cn",
      "engineId": "ppocr-v5-mobile",
      "version": "5.0.2",
      "languages": ["zh-CN", "en-US"],
      "requirements": {
        "minimumRamBytes": 536870912,
        "requiresAvx2": false,
        "minimumGpuVram": null,
        "minimumMacOSVersion": "13.0"
      },
      "packages": [
        {
          "rid": "win-x64",
          "url": "packages/ppocr-v5-mobile-cn/5.0.2/win-x64.zip",
          "size": 13002342,
          "sha256": "9f2c...",
          "format": "zip",
          "runtime": "onnx"
        },
        {
          "rid": "osx-arm64",
          "url": "packages/ppocr-v5-mobile-cn/5.0.2/osx-arm64.zip",
          "size": 12888120,
          "sha256": "a71d...",
          "format": "zip",
          "runtime": "onnx"
        }
      ]
    }
  ]
}
```

规则：

- 包地址优先使用相对 `url`，相对路径基于 `downloadBaseUrl` 解析；也允许绝对 URL。
- `mirrors` 按顺序回退；主源失败时切换镜像，并记录 `SourceDescription`。
- `mirrorRules` 提供全局前缀改写（如 `https://huggingface.co/` → `https://hf-mirror.com/`），使清单中的绝对地址也走镜像；`mirrors` 继续作用于 `downloadBaseUrl` 同源地址。备用地址顺序：清单文件级 `mirrors` → `mirrorRules` 改写地址 → `mirrors` 同源改写地址，逐级去重。
- 模型可用 `files` 取代 `packages`：按文件逐个下载（如 `det.onnx`、`rec.onnx`、`keys.txt`），`path` 为安装目录内的相对路径（禁止绝对路径与 `..`）；`transform: paddle-charset` 表示下载内容是 Paddle 的 `inference.yml`，安装时提取 `PostProcess.character_dict` 并生成字典文件；文件级 `mirrors` 为该文件的备用地址；文件级 `sha256` 可省略，省略时安装后把实际哈希写入 `install.json`。
- 按文件安装时，下载落在 `{DownloadDirectory}/{modelId}-{version}/` 并保留 `.part`，再次安装可断点续传。
- 设置页允许覆盖“清单源地址”：远程 URL 或本地文件路径；覆盖值写入 `AppSettings.CatalogSource`。
- 清单缓存写 `{CacheDirectory}/catalog/`，包含 ETag/Last-Modified 与过期时间；离线时使用缓存并提示“使用缓存清单”。
- 清单必须通过 JSON Schema 校验；模型 ID 只允许小写字母、数字、连字符。
- 下载源变更不需要发版：改 `catalog.json` 或模型清单中的 `downloadBaseUrl` / `mirrors` / `url` 即可。
- 清单签名作为可选增强；无签名时至少校验每个包的 SHA-256。

### 7.3 模型包清单（以 PP-OCRv5 Mobile 为例）

| 模型 ID | 语言 | 大小 | 默认状态 | 说明 |
|---|---|---|---|---|
| `ppocr-v5-mobile-cn` | 中 / 英 | 12.4 MB | 随包安装 | 基础中文识别 |
| `ppocr-v5-mobile-multi` | 40+ 语言 | 28.6 MB | 可下载 | 多语言识别 |
| `ppocr-v5-table` | 中 / 英 | 41.2 MB | 可下载 | 表格结构识别 |
| `ppocr-v5-handwriting` | 中 | 36.8 MB | 可下载 | 手写体识别 |

其他引擎的模型包结构相同：每个模型包包含版本号、大小、SHA-256、下载地址、支持语言、运行要求、支持 RID 列表。

### 7.4 引擎选择建议（写入帮助文案）

| 场景 | 推荐引擎 |
|---|---|
| 手机/低配端侧实时取词 | PP-OCRv5 Mobile |
| 复杂文档、表格、公式、翻拍 | MiniCPM-OCR 1.0 |
| 字段抽取与文档问答 | Xiaomi-OCR-0 |
| 公式、印章、代码文档 | GLM-OCR |
| 视频逐帧、纯 CPU 低延迟 | LFM2.5-VL-450M |
| 多语言、GUI 元素 | Qwen3-VL-2B |
| 端到端文档解析（表格/公式/印章） | PaddleOCR-VL 1.6 |

### 7.5 平台可用性与降级

- 引擎在某个 RID 上缺少运行时包时，引擎中心显示“当前平台不可用”，并给出“查看支持平台”链接。
- macOS 上 GPU 加速优先 CoreML/Metal；不可用时自动回退 CPU，并在引擎详情标注。
- Linux 上 CUDA 需要用户自行安装驱动；应用只探测，不自动安装。
- Windows arm64 上部分引擎可能只有 CPU 版本，需在清单中标注 `runtimeKinds` 或包级 `runtime`。

---

## 8. 功能与模块映射

| 功能 | 主要页面/服务 | 关键约束 |
|---|---|---|
| 引擎与模型在线下载安装 | `EngineCenterPage`、`IModelCatalogClient`、`IDownloadService`、`IModelInstallService` | JSON 清单驱动；下载临时文件写 `{app-data}`，不写 `.tmp/`；安装原子化；校验哈希 |
| 多引擎支持 | `IEngineRegistry`、`IOcrEngine`、`EngineDescriptor` | VM 只依赖接口与语义枚举；不引用具体引擎 SDK 类型 |
| JSON 清单与下载源 | `ICatalogSourceProvider`、`IModelCatalogClient`、`CatalogDocument` | 清单可缓存、可覆盖源、镜像回退；替换下载源不改代码 |
| 批量任务 + 单任务参数覆盖 | `BatchPage`、`BatchRunner`、`ParameterMergeService`（Core） | 合并顺序固定；取消后清理中间态；集合只在 UI 线程更新 |
| 多语言 | `ILocalizer`、`Strings.*.json` | 键集一致；语言切换整本字典替换，VM 缓存文案刷新 |
| 代理配置 | `SettingsPage`、`IProxyResolver`、`ISecretStore` | 凭证不进配置/选项对象；代理变更对新下载生效 |
| 结果预览与指定格式导出 | `ResultPreviewPage`、`IExportService`、`ExportFormatter`（Core） | 预览只读；导出走保存对话框；导出失败给动作 |
| 配置持久化 | `ISettingsStore`、`IAppPaths` | `{app-data}`、变更即存、损坏回落默认 |
| 单实例与文件关联 | `ISingleInstance`、`IFileAssociation` | 第二实例转发路径；文件关联失败不阻塞启动 |
| 托盘与关闭行为 | `ITrayService`、`MainWindow` | 能力不可用时降级为关闭即退出 |
| 主题与圆角 | `IThemeService`、全局资源字典 | 跟随系统；浅色令牌独立维护；圆角令牌统一 |
| 更新 | `IUpdateService` | 可关闭；下载走代理；失败给下载页 |
| 错误反馈 | Toast/横幅、任务日志、调试日志 | 三类通道按用户是否需行动选择（规范 §14） |

---

## 9. 领域模型设计

### 9.1 引擎与模型

```csharp
public sealed record EngineDescriptor(
    string Id,
    string DisplayNameKey,
    string Version,
    EngineCapability Capabilities,
    IReadOnlyList<ModelDescriptor> Models,
    EngineRuntimeKind RuntimeKind,
    IReadOnlyList<string> SupportedRids);

[Flags]
public enum EngineCapability
{
    None = 0,
    PrintedText = 1,
    Handwriting = 2,
    Table = 4,
    Formula = 8,
    KeyValue = 16,
    MultiLanguage = 32
}

public enum EngineRuntimeKind
{
    NativeCpu,
    QuantizedLlm,
    OptionalLarge
}

public sealed record ModelDescriptor(
    string ModelId,
    string EngineId,
    string Version,
    long PackageSize,
    string Sha256,
    string DownloadUrl,
    IReadOnlyList<string> Languages,
    ModelRequirements Requirements,
    IReadOnlyList<string> SupportedRids);

public sealed record ModelRequirements(
    long MinimumRamBytes,
    bool RequiresAvx2,
    string? MinimumGpuVram,
    string? MinimumMacOSVersion);

public enum ModelInstallState
{
    NotInstalled,
    Downloading,
    Verifying,
    Installing,
    Installed,
    UpdateAvailable,
    Uninstalling,
    Failed,
    Unsupported
}
```

JSON 清单 DTO 与领域模型分离，解析在 `Glyphix.Core`，下载与远端获取在 `Glyphix.Ai`：

```csharp
public sealed record CatalogDocument(
    int SchemaVersion,
    DateTimeOffset GeneratedAt,
    string DownloadBaseUrl,
    IReadOnlyList<string> Mirrors,
    string EnginesManifest,
    string ModelsManifest);

public sealed record EngineManifest(
    int SchemaVersion,
    string Id,
    string DisplayNameKey,
    string Version,
    EngineRuntimeKind RuntimeKind,
    IReadOnlyList<EngineCapability> Capabilities,
    IReadOnlyList<string> SupportedRids,
    IReadOnlyList<string> Models,
    EngineDefaults Defaults);

public sealed record ModelManifest(
    int SchemaVersion,
    string ModelId,
    string EngineId,
    string Version,
    IReadOnlyList<string> Languages,
    ModelRequirements Requirements,
    IReadOnlyList<PackageArtifact> Packages);

public sealed record PackageArtifact(
    string Rid,
    string Url,
    long Size,
    string Sha256,
    string Format,
    string Runtime);
```

- 引擎差异由 `EngineCapability`、`EngineRuntimeKind` 与 `SupportedRids` 表达，不进入 ViewModel。
- `Unsupported` 状态用于当前平台无运行时包的情况。
- ViewModel 只暴露语义枚举，图标映射由转换器完成（规范 §8.5.1 数据驱动图标原则）。
- JSON 清单校验失败时，引擎中心显示“清单不可用”，提供“重试 / 切换清单源 / 打开日志”动作。

### 9.2 批量任务

```csharp
public sealed record OcrTaskInput(
    string SourcePath,
    string? Language,
    string? EngineId,
    OcrParameterOverride? Override);

public sealed record OcrParameterOverride(
    string? Language = null,
    string? EngineId = null,
    bool? PreserveLayout = null,
    string? PageRange = null,
    string? OutputFormatHint = null);

public sealed record BatchOptions(
    string DefaultEngineId,
    string DefaultLanguage,
    bool PreserveLayout,
    int MaxConcurrency,
    IReadOnlyDictionary<string, string> EngineOptions);

public sealed record EffectiveOcrParameters(
    string EngineId,
    string Language,
    bool PreserveLayout,
    string? PageRange,
    IReadOnlyDictionary<string, string> EngineOptions);
```

**参数合并优先级固定为**：

```text
应用默认 < 引擎默认 < 批次参数 < 单任务覆盖
```

合并逻辑必须下沉 `Glyphix.Core`，由 `ParameterMergeService` 实现并可单测。单任务覆盖字段使用可空类型表达“未覆盖”，不得用空字符串冒充未设置。

### 9.3 识别结果

```csharp
public sealed record OcrResult(
    string TaskId,
    string EngineId,
    string EngineVersion,
    string Language,
    IReadOnlyList<OcrPage> Pages,
    TimeSpan Duration,
    double? AverageConfidence,
    IReadOnlyList<OcrWarning> Warnings);

public sealed record OcrPage(
    int PageNumber,
    int Width,
    int Height,
    IReadOnlyList<OcrBlock> Blocks);

public sealed record OcrBlock(
    string Text,
    double X, double Y, double Width, double Height,
    double? Confidence,
    OcrBlockKind Kind);

public sealed record OcrWarning(
    OcrWarningLevel Level,
    string Code,
    string MessageKey,
    int? PageNumber);
```

结果模型为 POCO，不依赖 UI 与基础设施。

---

## 10. 服务接口设计

### 10.1 引擎注册与推理

```csharp
public interface IEngineRegistry
{
    IReadOnlyList<EngineDescriptor> GetEngines();
    EngineDescriptor? Find(string engineId);
    IOcrEngine? Resolve(string engineId);
}

public interface IOcrEngine
{
    EngineDescriptor Descriptor { get; }
    Task<OcrResult> RecognizeAsync(
        OcrTaskInput input,
        EffectiveOcrParameters parameters,
        IProgress<OcrProgress>? progress,
        CancellationToken token);
}
```

- `IOcrEngine` 实现放 `Glyphix.Media`；若引擎通过本地进程调用，进程封装也在 `Media`，不得让 VM 出现 `Process`。
- 引擎不可用、模型未安装、当前平台不支持、许可证缺失时返回可组合失败结果或抛出领域异常，由服务层转译，VM 不直接展示 `ex.Message`（规范 §14）。

### 10.2 模型目录与下载

```csharp
public interface ICatalogSourceProvider
{
    Task<CatalogSource> ResolveAsync(CancellationToken token);
}

public sealed record CatalogSource(Uri? RemoteUri, string? LocalPath, string Description);

public interface IModelCatalogClient
{
    Task<IReadOnlyList<EngineDescriptor>> FetchCatalogAsync(
        CatalogQuery query, CancellationToken token);
}

public interface IDownloadService
{
    Task<DownloadResult> DownloadAsync(
        DownloadRequest request,
        IProgress<DownloadProgress>? progress,
        CancellationToken token);
}

public sealed record DownloadRequest(
    Uri Url,
    string DestinationPath,
    string? ExpectedSha256,
    bool AllowResume,
    string? ExpectedRid);
```

- `Ai` 负责 JSON 清单获取、Schema 校验、镜像回退与 HTTP 下载；`IDownloadService` 内部封装 Downloader 5.10.1。
- `IDownloadService` 使用短生命周期客户端或工厂，确保代理/证书变更可生效（规范 §11）。
- 下载临时文件与断点信息写 `{app-data}/downloads/`，**不写 `.tmp/`**；`.tmp/` 只用于调试测试临时产物（规范 §3.1）。
- 代理凭证不进 `DownloadRequest` 或选项对象；认证头由 `ISecretStore` 取出后在服务层构造（规范 §3、§11）。
- `ExpectedRid` 用于拒绝下载与当前平台不匹配的包。
- 下载源由 `CatalogSource` 决定：默认远程清单；设置页可改为本地清单或镜像 URL；清单中的 `downloadBaseUrl` 与 `mirrors` 决定包地址。

### 10.3 安装服务

```csharp
public interface IModelInstallService
{
    Task<ModelInstallState> GetStateAsync(string modelId, CancellationToken token);
    Task InstallAsync(string modelId, IProgress<ModelInstallProgress>? progress, CancellationToken token);
    Task UpdateAsync(string modelId, IProgress<ModelInstallProgress>? progress, CancellationToken token);
    Task UninstallAsync(string modelId, CancellationToken token);
}
```

安装流程必须原子化：

```text
{app-data}/models/.staging/{modelId}/{version}/
  → 下载完成 → 校验 SHA-256 → 解包 → 校验 JSON 清单 → 校验 RID
  → 重命名为 {app-data}/models/{engineId}/{modelId}/{version}/
  → 写 active.json 切换活动版本
```

失败时清理 staging，不破坏已安装版本；更新采用并行版本目录，成功后切换 `active.json`。卸载先标记不可用，再异步清理，不阻塞 UI。Linux 上需要处理符号链接替换的原子性，使用 `rename` 而非 `copy`。

### 10.4 批量执行

```csharp
public interface IBatchRunner
{
    Task RunAsync(
        BatchRequest request,
        IProgress<BatchProgress>? progress,
        CancellationToken token);
}
```

- 批次内单项失败不终止整批，结果记录 `Failed` 与可重试标记。
- 取消时停止调度、取消当前项、清理临时输出；已完成项保留结果（规范 §13）。
- `ObservableCollection` 的填充在 UI 线程，后台只产生数据（规范 §13）。

### 10.5 导出

```csharp
public interface IExportService
{
    Task<ExportResult> ExportAsync(
        OcrResult result,
        ExportRequest request,
        CancellationToken token);
}

public sealed record ExportRequest(
    string Format,
    string DestinationPath,
    ExportOptions Options);

public sealed record ExportOptions(
    bool IncludeCoordinates,
    bool IncludeConfidence,
    bool MergePages);
```

- 格式序列化在 `Core` 的 `ExportFormatter` 中实现，支持 `txt` / `json` / `csv` / `markdown`；PDF 作为可选格式独立评估依赖。
- 保存路径由 `IDialogService` 获取；VM 不得直接使用 `StorageProvider`（规范 §11）。
- 导出失败必须给用户动作：重试、打开目录、查看日志（规范 §14）。
- 文件名清理规则放 `Core`，按平台处理非法字符（Windows 禁止 `<>:"/\|?*`，macOS/Linux 禁止 `/` 与 `\0`）。

---

## 11. 跨平台窗口与外壳

### 11.1 标题栏策略与窗口圆角

原型为自绘标题栏（40px，左品牌、右三按钮），窗口圆角 12px。跨平台落地按平台习惯调整：

| 平台 | 标题栏方案 | 窗口圆角 |
|---|---|---|
| Windows | 自绘三按钮（右） | Windows 11 系统圆角优先；自绘 `Border` 12px；最大化归零 |
| macOS | 系统 traffic lights（左）+ 自绘标题栏内容 | 系统圆角优先；不额外裁剪内容 |
| Linux X11 | 自绘三按钮（右） | 自绘 `Border` 12px；最大化归零 |
| Linux Wayland | 优先系统装饰 | 系统装饰圆角；回退自绘时 12px |

- Windows/Linux 必须保留 `WindowDecorations="None"` 三件套并自补边缘 resize（规范 §16.1）。
- 三件套、圆角/描边、标题栏拖动/双击最大化、边缘 resize 统一由 `Views/ChromeWindow` 基类提供；主窗口与所有子窗口 **必须**继承它，新增窗口由架构测试 `AllWindowsDeriveFromChromeWindow` 强制校验。
- macOS 不自绘红绿灯，避免与系统快捷键/辅助功能冲突；但标题栏背景、品牌区、引擎徽章、窗口控制区以外的内容仍自绘。
- 标题栏图标在 macOS 上不显示最小化/最大化/关闭按钮，避免重复。
- 应用界面统一使用圆角设计：窗口 12px、卡片 12px、按钮 8px、输入框 8px、浮层 16px、Chips 999px；全部走全局令牌，不在控件写魔法值。
- 最大化时窗口圆角归零，内部卡片圆角保留；高 DPI 下圆角按逻辑像素渲染。

### 11.2 快捷键

- 使用 Avalonia `PlatformHotkeyConfiguration` 获取平台默认修饰键。
- 应用级快捷键：打开文件（Ctrl/Cmd+O）、开始识别（Ctrl/Cmd+Enter）、取消（Esc）、导出（Ctrl/Cmd+E）、设置（Ctrl/Cmd+,）。
- 菜单文本按平台显示 `Ctrl` 或 `⌘`，由 `ILocalizer` 的格式化键提供，不硬编码。
- 会被输入框吞掉的键改用隧道 `KeyDown` + 焦点守卫（规范 §16）。

### 11.3 托盘与关闭行为

| 平台 | 默认关闭行为 | 托盘不可用时 |
|---|---|---|
| Windows | 关闭主窗口收进托盘（`ShutdownMode.OnExplicitShutdown`） | 关闭即退出 |
| macOS | 关闭主窗口隐藏窗口，应用保持运行（Dock 图标可恢复） | 不适用（Dock 始终可用） |
| Linux | 有托盘则收进托盘；无托盘则关闭即退出 | `OnMainWindowClose` |

- 托盘菜单至少包含“显示主窗口 / 打开模型目录 / 退出”。
- 退出必须释放子进程、托盘图标、DI 容器、单实例锁（规范 §16）。
- macOS 的“退出”使用 `Cmd+Q`，不拦截系统行为。

### 11.4 主题与字体

- 主题默认 `System`，跟随系统深浅色；原型为深色主题，浅色令牌单独维护（附录 E）。
- 字体族按平台设置资源键，并带 fallback 列表：

```text
FontFamilyUi:
  Windows: "Segoe UI, Microsoft YaHei UI, sans-serif"
  macOS:   "SF Pro Text, PingFang SC, sans-serif"
  Linux:   "Inter, Noto Sans CJK SC, sans-serif"

FontFamilyMono:
  Windows: "Cascadia Mono, Consolas, monospace"
  macOS:   "SF Mono, Menlo, monospace"
  Linux:   "JetBrains Mono, DejaVu Sans Mono, monospace"
```

- 字体族不写死在控件上，通过 `FontFamilyUi` / `FontFamilyMono` 资源键引用（规范 §8.2）。
- 高 DPI：自绘标题栏、图标、SVG 渲染按 `RenderScaling` 调整；Logo 渲染尺寸 = 显示尺寸 × 缩放 × 2，缓存键包含缩放因子（规范 §8.5.2）。
- 中文回退：Linux 未安装 Noto CJK 时，检测并提示安装；不允许出现方框字。

### 11.5 系统集成

- 文件打开：双击关联文件启动应用并把路径加入批量队列；第二实例通过 `ISingleInstance` 转发。
- 拖放：主窗口与批量页支持拖入文件；路径去重后追加。
- 剪贴板：结果预览支持复制文本；macOS 遵循 `Cmd+C`。
- 通知：下载完成/失败可使用系统通知；不可用时回退应用内 Toast。

---

## 12. 页面与 ViewModel 设计

### 12.1 外壳 `MainWindow`

- 一页一个 UserControl，主窗口只保留外壳：标题栏、侧栏导航、内容宿主、浮层容器（规范 §7.5）。
- 标题栏按 §11.1 的平台策略实现；Windows/Linux 自绘三按钮，macOS 使用系统红绿灯。
- 标题栏 Logo 使用 `{x:Static svc:AppIcon.Logo}`，窗口/托盘/exe 同源 `.res/logo.svg`（规范 §8.5.2）。
- 页面根元素显式 `Background="{StaticResource BgApp}"`（规范 §7.5）。
- 外壳使用圆角设计：窗口 `RadiusWindow`，侧栏与内容区不做额外大圆角切割，卡片与浮层按令牌圆角。

### 12.2 页面清单

| 页面 | ViewModel | 职责 | 对应原型 |
|---|---|---|---|
| `EngineCenterPage` | `EngineCenterViewModel` | 引擎列表、模型状态、JSON 清单源状态、下载/安装/更新/卸载、平台可用性提示 | 页面 1 |
| `BatchPage` | `BatchViewModel` | 文件队列、批次参数、单任务覆盖、开始/取消/重试 | 页面 2 |
| `ResultPreviewPage` | `ResultPreviewViewModel` | 结果页列表、文本/版面预览、警告展示、导出命令 | 页面 3 |
| `TaskLogPage` | `TaskLogViewModel` | 长任务日志、筛选、复制、清空 | 页面 5 |
| `SettingsPage` | `SettingsViewModel` | 语言、默认引擎、并发、代理、主题、清单源、存储目录、更新 | 页面 4 |
| 浮层 `OverrideDialog` | 复用 `BatchViewModel` 子状态 | 单任务参数覆盖 | 浮层 |

### 12.3 ViewModel 约束

- 全部继承 `ViewModelBase`，不直接继承 `ObservableObject`（规范 §6）。
- 可观察属性用 `[ObservableProperty]`，派生属性用 `[NotifyPropertyChangedFor]`，命令可用性用 `[NotifyCanExecuteChangedFor]`（规范 §7.1）。
- 集合初始化 `ObservableCollection<T>`，就地增删，不整体替换（规范 §7.1）。
- 异步命令返回 `Task` 并接收 `CancellationToken`；`OperationCanceledException` 单独静默退回；其他异常转本地化文案并记日志（规范 §7.3）。
- 构造函数只注入依赖，不做 IO；初始化放 `InitializeAsync()`。
- 持有 `CancellationTokenSource`、事件订阅、定时器的 VM 实现 `IDisposable`，挂应用退出路径（规范 §7.4）。
- 单 VM 超约 1500 行、XAML 超约 1200 行时拆分（规范 §7.5）。
- VM 不判断具体平台；平台差异通过 `PlatformCapabilities` 与本地化文案表达。

### 12.4 关键命令命名

```text
RefreshCatalogCommand
ChangeCatalogSourceCommand
InstallModelCommand
UpdateModelCommand
UninstallModelCommand
CancelDownloadCommand
SetDefaultEngineCommand
AddFilesCommand
RemoveTaskCommand
OpenOverrideDialogCommand
ApplyOverrideCommand
StartBatchCommand
CancelBatchCommand
RetryFailedCommand
ExportResultCommand
OpenLogFolderCommand
ClearLogsCommand
SaveProxySettingsCommand
CheckUpdateCommand
```

不使用 `DoSomething`、`Handle`、`Execute`（规范 §7.3）。

---

## 13. 下载、安装与代理设计

### 13.1 状态流转

```text
NotInstalled
  → Downloading → Verifying → Installing → Installed
  → Failed（可重试，保留错误码与日志路径）
  → Unsupported（当前 RID 无运行时包）

Installed
  → UpdateAvailable → Downloading → Verifying → Installing → Installed
  → Uninstalling → NotInstalled
```

UI 用状态枚举驱动按钮可用性与样式类，不靠零散布尔值拼状态。

### 13.2 代理配置

配置模型只放非敏感字段：

```csharp
public enum ProxyMode { None, System, Manual }

public sealed record ProxySettings(
    ProxyMode Mode,          // 默认 System
    string? Host,            // Manual 时必填，默认 null
    int? Port,               // Manual 时必填，默认 null
    string? NoProxy,         // 逗号分隔，默认 null
    bool UseAuthentication); // 默认 false；用户名/密码走 ISecretStore
```

- `ProxyMode`、`Host`、`Port` 等进入 `ISettingsStore`；凭证走 `ISecretStore`（规范 §3、§11）。
- `System` 模式下由 `IProxyResolver` 读取平台系统代理；读取失败回退直连并记录一次警告。
- 代理变更后，新建下载客户端必须使用新设置；长期持有客户端不得导致代理变更失效。
- 代理失败反馈给用户“检查代理/切换系统代理/重试”，而不是只显示“下载失败”（规范 §14）。
- 原型中代理模式为三段式：`不使用 / 系统代理 / 手动`，默认选中“不使用”（直连），避免系统全局代理干扰模型下载；用户可自行切换。

### 13.3 JSON 清单与下载源

- 默认清单源为远程 `catalog.json`；设置页提供“清单源”输入框与“恢复默认”按钮。
- 清单源支持 `https://`、`http://`（仅开发）、本地文件路径；本地路径用于离线部署与企业内网。
- 下载源修改路径：`catalog.json.downloadBaseUrl` → `mirrors[]` → 模型清单 `packages[].url`。
- 包下载顺序：主源 → 镜像 1 → 镜像 2；每个源记录失败原因，全部失败后提示“切换清单源 / 检查代理 / 打开日志”。
- 清单缓存写 `{CacheDirectory}/catalog/`，启动时优先展示缓存，后台刷新；刷新失败不阻塞使用。
- 清单 Schema 版本不兼容时拒绝加载，提示“清单版本过新，请更新应用”。

### 13.4 下载与安装错误

| 场景 | 处理 |
|---|---|
| 网络断开 | 可恢复失败，保留断点，提示重试 |
| 哈希不匹配 | 删除临时包，标记校验失败，记录日志，提示重新下载 |
| RID 不匹配 | 拒绝安装，提示“当前平台不支持该模型包” |
| 磁盘不足 | 安装前预检，提示清理或更换目录 |
| 代理认证失败 | 提示检查凭证，提供去设置页动作 |
| 秘钥存储不可用 | 提示“凭证仅本次会话有效”，仍允许继续 |
| 安装中断 | 清理 staging，不影响活动版本 |
| 取消 | 清理中间态，状态复位，不残留半包 |
| 清单解析失败 | 保留旧缓存，提示切换清单源或重试 |
| 镜像全部失败 | 提示检查网络/代理/清单源，提供重试与打开日志 |
| Linux 符号链接失败 | 回退复制并记录警告；下次启动修复 |

静默只允许配置写盘、调试日志写盘、可回退清理，并必须注释原因（规范 §14）。

---

## 14. 批量任务与参数覆盖设计

### 14.1 任务状态

```text
Pending → Running → Succeeded
                  → Failed（可重试）
                  → Canceled
                  → Skipped（前置条件不满足）
```

### 14.2 参数覆盖规则

- 单任务覆盖以 `OcrParameterOverride` 可空字段表达；`null` 表示不覆盖。
- `ParameterMergeService.Merge(appDefaults, engineDefaults, batchOptions, itemOverride)` 为唯一合并入口，放 `Core`。
- 合并结果 `EffectiveOcrParameters` 进入 `IOcrEngine`；VM 不自行拼参数。
- 批次参数变更后，仅影响尚未开始的任务；已开始任务使用启动时快照。
- 单任务覆盖界面必须显示“最终生效值”预览，由 VM 调 Core 计算，不在 XAML 里做转换逻辑（规范 §8.1）。

### 14.3 并发与取消

- 并发度来自配置 `MaxConcurrency`，默认 1，避免端侧资源争抢；原型并发下拉为 1 / 2 / 3。
- 批次级 `CancellationTokenSource`；取消后状态复位、临时输出清理、无残留输出（规范 §13）。
- 进度用 `IProgress<BatchProgress>`；库层不引用 `Dispatcher`。
- 集合更新回 UI 线程。
- 不同平台的并发上限可不同：macOS 与 Windows 允许 3，Linux 低配默认 1；由 `INativeDependencyProbe` 提供建议值。

### 14.4 原型中的批次参数栏

对应原型 `params-bar`，字段为：

| 字段 | 默认值 | 可选值 |
|---|---|---|
| 批次引擎 | 跟随应用默认（PP-OCRv5 Mobile） | 应用默认 / MiniCPM-OCR / Xiaomi-OCR-0 |
| 识别语言 | 自动检测 | 自动检测 / 中文（简体）/ English |
| 并发数 | 1 | 1 / 2 / 3 |
| 版面 | 保留版面结构（开） | 开 / 关 |
| 重置为默认 | — | 按钮 |

---

## 15. 结果预览与导出设计

### 15.1 预览

- 预览页只读展示：页列表虚拟化，文本可选择复制，置信度/警告有可视样式类。
- 长列表必须虚拟化（规范 §17）。
- 预览不触发重新识别；重跑走显式命令。
- 结构化结果与原始文本双视图时，由 VM 暴露派生属性，XAML 不写转换方法。
- 原型中预览区提供“文本 / 版面 / 原文”三段切换、页码导航、低置信度高亮。
- 预览卡片、文本区、导出卡片使用统一圆角令牌；低置信度高亮使用 `WarnSoft` 令牌。

### 15.2 导出

- 支持格式：`txt`、`json`、`csv`、`markdown`；PDF 作为可选，需评估依赖与字体嵌入后再纳入。
- 导出选项包括：是否包含坐标、是否包含置信度、是否合并多页、编码 UTF-8。
- 文件写入使用异步 IO；失败给用户动作。
- 导出路径由保存对话框选择；默认目录来自 `{app-data}` 或上次目录，不写系统临时目录。
- 原型中导出卡片为“格式 chips + 选项复选 + 导出按钮”，默认选中 TXT、包含坐标、包含置信度。
- 文件名清理与扩展名规则放 `Core`，按平台处理非法字符与保留名（Windows `CON`、`PRN` 等）。

---

## 16. 本地化设计

- 资源键使用 `域.子域.语义` PascalCase（规范 §10）。
- 建议键前缀：

```text
Nav.*
Engine.*
Engine.Platform.*
Model.*
Catalog.*
Batch.*
Task.*
Result.*
Export.*
Settings.*
Settings.Proxy.*
Settings.Theme.*
Settings.Catalog.*
Settings.Update.*
Platform.*
Error.*
Toast.*
Dialog.*
Window.*
Menu.*
```

- XAML 用 `{DynamicResource L.Xxx}`；C# 用注入的 `ILocalizer`。
- 带参数文案用 `localizer.Format`，不字符串拼接。
- 所有语言文件键集一致；提交前用脚本校验，缺键视为故障。
- 语言切换整本资源字典替换；VM 缓存文案订阅 `LanguageChanged` 后逐项 `OnPropertyChanged`（规范 §10、§17）。
- 原型文案是键值来源，逐字复制，不润色（规范 §9.6）。
- 首批语言：简体中文（默认）、English、日本語。
- 平台相关文案（如“系统代理不可用”“当前平台不支持该引擎”“清单源不可用”）必须有独立键，不拼接平台名。

---

## 17. 配置持久化

位置由 `IAppPaths.ConfigDirectory` 提供，JSON UTF-8 无 BOM，`JsonSerializerDefaults.Web` + `WriteIndented`（规范 §12）。

建议配置字段：

```csharp
public sealed class AppSettings
{
    public string Language { get; set; } = "zh-CN";        // 默认 zh-CN
    public string Theme { get; set; } = "System";          // System / Light / Dark
    public string? DefaultEngineId { get; set; }           // null=使用首个可用引擎
    public string DefaultLanguage { get; set; } = "auto";  // 默认自动
    public int MaxConcurrency { get; set; } = 1;           // 默认 1
    public string? LastExportFormat { get; set; }          // null=使用 json
    public string? LastExportDirectory { get; set; }       // null=每次询问
    public ProxySettings Proxy { get; set; } = new();      // 默认 System
    public string? CatalogSource { get; set; }             // null=默认远程清单
    public bool CheckUpdatesOnStartup { get; set; } = true;
    public bool CloseToTray { get; set; } = true;          // 仅 Tray 可用时生效
    public WindowPlacement? MainWindowPlacement { get; set; } // null=居中
}
```

- 每个字段注释默认语义。
- 变更即存；写盘失败静默但注释原因。
- 反序列化容错：损坏/缺字段回落默认并继续启动。
- 配置不包含平台相关绝对路径；路径由 `IAppPaths` 在运行时提供。
- `CatalogSource` 为空时使用内置默认清单源；填写本地路径时支持离线部署。
- 新增配置项按规范 §12 清单执行：模型字段 → VM 属性 → 钩子写回 → 启动逻辑 → 设置页映射 → 文案 → 迁移策略。

---

## 18. 错误处理与用户反馈

| 通道 | 本应用用途 |
|---|---|
| 轻提示/横幅 | 下载失败、安装失败、导出失败、代理认证失败、平台能力不可用、清单源不可用；失败类可手动关闭，同文案合并计数 |
| 任务日志面板 | 批量任务逐项过程、下载/校验/安装阶段、清单镜像切换；每条带等级与样式类，可复制 |
| 调试日志 | 引擎异常、HTTP 状态、文件校验详情、平台探测结果、JSON Schema 错误；需要用户回传时落 `IAppPaths.LogDirectory` |

- `catch` 必须收窄；禁止裸 `catch {}`（规范 §14）。
- 用户可见文案必须是本地化键，不直接展示 `ex.Message`。
- 顶层兜底存在：未处理异常写日志，避免静默退出。
- 下载/安装失败提供动作：重试、打开日志目录、去代理设置、切换清单源。
- 平台能力不可用时，入口禁用并附 `ToolTip.Tip`；不隐藏入口，避免用户以为功能不存在。
- 原型日志等级为：信息 / 成功 / 警告 / 错误，筛选段为“全部 / 成功 / 警告 / 错误”。

---

## 19. 异步、线程与取消

- 所有 IO/网络/进程异步；禁止 `.Result`、`.Wait()`、`.GetAwaiter().GetResult()`（规范 §13）。
- 回 UI 走 `IUiDispatcher`；VM 只依赖注入的 `IUiDispatcher`，code-behind 可用 `Dispatcher`。
- `ObservableCollection` 增删改在 UI 线程。
- 下载、安装、批量识别、导出均接收 `CancellationToken`；取消后清理 staging、临时输出、状态复位。
- 库层 `ConfigureAwait(false)`；VM/UI 默认 `ConfigureAwait(true)`。
- 低优先级日志/埋点用 `DispatcherPriority.Background`。
- 平台服务中的阻塞调用（如 Keychain、Secret Service）必须包装为异步或在线程池执行，不阻塞 UI 线程。
- Downloader 5.10.1 的下载回调不得直接触碰 UI 集合；通过 `IProgress<T>` 转交。

---

## 20. UI 与视觉约束

- 所有 XAML 声明 `x:DataType`；`DataTemplate` 内再声明（规范 §8.1）。
- 颜色、字号、间距、圆角、动效从全局资源取；视图不写魔法值（规范 §8.2）。
- 可复用外观抽样式类：`btn`、`btn sm`、`btn primary`、`btn ghost`、`card`、`title`、`desc`、`mono`、`log-line`；状态用 `Classes.xxx="{Binding Bool}"`（规范 §8.3）。
- 图标优先 `FluentIcons.Avalonia` 的 `FluentIcon` / `SymbolIcon`；仅图标按钮补 `ToolTip.Tip`；禁止 Unicode 字符当图标（规范 §8.5）。
- 按钮“图标 + 文字”用 `StackPanel Classes="btn-content"` + `SymbolIcon Classes="icon"` + `FsIcon` 令牌（规范 §8.5.1）。
- 页面根元素显式 `Background="{StaticResource BgApp}"`。
- 自绘标题栏按平台策略实现（§11.1）；Windows/Linux 保留 `WindowDecorations="None"` 三件套；macOS 使用系统红绿灯。
- 浮层成对 class，`Esc` 逐层收起，焦点归还（规范 §8.3、§16）。
- 存在原型时，层级、尺寸、颜色、字体、图标、文案、交互状态逐项对照，容差 ≤ 2px；无法还原项出差异报告（规范 §9）。
- 字体族走 `FontFamilyUi` / `FontFamilyMono` 资源键；不写死在控件上。

### 20.1 圆角设计令牌

应用界面使用圆角设计，统一由以下令牌控制：

| 令牌 | 建议值 | 用途 |
|---|---|---|
| `RadiusWindow` | 12px | 主窗口自绘圆角；最大化归零 |
| `RadiusCard` | 12px | 卡片、面板、详情区 |
| `RadiusButton` | 8px | 普通按钮、图标按钮 |
| `RadiusInput` | 8px | 输入框、下拉框、搜索框 |
| `RadiusChip` | 999px | 能力 Chips、格式 Chips、状态徽章 |
| `RadiusDialog` | 16px | 浮层、模态框、Toast 容器 |
| `RadiusSmall` | 6px | 小标签、进度条轨道、代码块 |
| `RadiusNone` | 0px | 最大化窗口、表格单元格贴合处 |

规则：

- 圆角使用 `CornerRadius` 资源键，不写数字。
- 窗口自绘时用 `Border CornerRadius="{StaticResource RadiusWindow}"` 并 `ClipToBounds=True`；最大化时切换为 `RadiusNone`。
- 嵌套圆角保持“外大内小”：卡片内按钮圆角不超过卡片圆角。
- 表格行、日志行默认不单独圆角；表格容器圆角 `RadiusCard`。
- 浮层遮罩无圆角，模态内容 `RadiusDialog`。
- 高 DPI 下圆角按逻辑像素，不随缩放加倍。

### 20.2 品牌与图标

- 应用 Logo 唯一真源为 `.res/logo.svg`，标题栏 / 窗口 / 托盘 / exe 四处同源（规范 §8.5.2）。
- 原型 Logo 为蓝紫渐变（`#4f8cff → #7a5cff`）+ 白色眼睛/瞳孔；落地时从 SVG 经 SkiaSharp 现渲染，不手抄几何。
- 线条图标统一 `fill="none" stroke="currentColor"`，颜色继承按钮/导航前景；仅“播放”图标使用 `fill="currentColor"`。
- macOS 托盘图标使用模板模式（单色），由同一 SVG 渲染后设置 `IsTemplate=true`。
- Logo 与图标缓存键包含逻辑尺寸、缩放因子与主题；避免每次窗口移动重渲染。

---

## 21. 性能约定

- **属性变更风暴**：批量更新用“抑制标志 + 末尾统一通知”，不在循环里逐个触发重算/重绘（规范 §17）。
- **本地化切换**：资源字典整本替换（`MergedDictionaries` 换位），不逐键增删。
- **列表**：长列表必须虚拟化；批量任务表、结果列表、日志列表均按此处理。
- **渲染**：图标优先 `FluentIcons`；大图预缩放，避免每帧缩放解码；SkiaSharp 渲染结果缓存。
- **网络/磁盘**：同一份数据不在短时间内重复拉取；JSON 清单缓存并写明失效策略。
- **引擎切换**：引擎实例按需创建，切换默认引擎不重建全部页面；正在运行的任务使用启动时快照。
- **平台探测**：原生依赖探测只在启动后执行一次并缓存；代理解析在每次下载前执行，不缓存系统代理。
- **高 DPI**：Logo 与图标按缩放缓存，缓存键包含缩放因子；圆角不触发额外布局。
- **清单刷新**：启动时优先缓存，后台刷新；镜像回退串行尝试，不并发轰炸。

---

## 22. 测试与验证

### 22.1 正式测试范围

`tests/Glyphix.Tests` 只引用 `Core` / `Media` / `Ai` / `Platform` 的纯逻辑，不引用 UI（规范 §18）。

必须覆盖：

- `ParameterMergeService` 合并优先级与可空覆盖。
- `ExportFormatter` 各格式输出、转义、空结果、多页合并。
- `FileNameSanitizer` 按平台处理非法字符与保留名。
- `VersionComparer` 模型版本比较与更新判定。
- JSON 清单解析：Schema 校验、相对 URL 解析、镜像回退、缺字段容错、RID 过滤。
- 哈希校验、路径安全校验、下载取消后的清理策略（用隔离临时目录）。
- 引擎能力标志与语言支持校验（如“引擎不支持 en-US”错误码 `OCR_4102`）。
- `ProxySettings` 校验（Manual 模式缺主机/端口时拒绝保存）。
- `AppSettings` 反序列化容错与默认值，包含 `CatalogSource`。
- 圆角令牌资源存在性与浅色/深色资源键齐平（静态检查）。

### 22.2 平台测试矩阵

| 测试项 | Windows x64 | Windows arm64 | macOS AS | macOS Intel | Linux x64 X11 | Linux x64 Wayland |
|---|---|---|---|---|---|---|
| 启动与自绘标题栏 | 必测 | 必测 | 必测 | 必测 | 必测 | 必测 |
| 窗口圆角/最大化归零 | 必测 | 必测 | 系统 | 系统 | 必测 | 回退系统装饰 |
| 边缘 resize / 拖动 | 必测 | 必测 | 系统 | 系统 | 必测 | 回退系统装饰 |
| 托盘与关闭行为 | 必测 | 必测 | 必测 | 必测 | 必测 | 必测 |
| 系统代理读取 | 必测 | 必测 | 必测 | 必测 | 必测 | 必测 |
| 秘钥存储 | 必测 | 必测 | 必测 | 必测 | 必测 | 必测 |
| 单实例与文件转发 | 必测 | 必测 | 必测 | 必测 | 必测 | 必测 |
| 文件关联 | 必测 | 必测 | 必测 | 必测 | 必测 | 必测 |
| JSON 清单源切换/镜像回退 | 必测 | 必测 | 必测 | 必测 | 必测 | 必测 |
| 下载/安装/取消 | 必测 | 必测 | 必测 | 必测 | 必测 | 必测 |
| 批量识别与导出 | 必测 | 必测 | 必测 | 必测 | 必测 | 必测 |
| 深浅色主题与圆角 | 必测 | 必测 | 必测 | 必测 | 必测 | 必测 |
| 高 DPI（150%/200%） | 必测 | 必测 | 必测 | 必测 | 必测 | 必测 |

### 22.3 人工验证清单

- 下载中断/恢复/取消/哈希失败/RID 不匹配。
- JSON 清单主源失败切镜像；清单源改本地路径可离线安装；Schema 错误提示可行动。
- 代理切换后新下载生效；系统代理读取失败回退直连；代理认证失败提示。
- 秘钥存储不可用时提示“仅本次会话有效”。
- 批量任务中单任务覆盖生效；取消后无残留。
- 语言切换后页面与 VM 缓存文案刷新。
- 导出各格式；导出失败有动作；文件名非法字符处理。
- 自绘标题栏拖动、双击最大化、最大化图标切换、边缘 resize、关闭到托盘（规范 §16.1）。
- 窗口圆角在普通/最大化/高 DPI 下正确；卡片、按钮、输入框、浮层圆角一致。
- macOS 红绿灯与标题栏内容不重叠；Cmd 快捷键生效。
- Linux 无托盘时关闭即退出；Wayland 下装饰回退正确。
- 原型比对与差异报告（规范 §9.8、§9.10）。

---

## 23. 原型与差异报告要求

编码前必须产出附录 A 结构拆解，至少包含：

- 主窗口外壳：标题栏 40px、导航 200px、内容宿主、浮层容器、窗口 12px 圆角。
- `EngineCenterPage`：引擎卡片/列表、模型状态、JSON 清单源状态、平台可用性、下载进度、操作按钮。
- `BatchPage`：文件队列、批次参数区、单任务覆盖入口、执行控制。
- `ResultPreviewPage`：页列表、文本/版面区、警告区、导出入口。
- `SettingsPage`：语言、主题、默认引擎、并发、代理表单、清单源、存储目录、更新开关。
- `TaskLogPage`：日志行、等级筛选、复制/清空。

原型未提供的状态（Hover/Pressed/Disabled/Empty/Loading/Error、浅色主题、窄窗口、macOS 红绿灯布局、圆角在最大化/高 DPI 下的表现）必须列入问题清单，不得自行补全（规范 §9.2、§9.7）。无法 100% 还原项必须提交差异报告（规范 §9.8）。

---

## 24. 提交前自检（本应用重点）

1. 所有 XAML 有 `x:DataType`，编译 0 警告。
2. 无硬编码颜色/字号/圆角/界面文字；新增令牌有引用。
3. 所有语言文件键集一致，长度放得下。
4. 新属性挂 `NotifyPropertyChangedFor` / `NotifyCanExecuteChangedFor`。
5. 下载/安装/批量/导出命令均接收 `CancellationToken`，取消后清理。
6. `ObservableCollection` 修改在 UI 线程。
7. 失败路径有用户动作或日志，无静默 `catch {}`。
8. 新配置项变更即存、启动恢复、损坏回落。
9. 新服务在组合根注册；VM 只依赖接口。
10. code-behind 只有 UI 行为。
11. 图标优先 FluentIcons；仅图标按钮有 ToolTip；无 Unicode 图标。
12. 标题栏按平台策略实现；Windows/Linux 三件套齐全，交互逐项手测；macOS 红绿灯不重叠。
13. Logo 四处同源；改 SVG 后重跑 `build/IconGen.cs` 并提交 `logo.ico` / `logo.icns`。
14. 平台服务缺失时有 Fallback 并记录警告；VM 无平台分支。
15. 代理凭证未写入配置或日志；秘钥存储不可用时有提示。
16. 单实例、文件转发、文件关联在三个平台手测通过。
17. JSON 清单可切换源、镜像回退、Schema 校验、缓存失效策略手测通过。
18. 深浅色主题、圆角令牌与高 DPI 无布局破损。
19. 工程基线版本一致：.NET 10 SDK 10.0.100、Avalonia 12.1.4、CommunityToolkit.Mvvm 8.4.2、SkiaSharp 4.154.0、Downloader 5.10.1。
20. `.tmp/` 已清理，`git status` 干净；构建输出到 `.tmp/out`。

---

## 25. 待确认项

1. macOS 标题栏是否接受“系统红绿灯 + 自绘内容”方案；原型为全自绘三按钮。
2. Linux Wayland 下是否强制回退系统装饰；需要目标发行版清单后验证。
3. 托盘在 Linux 各桌面环境的支持范围；无托盘时的关闭行为是否需要设置项。
4. 首批内置引擎与可选引擎的分发策略：PP-OCRv5 Mobile 随包；其他引擎是否全部按需下载。
5. 导出格式是否必须包含 PDF；若包含，字体嵌入与依赖方案需单独评审。
6. 代理是否支持 PAC/自动脚本；Linux 下 GNOME/KDE 代理设置的读取优先级。
7. 秘钥存储不可用时是否允许“记住密码”勾选（仅会话有效）。
8. 批量任务最大文件数与单文件大小上限。
9. 结果预览是否需要版面坐标可视化叠加；若需要，自绘控件按规范 §15 设计。
10. `Qwen3-VL-2B` 与 `LFM2.5-VL-450M` 的硬件门槛、最低内存与各平台 GPU 后端可用性。
11. 更新机制：macOS 是否使用 Sparkle；Linux 是否提供 Flatpak。
12. JSON 清单是否启用签名校验；镜像列表是否由远端清单动态下发。
13. 圆角令牌是否需要在浅色主题下使用不同值；当前建议深浅色共用同一圆角尺度。

---

## 附录 A：原型结构拆解

> 对应 HTML 原型（文眸 Glyphix 原型 v1）。画布 1400 × 860，窗口圆角 12px，自绘标题栏 40px，侧栏 200px。跨平台落地时，macOS 红绿灯占位约 72px，品牌区右移。

### A.1 主窗口外壳

- 根布局：`Grid` 两行（40px 标题栏 + `*` 工作区）。
- 窗口：`Border` 圆角 `RadiusWindow=12px`，背景 `BgApp`；最大化时圆角归零。
- 标题栏：三段式 `Auto,*,Auto` —— 左品牌区（Logo 20×20 + 中文名“文眸” + 英文副标“GLYPHIX”）；中间留白；右侧“引擎就绪 · 2/4”徽章 + 最小化/最大化/关闭三个按钮。
- 背景：标题栏 `BgPanel`，下边框 1px `StrokeDefault`；工作区背景 `BgApp`。
- 窗口按钮：16×16 画布 stroke 几何；关闭按钮悬停红色；按钮圆角 `RadiusButton`。

### A.2 侧栏导航

- 宽度 200px，背景 `BgPanel`，右边框 1px `StrokeDefault`。
- 导航项：引擎中心 / 批量任务（计数 5）/ 任务日志 / 设置。结果预览已并入任务队列，通过行内“查看结果”以独立窗口打开。
- 选中项：`AccentSoft` 背景 + 强调色文字 + 强调色图标，圆角 `RadiusButton`。
- 底部：模型目录提示 + 版本号 `v1.0.0`。

### A.3 页面 1：引擎中心

- 页头：标题“引擎中心” + 描述 + 右侧“打开模型目录 / 刷新目录”按钮。
- 左右两栏：左 300px 引擎列表，右详情区。
- 引擎卡片：名称、状态徽章（已安装 / 可更新 / 未安装 / 平台不支持）、版本与来源、能力 chips；卡片圆角 `RadiusCard`。
- 详情区：引擎概览卡片（推理后端 / 平均耗时 / 支持语言 / 磁盘占用 四宫格）+ 模型包表格（模型 / 语言 / 大小 / 状态 / 进度 / 操作）+ 代理提示条 + 清单源状态条。
- 模型包表格：4 行，分别为已安装、已安装、下载中（62%）、未安装。
- 操作按钮：卸载（垃圾桶图标）、取消下载（停止图标）、安装（下载图标）。
- 平台不支持时：状态徽章为“平台不支持”，操作按钮禁用并附 ToolTip。
- 清单源不可用时：顶部横幅提示“使用缓存清单 / 切换清单源 / 重试”。

### A.4 页面 2：批量任务

- 页头：标题 + 描述 + 右侧“清空队列 / 添加文件”按钮。
- 批次参数栏：4 列 + 右侧重置按钮；字段为批次引擎、识别语言、并发数、版面开关；参数栏容器圆角 `RadiusCard`。
- 任务表：7 列（文件 / 大小 / 引擎 / 语言 / 状态 / 进度 / 操作），5 行示例任务。
  - 文件列：文档图标 + 文件名 + 大小/页数。
  - 引擎/语言列：`跟随批次` 或 `override-tag`（黄色强调，可点击打开浮层）。
  - 状态列：成功 / 识别中 / 等待 / 失败。
  - 操作列：查看结果 / 取消 / 移除 / 重试（仅图标，带 ToolTip）。
- 执行栏：成功/识别中/等待/失败计数 + 批次进度条 + 取消/重试失败项/开始识别按钮。

### A.5 结果预览（独立窗口）

- 入口：任务队列行内“查看结果”按钮；窗口复用同一个实例，不占侧栏导航。
- 页头：标题 + 描述 + 右侧“打开输出目录”按钮。
- 三栏：左 240px 结果列表，中自适应文本预览，右 300px 侧栏。
- 结果列表：编号 + 文件名 + 页数/引擎，选中项高亮，列表容器圆角 `RadiusCard`。
- 文本预览：工具栏（文本/版面/原文分段 + 页码导航）+ 带行号的等宽文本区；低置信度片段黄色高亮；文本区圆角 `RadiusCard`。
- 右侧：识别信息卡片（引擎/语言/页数/耗时/平均置信度）+ 警告卡片（2 条）+ 导出卡片（格式 chips + 选项复选 + 导出按钮）。

### A.6 页面 4：设置

- 页头：标题 + 描述。
- 四张卡片：常规 / 代理 / 存储 / 更新；卡片圆角 `RadiusCard`。
- 常规：界面语言（简体中文/English/日本語分段）、主题（跟随系统/浅色/深色）、默认引擎（下拉）、默认识别语言（下拉）、并发任务数（下拉）。
- 代理：代理模式（不使用/系统代理/手动分段，默认不使用即直连）、手动代理地址（主机+端口，系统代理模式下禁用）、不走代理的地址（禁用）、代理认证开关。
- 存储：模型目录、日志目录（打开按钮）、默认导出格式（下拉）。
- 清单源：清单源地址输入框、恢复默认按钮、当前源状态（远程/本地/缓存）。
- 更新：启动时检查更新开关、立即检查按钮。

### A.7 页面 5：任务日志

- 页头：标题 + 描述 + 右侧“清空 / 打开日志目录”按钮。
- 卡片：标题“会话日志” + 等级筛选段（全部/成功/警告/错误）。
- 日志行：时间 / 等级（信息/成功/警告/错误，带颜色）/ 消息（等宽字体，关键值加粗）。
- 示例日志覆盖：启动、平台探测、引擎加载、JSON 清单缓存/刷新、镜像切换、模型目录、下载开始/代理/断点续传/哈希校验/活动版本切换、批次开始、单项成功、参数覆盖、失败（错误码 OCR_4102）、回退、进度。

### A.8 浮层：单任务参数覆盖

- 成对 class：`overlay` + `modal`，默认 `opacity:0`，`.visible` 时淡入；模态内容圆角 `RadiusDialog=16px`。
- 标题“单任务参数覆盖” + 描述“未填写的项沿用批次参数”。
- 表单：文件（只读）、引擎（继承批次/MiniCPM-OCR/Xiaomi-OCR-0）、语言（继承批次/中文/English）、页码范围、版面开关。
- 底部提示条显示“最终生效参数”预览。
- 底部按钮：取消 / 应用覆盖。

### A.9 交互行为

- 侧栏导航切换页面；引擎卡片点选切换详情；开关点击切换；复选项点击切换；格式 chips 单选；分段控件单选；结果列表点选切换。
- 点击任务表中的 `override-tag` 打开浮层；`Esc` 或点击遮罩关闭浮层。
- 圆角在 Hover/Pressed/Disabled 状态保持同一尺度，不因状态改变形状。

---

## 附录 B：原型还原差异报告模板

```markdown
## 原型还原差异报告

| # | 原型位置 | 原型表现 | 实际实现 | 原因 | 建议/待确认 |
|---|---------|---------|---------|------|------------|
| 1 | 标题栏 | 左侧 Logo + 三按钮右侧 | macOS 使用系统红绿灯 | 平台习惯 | 请确认是否接受 |
| 2 | 引擎中心 · 模型包表 | 下载中行显示 62% 进度 | 使用 ProgressBar + 文本 | 原型为静态示意 | 请确认进度刷新频率 |
| 3 | 结果预览 · 低置信度高亮 | 黄色背景 | 使用 WarnSoft 令牌 | 原型色值已提取为令牌 | 无需确认 |
| 4 | 设置 · 代理 | 仅三段式 | 增加“系统代理不可用”提示 | 平台能力差异 | 请确认文案 |
| 5 | 设置 · 清单源 | 原型未提供 | 增加清单源输入与恢复默认 | JSON 清单支持替换下载源 | 请确认入口位置 |
| 6 | 窗口圆角 | 固定 12px | 最大化归零，系统圆角优先 | 平台与窗口状态 | 请确认最大化表现 |
```

---

## 附录 C：反模式速查（本应用相关）

| 反模式 | 问题 | 正确做法 |
|---|---|---|
| VM 里 `if (OperatingSystem.IsWindows())` | 平台分支扩散、不可测 | 走 `IPlatformService` / `PlatformCapabilities` |
| VM 内 `new HttpClient()` 长期持有 | 代理/证书变更不生效 | 走 Service，短生命周期或 `IHttpClientFactory` |
| VM 内 `Process.Start` / `StorageProvider` | 不可测试、违反分层 | 走 `IShellService` / `IDialogService` |
| VM 直接引用 Downloader 类型 | 下载实现泄漏到 UI | 封装在 `IDownloadService` 后 |
| 下载临时文件写 `.tmp/` | 违反规范 §3.1 | 写 `IAppPaths.DownloadDirectory` |
| 安装直接覆盖活动版本 | 中断后不可用 | staging + 校验 + 原子切换 |
| 单任务覆盖用空字符串表示“未设置” | 合并歧义 | 用可空类型 + `null` 表示未覆盖 |
| 引擎差异泄漏到 VM | 新增引擎要改多处 | 能力标志 + 适配层 |
| 下载源硬编码在代码 | 换源需发版 | JSON 清单 `downloadBaseUrl` / `mirrors` / `packages[].url` |
| 代理凭证写入配置文件 | 安全风险 | `ISecretStore` |
| 硬编码 `%AppData%` 路径 | Linux/macOS 失败 | `IAppPaths` |
| 硬编码 `Segoe UI` | macOS/Linux 回退失败 | `FontFamilyUi` 资源键 |
| 硬编码圆角数字 | 视觉不一致 | `RadiusWindow` / `RadiusCard` / `RadiusButton` 等令牌 |
| 托盘不可用时崩溃 | Linux 无托盘环境 | `PlatformCapabilities.Tray` + 降级 |
| 下载/安装失败只弹“失败” | 用户无法行动 | 给重试/打开目录/去设置/切换清单源动作 |
| 日志列表不虚拟化 | 长日志卡顿 | `VirtualizingStackPanel` |
| 语言切换逐键增删资源 | 2N 次广播 | 整本字典替换 |
| 在 macOS 自绘红绿灯 | 与系统快捷键/辅助功能冲突 | 使用系统 traffic lights |

---

## 附录 D：常用命令模板

```bash
# 构建到隔离目录（三平台通用）
dotnet build src/Glyphix.Desktop/Glyphix.Desktop.csproj -o .tmp/out

# 指定 RID 发布
dotnet publish src/Glyphix.Desktop/Glyphix.Desktop.csproj -c Release -r win-x64   -o .tmp/out/win-x64
dotnet publish src/Glyphix.Desktop/Glyphix.Desktop.csproj -c Release -r osx-arm64 -o .tmp/out/osx-arm64
dotnet publish src/Glyphix.Desktop/Glyphix.Desktop.csproj -c Release -r linux-x64 -o .tmp/out/linux-x64

# 运行测试
dotnet test tests/Glyphix.Tests/Glyphix.Tests.csproj

# 改了 .res/logo.svg 后重新生成图标（Windows ico + macOS icns）
dotnet run build/IconGen.cs

# 校验语言文件键集齐平（PowerShell）
cd src/Glyphix.Desktop/Localization
$sets = @{}; foreach ($f in Get-ChildItem Strings.*.json) {
  $sets[$f.Name] = (Get-Content $f.FullName -Raw | ConvertFrom-Json).PSObject.Properties.Name
}
($sets.Values | ForEach-Object { $_ }) | Sort-Object -Unique | ForEach-Object {
  $k = $_; $lack = $sets.Keys | Where-Object { $sets[$_] -notcontains $k }
  if ($lack) { "MISSING [$k] in $($lack -join ',')" }
}

# 校验语言文件键集齐平（bash / macOS / Linux）
python3 - <<'PY'
import json, glob
sets = {f: set(json.load(open(f, encoding='utf-8')).keys()) for f in glob.glob('Strings.*.json')}
allkeys = set().union(*sets.values())
for k in sorted(allkeys):
    lack = [f for f, s in sets.items() if k not in s]
    if lack:
        print(f'MISSING [{k}] in {",".join(lack)}')
PY

# 校验 JSON 清单 Schema（示例，需安装 ajv-cli）
npx ajv-cli validate -s catalog/schema.json -d catalog/catalog.json
npx ajv-cli validate -s catalog/schema.json -d catalog/engines.json
npx ajv-cli validate -s catalog/schema.json -d catalog/models.json

# 收尾清理
rm -rf .tmp/out
```

`global.json` 与包版本核对：

```bash
dotnet --version   # 期望 10.0.100 或 latestFeature 允许的更高 feature band
dotnet list package --include-transitive | grep -E "Avalonia|CommunityToolkit.Mvvm|SkiaSharp|Downloader"
```

---

## 附录 E：平台适配清单与浅色令牌差异

### E.1 平台适配清单

| 项 | Windows | macOS | Linux |
|---|---|---|---|
| 标题栏 | 自绘三按钮 | 系统红绿灯 + 自绘内容 | X11 自绘 / Wayland 系统装饰 |
| 窗口圆角 | 系统优先 / 自绘 12px | 系统圆角 | 自绘 12px / 系统装饰 |
| 修饰键 | Ctrl | Cmd | Ctrl |
| 应用数据 | `%AppData%` | `~/Library/Application Support` | XDG |
| 日志 | `%AppData%\logs` | `~/Library/Logs` | `$XDG_STATE_HOME` |
| 系统代理 | WinINET | SystemConfiguration | 环境变量 + GSettings |
| 凭证 | Credential Manager | Keychain | libsecret |
| 单实例 | Mutex + 管道 | 文件锁 + socket | 文件锁 + socket |
| 文件关联 | 注册表 | Info.plist | .desktop |
| 托盘 | NotifyIcon | NSStatusItem | StatusNotifierItem |
| 主题读取 | 注册表 | NSAppearance | GSettings |
| 更新 | MSIX / 自更新 | Sparkle | AppImage / 包管理器 |
| 图标 | `.ico` | `.icns` | `.png` |

### E.2 浅色主题令牌差异

深色令牌见原型 `:root`。浅色主题需新增同名键的浅色取值，至少覆盖：

| 令牌 | 深色 | 浅色（建议） |
|---|---|---|
| `--bg-app` | `#141619` | `#f6f7f9` |
| `--bg-panel` | `#1a1d22` | `#ffffff` |
| `--bg-card` | `#20242a` | `#ffffff` |
| `--bg-hover` | `#272c33` | `#eef0f3` |
| `--bg-sunken` | `#121418` | `#e9ebef` |
| `--stroke` | `#2c323a` | `#e2e5ea` |
| `--stroke-strong` | `#3a414b` | `#c9ced6` |
| `--text-primary` | `#e7eaf0` | `#1a1d22` |
| `--text-body` | `#b3bac6` | `#3d434d` |
| `--text-muted` | `#7b8492` | `#6b7280` |
| `--accent` | `#4f8cff` | `#2f6fe4` |
| `--accent-soft` | `rgba(79,140,255,.14)` | `rgba(47,111,228,.10)` |
| `--success` | `#3fb950` | `#1f883d` |
| `--warn` | `#d9a53a` | `#9a6700` |
| `--danger` | `#f0616d` | `#cf222e` |

### E.3 圆角令牌（深浅色共用）

| 令牌 | 值 | 说明 |
|---|---|---|
| `RadiusWindow` | 12px | 自绘窗口；最大化 `0` |
| `RadiusCard` | 12px | 卡片、面板 |
| `RadiusButton` | 8px | 按钮 |
| `RadiusInput` | 8px | 输入/下拉 |
| `RadiusChip` | 999px | Chips/徽章 |
| `RadiusDialog` | 16px | 浮层 |
| `RadiusSmall` | 6px | 小标签/进度轨道 |
| `RadiusNone` | 0px | 最大化/贴合处 |

浅色主题下所有对比度需满足 WCAG AA（正文 ≥ 4.5:1，大字号 ≥ 3:1）；验收时用工具核对，不靠目测。圆角不参与对比度，但需在浅色背景上保持边界清晰，必要时通过 `Stroke` 增强轮廓。