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
| 工程基线 | .NET 10（SDK 10.0.100，`rollForward: latestFeature`）、Avalonia 12.1.4、Avalonia.Controls.WebView 12.1.1（原生 WebView）、CommunityToolkit.Mvvm 8.4.2、SkiaSharp 4.154.0、Downloader 5.10.1 |
| 清单基线 | 引擎与模型使用 JSON 清单，清单源与包地址通过清单配置，便于替换下载源 |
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
3. **JSON 清单驱动模型目录**：引擎清单与模型清单均为 JSON，包下载地址、SHA-256、RID 列表可在清单中配置，替换下载源不需要改代码。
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
| 打包 | 绿色版 zip（自包含，免安装） | .app + dmg（签名 + 公证） | AppImage + deb；可选 Flatpak |
| 更新 | 自更新（下载新 zip 替换目录） | Sparkle 或自建 | AppImage 自更新 / 包管理器 |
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
- `ICatalogSourceProvider` 与 `IModelCatalogClient` 在 `AddGlyphixAi()` 注册；JSON 清单源地址来自配置或默认内置地址，可通过配置覆盖（界面不再提供清单源输入）。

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
| `IUpdateService` | 更新检查与安装 | 自更新（zip） | Sparkle | AppImage/包管理器 |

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
| Log | `{App}\logs`，降级 `%AppData%\Glyphix\logs` | `{App}/logs`，降级 `~/Library/Logs/Glyphix` | `{App}/logs`，降级 `$XDG_STATE_HOME/Glyphix/logs` |
| Model | `{App}\models`，降级 `{Data}\models` | `{App}/models`，降级 `{Data}/models` | `{App}/models`，降级 `{Data}/models` |
| Download | `{Data}\downloads` | `{Data}/downloads` | `{Data}/downloads` |
| Staging | `{Model}\.staging` | `{Model}/.staging` | `{Model}/.staging` |

- `{App}` = 应用目录（可执行文件所在目录），模型与日志随安装/解压位置走，便于整目录迁移与卸载清理。
- 模型/日志目录要求**可写**：Deb/RPM 装在 `/opt/glyphix`、AppImage 是只读挂载、绿色版被解压到 `Program Files` 时属主是 root/系统，`CreateDirectory` 不报错但写入会失败。启动时写一次探测文件，失败即降级到上表的标准用户目录（**不是**隐藏目录），并记一条警告。
- 环境变量 `GLYPHIX_HOME` 优先级最高：设置后模型与日志固定落在 `$GLYPHIX_HOME/{models,logs}`，用于便携 U 盘、大容量盘或内网共享目录。
- 安装包**不包含**模型与共享运行时：模型由用户在引擎中心联网安装或导入模型包，运行时同理（在线安装或导入运行时包）。应用启动时不做任何随包复制，因此没有 `.state/uninstalled-bundled.json` 这类卸载标记。
- 路径必须在启动时创建，失败时降级并记录警告。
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
    string GpuBackend,          // CUDA / Vulkan / Metal / Hip / None
    IReadOnlyList<string> MissingLibraries);
```

- 引擎中心在启动后探测一次，结果缓存；GPU 不可用时引擎仍以 CPU 运行，并在引擎详情中标注“CPU 模式”。
- 缺失原生库时，对应引擎显示“不可用”并给出安装提示（Linux 常见为 `libssl`、`libgomp`）。
- `GpuAvailable` 的含义是「GPU 推理真的能跑」，要同时满足两件事：**运行时目录里有后端库**（`libggml-cuda.so` / `ggml-vulkan.dll` / `libggml-metal.dylib`）与**系统驱动就绪**。只看驱动会把「有显卡但装的是 CPU 版运行时」误报为可用——那种情况下 `-ngl` 不生效，用户只会觉得“开了 GPU 还是慢”。`GpuBackend` 在只有驱动、没有后端库时仍报告系统支持的后端，便于区分「差一个运行时包」与「没有显卡」。

### 6.11 `IUpdateService`

当前实现：清单检查（桌面层 `HttpUpdateService`，三平台共用）。

- 清单地址：`links.updateManifest`（构建期嵌入的 appconfig）；为空或非法时只提示「未配置更新地址」，不发起任何请求。
- 请求：GET 纯静态 JSON，走设置里的手动代理（`IProxyEndpointProvider`），超时 8 秒，UA 为 `Glyphix/{版本}`。
- 缓存：清单必须反映最新版本，请求带 `Cache-Control: no-cache` 并追加一次性参数 `t=<unix 秒>`，每次检查都拿到回源内容；托管方应显式声明 `max-age=0, s-maxage=60, must-revalidate`（Cloudflare Pages 用 `_headers`，不要用长 TTL / `immutable` / jsDelivr 默认 12 小时缓存）。
- 节流：启动检查（`force=false`）10 分钟内复用结果；设置页「立即检查」（`force=true`）总是发请求。
- 比较：`VersionComparer`（支持 `v` 前缀与 `-beta` 预发布），只认清单里的 `version`；非 200、超时、解析失败一律「检查失败」，**绝不当作已是最新**（避免缓存旧清单时静默漏报）。
- 结果：有新版本时显示版本号与「下载新版本」按钮（打开清单 `downloadUrl`）；检查失败/已是最新时隐藏该按钮，失败不阻塞任何功能。
- 更新检查可关闭（设置页开关），默认开启。

清单格式（`update.json`，UTF-8，允许注释与尾逗号，上限 64 KB）：

```json
{
  "version": "0.2.0",
  "downloadUrl": "https://www.xkpro.top/apps/glyphix/downloads/Glyphix-0.2.0-win-x64.zip",
  "notes": "修复若干问题",
  "publishedAt": "2026-12-01"
}
```

- `version`：必填；不可解析时整份清单无效。
- `downloadUrl`：可选，按外部链接规则收敛（http/https，可省略 `https://`）；非法时只丢弃地址，版本提示仍有效。
- `notes` / `publishedAt`：可选，当前仅写日志，供排查「读到的是不是旧缓存」。

后续安装方式（自动替换目录 / Sparkle / 包管理器）仍按平台区分：

| 平台 | 方案 | 说明 |
|---|---|---|
| Windows | 自更新（下载新绿色包替换目录） | 免安装、无需证书；失败回退手动下载 |
| macOS | Sparkle 2 / 自建 appcast | 必须签名 + 公证；更新失败给下载页链接 |
| Linux | AppImage 自更新 / 包管理器 | deb 由用户通过包管理器更新；应用内只提示新版本 |

---

## 7. 引擎与模型矩阵

应用首批支持的引擎与推荐端侧 OCR 模型如下。引擎清单以能力标志表达差异，ViewModel 只消费语义枚举。引擎与模型元数据均由 JSON 清单驱动。

### 7.1 引擎清单

| 引擎 | 版本 | 参数量/体量 | 定位 | 能力标志 | Windows | macOS | Linux |
|---|---|---|---|---|---|---|---|
| **PP-OCRv6** | 6.0.0 | det+rec | 轻量印刷体、实时取词；det/rec/字典按文件分发 | `PrintedText, MultiLanguage` | x64/arm64 | AS/Intel | x64/arm64 |
| **MiniCPM-OCR 1.0** | 1.0.0 | 0.75B | 复杂版面、弯曲/翻拍、表格/公式；GGUF + llama.cpp | `PrintedText, Table, Formula, KeyValue, MultiLanguage` | x64/arm64 | AS/Intel | x64/arm64 |
| **Xiaomi-OCR-0** | 0.8.0 | 0.8B | 轻量全能：版面、KIE、VQA | `PrintedText, Table, KeyValue, MultiLanguage` | x64/arm64 | AS/Intel | x64/arm64 |
| **PaddleOCR-VL 1.6** | 1.6.0 | 0.9B | 端到端文档解析：表格/公式/图表/印章 | `PrintedText, Table, Formula, KeyValue, MultiLanguage` | x64/arm64 | AS/Intel | x64/arm64 |

> 说明：所有引擎默认按需下载模型包，安装后即可用。所有引擎的模型包均提供 ONNX 或 GGUF 格式，按 RID 分发对应运行时。
> Xiaomi-OCR-0、MiniCPM-OCR、PaddleOCR-VL 均提供 GGUF 量化系列（Xiaomi：Q4_K_M / Q6_K / BF16；MiniCPM：Q4_K_M / Q6_K / Q8_0 / F16；PaddleOCR-VL：Q4_K_M / Q6_K / Q8_0 / F16），共用 `llama-cpp` 运行时；每个量化包 = 一个主模型 GGUF + 视觉投影 mmproj，批参数 `model` 可指定使用哪个量化。引擎清单 `models` 的顺序即优先级，默认量化（Q4_K_M）排首位。
> `adapter` 字段决定推理实现：`ppocr-onnx` 走进程内 ONNX Runtime；`paddleocr-vl-llamacpp` 由 `Glyphix.Media` 拉起本机 `llama-server` 子进程（`--mmproj` 加载视觉投影，OpenAI 兼容接口），运行时缺失时报 `Engine.Error.LlamaServerMissing`。运行组件是**共享运行时**：清单 `runtimes.json` 中按 `id` 定义一份（支持 zip / tar.gz 的 RID 包），引擎用 `runtimeId` 引用。引擎中心把运行组件单列为「共享运行时」区块，与模型分开安装/升级/卸载；引擎卡片只显示引用标签。多个引擎共用同一份安装，落盘 `{Data}/tools/{kind}/{rid}/`（如 `tools/llama.cpp/win-x64/`），一次安装对全部引用方生效；也可手工放置或用模型目录的 `paddleocr-vl.meta.json` 指定路径。运行时**不随安装包分发**：一律由用户在线安装或导入运行时包，落到 `{Data}/tools/{kind}/{rid}/`。

### 7.2 JSON 清单设计

引擎与模型使用 JSON 清单，目录结构与下载源解耦：

```text
catalog/
├── catalog.json                    # 根索引：清单文件名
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
      "id": "ppocr-v6",
      "displayNameKey": "Engine.PpOcrV6.Name",
      "version": "6.0.0",
      "runtimeKind": "NativeCpu",
      "capabilities": ["PrintedText", "MultiLanguage"],
      "supportedRids": ["win-x64", "win-arm64", "osx-arm64", "osx-x64", "linux-x64", "linux-arm64"],
      "models": [
        "ppocr-v6-tiny",
        "ppocr-v6-small",
        "ppocr-v6-medium"
      ],
      "defaults": {
        "language": "auto",
        "preserveLayout": true
      },
      "adapter": "ppocr-onnx"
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

`runtimes.json` 示例（`runtimes` 数组内含全部共享运行时，按 RID 分发；同一 RID 可用 `backend` 列出多个后端变体，装到同一目录，只保留一个）：

```json
{
  "schemaVersion": 1,
  "runtimes": [
    {
      "id": "llama-cpp",
      "kind": "llama.cpp",
      "version": "b12675",
      "packages": [
        {
          "rid": "win-x64",
          "backend": "cpu",
          "urls": [
            "https://github.com/ggml-org/llama.cpp/releases/download/b12675/llama-b12675-bin-win-cpu-x64.zip",
            "https://mirror.example.com/llama.cpp/b12675/llama-b12675-bin-win-cpu-x64.zip"
          ],
          "size": 25196352,
          "sha256": "...",
          "format": "zip"
        },
        {
          "rid": "win-x64",
          "backend": "cuda-12.4",
          "urls": [
            "https://github.com/ggml-org/llama.cpp/releases/download/b12675/llama-b12675-bin-win-cuda-12.4-x64.zip"
          ],
          "size": 358131652,
          "sha256": "...",
          "format": "zip",
          "libraries": [
            {
              "urls": [
                "https://github.com/ggml-org/llama.cpp/releases/download/b12675/cudart-llama-bin-win-cuda-12.4-x64.zip"
              ],
              "size": 391443627,
              "sha256": "...",
              "format": "zip"
            }
          ]
        }
      ]
    }
  ]
}
```

> 当前清单只发 x64（`win-x64` / `linux-x64` / `osx-x64`）；`backend` 省略即 `cpu`，Windows/Linux 默认第一个变体是 CPU，macOS 官方构建自带 Metal（记作 `metal`）。同一 `(rid, backend)` 重复的条目只保留第一个。装哪个后端由「共享运行时」区块的下拉框决定，换后端即覆盖重装；界面显示的版本取自本地 `runtime.json`（实际安装/导入的构建号），而不是清单里的 `version`。
>
> `libraries` 是主包的附属包（目前是 CUDA 运行库 `cudart-llama-*`）：安装时按顺序下载、校验、解压并合并到主包目录，因此 `llama-server` 与 `cudart64_*.dll` / `libcudart.so.*` 始终同目录，无需用户手工摆放。导出包会把合并后的目录整体打包，导入端还原后同样自带运行库；界面上的体积是主包加附属包的合计。

运行时包也可离线分发：「共享运行时」区块可把当前平台已安装的运行时导出为单个 zip（`glyphix-runtime.json` + `payload/...`，包内记录 `runtimeId / kind / version / rid` 与逐文件 `sha256`），对方拖入窗口或点「导入运行时包」即可还原。运行时按平台区分（各平台只是包名不同），导入时要求包内 `rid` 与当前平台一致，跨平台的包直接拒绝（`Runtime.Error.RidMismatch`）；导入与在线安装走同一条 staging → 校验 → 原子切换路径，不写下载缓存，`enableInstall: false` 构建下同样可用。

`models.json` 示例（节选：`models` 数组内含全部模型）：

```json
{
  "schemaVersion": 1,
  "models": [
    {
      "schemaVersion": 1,
      "modelId": "xiaomi-ocr-0-gguf-q4km",
      "engineId": "xiaomi-ocr-0",
      "version": "0.8.0",
      "recommended": true,
      "languages": ["zh-CN", "en-US"],
      "requirements": {
        "minimumRamBytes": 6442450944,
        "requiresAvx2": true,
        "minimumGpuVram": "4 GB",
        "minimumMacOSVersion": "13.0"
      },
      "packages": [
        {
          "rid": "win-x64",
          "urls": [
            "https://models.example.com/glyphix/packages/xiaomi-ocr-0-gguf-q4km/0.8.0/win-x64.zip",
            "https://mirror.example.com/glyphix/packages/xiaomi-ocr-0-gguf-q4km/0.8.0/win-x64.zip"
          ],
          "size": 736100352,
          "sha256": "3a6b...",
          "format": "zip",
          "runtime": "gguf"
        },
        {
          "rid": "osx-arm64",
          "urls": ["https://models.example.com/glyphix/packages/xiaomi-ocr-0-gguf-q4km/0.8.0/osx-arm64.zip"],
          "size": 736100352,
          "sha256": "3a6b...",
          "format": "zip",
          "runtime": "gguf"
        }
      ]
    }
  ]
}
```

规则：

- 包与文件的下载地址写成 `urls` 数组（至少一个）：首个为主地址，其余为备用地址，安装时按顺序回退。数组内每一项都必须是绝对 URL，非法项被丢弃；一个可用地址都没有时该条目按非法条目跳过（`Catalog.Error.InvalidUrl`）。
- 模型可用 `files` 取代 `packages`：按文件逐个下载（如 `det.onnx`、`rec.onnx`、`keys.txt`），`path` 为安装目录内的相对路径（禁止绝对路径与 `..`）；`transform: paddle-charset` 表示下载内容是 Paddle 的 `inference.yml`，安装时提取 `PostProcess.character_dict` 并生成字典文件；文件级 `sha256` 可省略，省略时安装后把实际哈希写入 `install.json`。
- 按文件安装时，下载落在 `{DownloadDirectory}/{modelId}-{version}/` 并保留半包：单流用 `.part`，分段下载用 `.part.N` 分片（分片长度即进度），取消、退出应用、换备用地址后再次安装都能从断点续传；已下完的文件按清单哈希校验后直接复用。
- 清单源地址不再由设置页配置：界面固定使用默认清单；覆盖值仍可通过 `AppSettings.CatalogSource`（远程 URL 或本地文件路径）写入，供离线 / 内网部署使用。
- 清单缓存写 `{CacheDirectory}/catalog/`，包含 ETag/Last-Modified 与过期时间；离线时使用缓存并提示“使用缓存清单”。
- 清单必须通过 JSON Schema 校验；模型 ID 只允许小写字母、数字、连字符。
- `recommended`（可选，布尔）标记系列内的推荐档位：引擎中心的【系列模型包】会在该档位名称后显示「推荐」标签，通常指向默认量化（Q4_K_M）与轻量端侧档位。
- 下载源变更不需要发版：改模型清单中的 `packages[].urls` / `files[].urls` 即可。
- 清单签名作为可选增强；无签名时至少校验每个包的 SHA-256。

### 7.3 模型包清单

| 模型 ID | 语言 | 大小 | 默认状态 | 说明 |
|---|---|---|---|---|
| `ppocr-v6-tiny` | 中 / 英 / 日 | 6.4 MB | 可下载 | 轻量印刷体，det/rec/字典三文件 |
| `ppocr-v6-small` | 中 / 英 / 日 | 31 MB | 可下载 | 精度与体积平衡 |
| `ppocr-v6-medium` | 中 / 英 / 日 | 139 MB | 可下载 | 高精度，适合低质量扫描件 |
| `xiaomi-ocr-0-base` | 中 / 英 | 1.3 GB | 可下载 | 轻量全能：版面与键值 |
| `xiaomi-ocr-0-gguf-q4km` | 中 / 英 | 702 MB | 可下载 | GGUF Q4_K_M，默认量化 |
| `xiaomi-ocr-0-gguf-q6k` | 中 / 英 | 798 MB | 可下载 | GGUF Q6_K |
| `xiaomi-ocr-0-gguf-bf16` | 中 / 英 | 1.6 GB | 可下载 | GGUF BF16 参考精度 |
| `minicpm-ocr-1-0-q4km` | 中 / 英 | 1.4 GB | 可下载 | GGUF Q4_K_M，默认量化 |
| `minicpm-ocr-1-0-q6k` | 中 / 英 | 1.5 GB | 可下载 | GGUF Q6_K |
| `minicpm-ocr-1-0-q8` | 中 / 英 | 1.6 GB | 可下载 | GGUF Q8_0 |
| `minicpm-ocr-1-0-f16` | 中 / 英 | 2.3 GB | 可下载 | GGUF F16 参考精度 |
| `paddleocr-vl-16-gguf-q4km` | 中 / 英 / 日 / 韩 | 1.1 GB | 可下载 | GGUF Q4_K_M，默认量化 |
| `paddleocr-vl-16-gguf-q6k` | 中 / 英 / 日 / 韩 | 1.2 GB | 可下载 | GGUF Q6_K |
| `paddleocr-vl-16-gguf-q8` | 中 / 英 / 日 / 韩 | 1.3 GB | 可下载 | GGUF Q8_0 |
| `paddleocr-vl-16-gguf` | 中 / 英 / 日 / 韩 | 1.7 GB | 可下载 | 端到端文档解析，官方 F16 |

其他引擎的模型包结构相同：每个模型包包含版本号、大小、SHA-256、下载地址、支持语言、运行要求、支持 RID 列表。

**离线包（导出 / 导入）**：包结构为 `glyphix-model.json`（清单）+ `payload/<版本目录内容>`。安装元数据 `install.json` 属于本机状态（来源、安装时间），导出时剔除、导入时按本次导入的事实重新生成（无整包哈希、安装时间为导入时刻）。运行时包同理（`runtime.json`），且导入后单层根目录会被上移，与在线安装保持同构。

### 7.4 引擎选择建议（写入帮助文案）

| 场景 | 推荐引擎 |
|---|---|
| 手机/低配端侧实时取词 | PP-OCRv6 Tiny |
| 复杂文档、表格、公式、翻拍 | MiniCPM-OCR 1.0 |
| 字段抽取与文档问答 | Xiaomi-OCR-0 |
| 端到端文档解析（表格/公式/印章） | PaddleOCR-VL 1.6 |

### 7.5 平台可用性与降级

- 引擎在某个 RID 上缺少运行时包时，引擎中心显示“当前平台不可用”，并给出“查看支持平台”链接。
- **GPU 优先、CPU 兜底**：启动 llama-server 前探测运行时目录里的后端库与系统驱动，两者都就绪才把层全量卸载（`-ngl 999`）；否则用 `-ngl 0`。若 GPU 启动失败（驱动版本不匹配、显存不足、后端库缺依赖），同一个进程原地以 `-ngl 0` 重试一次，并把这个回退写进日志。
- **GPU 版运行时由用户自行导入**：官方清单只提供 CPU 版运行时的下载地址，应用不下载、不安装 GPU 后端。用户把 GPU 版 llama.cpp 作为运行时包导入（或直接放进 `{数据目录}/tools/llama.cpp/{rid}/`）后，下次启动即被探测到。
- `gpuLayers` 的优先级：模型 meta 显式写了就以它为准（写 `0` 即强制 CPU）；没写才走自动探测。
- macOS 上 GPU 加速优先 CoreML/Metal；不可用时自动回退 CPU，并在引擎详情标注。
- Linux 上 CUDA 需要用户自行安装驱动；应用只探测，不自动安装。
- Windows arm64 上部分引擎可能只有 CPU 版本，需在清单中标注 `runtimeKinds` 或包级 `runtime`。

---

## 8. 功能与模块映射

| 功能 | 主要页面/服务 | 关键约束 |
|---|---|---|
| 引擎与模型在线下载安装 | `EngineCenterPage`、`IModelCatalogClient`、`IDownloadService`、`IModelInstallService` | JSON 清单驱动；下载临时文件写 `{app-data}`，不写 `.tmp/`；安装原子化；校验哈希 |
| 多引擎支持 | `IEngineRegistry`、`IOcrEngine`、`EngineDescriptor` | VM 只依赖接口与语义枚举；不引用具体引擎 SDK 类型 |
| JSON 清单与下载源 | `ICatalogSourceProvider`、`IModelCatalogClient`、`CatalogDocument` | 清单可缓存、可覆盖源；替换下载源不改代码 |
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
    string EnginesManifest,
    string ModelsManifest,
    string? RuntimesManifest = null);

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
- JSON 清单校验失败时，引擎中心显示“清单不可用”，提供“重试 / 打开日志”动作。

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

- `Ai` 负责 JSON 清单获取、Schema 校验与 HTTP 下载；`IDownloadService` 内部封装 Downloader 5.10.1。
- `IDownloadService` 使用短生命周期客户端或工厂，确保代理/证书变更可生效（规范 §11）。
- 下载临时文件与断点信息写 `{app-data}/downloads/`，**不写 `.tmp/`**；`.tmp/` 只用于调试测试临时产物（规范 §3.1）。
- 代理凭证不进 `DownloadRequest` 或选项对象；认证头由 `ISecretStore` 取出后在服务层构造（规范 §3、§11）。
- `ExpectedRid` 用于拒绝下载与当前平台不匹配的包。
- 清单源由 `CatalogSource` 决定：默认远程清单；可通过 `AppSettings.CatalogSource` 指向本地清单；包地址由模型清单的 `packages[].urls` / `files[].urls` 决定（多地址按顺序回退）。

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
- 状态分两层：`BatchItemState` 表示生命周期（排队中 / 识别完成 / 识别失败 / 已取消 / 已跳过），`OcrProgress.Stage` 表示运行中的处理阶段（`Preparing` 优化图片 → `Orientation` 校正方向 → `Layout` 分析版面 → `Recognition` 正在识别 → `Postprocess` 校对结果 → `Finalizing` 生成结果），由引擎按实际处理顺序上报、经 `BatchProgress.Stage` 透传；`BatchTaskItemViewModel` 在 `Running` 时按阶段显示对应文案，引擎未上报阶段时回落到「识别中」，终态一律清空阶段。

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
| `EngineCenterPage` | `EngineCenterViewModel` | 引擎列表、模型状态、JSON 清单源状态、下载/安装/更新/卸载、离线包（模型包 / 运行时包）导入导出、平台可用性提示 | 页面 1 |
| `BatchPage` | `BatchViewModel` | 文件队列、批次参数、单任务覆盖、开始/取消/重试 | 页面 2 |
| `ResultPreviewPage` | `ResultPreviewViewModel` | 结果页列表、HTML 主预览（原生 WebView）、文本/版面/原文预览、警告展示、导出命令 | 页面 3 |
| `TaskLogPage` | `TaskLogViewModel` | 长任务日志、筛选、复制、清空 | 页面 5 |
| `SettingsPage` | `SettingsViewModel` | 语言、默认引擎、并发、代理、主题、存储目录、更新 | 页面 4 |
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

- 默认清单源为远程 `catalog.json`；设置页不再提供“清单源”输入框与“恢复默认”按钮，清单源覆盖仅通过 `AppSettings.CatalogSource` 配置。
- 清单源支持 `https://`、`http://`（仅开发）、本地文件路径；本地路径用于离线部署与企业内网。
- 下载源修改路径：模型清单 `packages[].urls` / `files[].urls`（绝对地址数组）。
- GitHub 资源加速：国内版 `downloads.enableGithubProxy: true` 时，解析后的领域描述里指向 `github.com`（含 `raw.githubusercontent.com` / `objects.githubusercontent.com` / `codeload.github.com`）的下载地址统一拼上 `downloads.githubProxy` 前缀，见 §17 配置说明；运行期不改写清单与缓存。
- 包下载顺序：按 `urls` 声明顺序依次尝试，每个失败地址写一条警告日志并切到下一个；全部失败后提示“检查代理 / 打开日志”。
- 分段下载按段写独立分片文件：并发被镜像限流时自动降为串行续传，失败时保留分片，换源后从断点继续；服务器忽略 Range（返回 200）时才退回单流。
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
| 取消 | 按“暂停”处理：`.part` / `.part.N` 与已下完的文件保留，仅清理 staging，下次安装从断点续传 |
| 清单解析失败 | 保留旧缓存，提示重试或打开日志 |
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

### 14.3 批次级引擎推理参数

任务队列的批次参数区提供「引擎推理参数」折叠面板（默认收起，由批次参数栏最右侧的「展开 ˅ / 收起 ˄」按钮切换），写入 `BatchOptions.EngineOptions`，随 `EffectiveOcrParameters.EngineOptions` 下发到引擎。面板**只渲染当前引擎需要调整的参数**，由 `EngineOptionCatalog.ForAdapter(adapter)` 声明（键名与 `{引擎}.meta.json` 字段一致）：

| 引擎（adapter） | 面板参数 | 说明 |
|---|---|---|
| llama.cpp 多模态（`paddleocr-vl-llamacpp` / `minicpm-ocr-llamacpp` / `xiaomi-ocr-llamacpp`） | `prompt`、`temperature`、`topP`、`topK`、`repeatPenalty`、`maxTokens`、`layoutThreshold` | 提示词与采样参数；`layoutThreshold` 为 PP-DocLayoutV3 置信度阈值（0.05–0.95），仅「保留版面结构」开启时生效。区域级开关（印章 / 图表）也只在这些引擎显示 |
| PP-OCR ONNX（`ppocr-onnx`） | `detBoxThreshold`、`layoutThreshold` | 文本框得分阈值与版面阈值；无采样参数，也不显示区域级开关 |

- 普通用户无需调整的参数（`minPixels` / `maxPixels` / `seed`、PP-OCR 的 `detLimitSideLen` / `detBinaryThreshold` / `detUnclipRatio` / `detMinSide` / `recImageHeight` / `recMaxWidth` / `maxBoxes`）不再出现在面板中，仍可通过模型目录的 `{引擎}.meta.json` 配置。
- 留空表示沿用引擎/模型默认；填写非法数值时该项忽略并记警告，不影响其余项。
- 参数面板提供「填入官方推荐值」按钮，对应 MiniCPM-OCR 官方部署文档的推荐采样参数：`temperature=0.01`、`top_p=0.001`、`top_k=1`、`repeat_penalty=1.0`、`max_tokens=2048`；这些值同时作为 MiniCPM 引擎的模型级默认值（按参数键填入当前引擎的面板）。
- 引擎侧由 `PaddleOcrVlRequest.ApplyOverrides`（llama.cpp）与 `PpOcrOptions.ApplyOverrides`（PP-OCR）统一应用并做区间钳制，`top_k` 仅在 > 0 时写入请求体（llama.cpp 语义：0 表示不限制）。

### 14.4 并发与取消

- 并发度来自配置 `MaxConcurrency`，默认 1，避免端侧资源争抢；原型并发下拉为 1 / 2 / 3。
- 批次级 `CancellationTokenSource`；取消后状态复位、临时输出清理、无残留输出（规范 §13）。
- 进度用 `IProgress<BatchProgress>`；库层不引用 `Dispatcher`。
- 集合更新回 UI 线程。
- 不同平台的并发上限可不同：macOS 与 Windows 允许 3，Linux 低配默认 1；由 `INativeDependencyProbe` 提供建议值。

### 14.5 原型中的批次参数栏

对应原型 `params-bar`，字段为：

| 字段 | 默认值 | 可选值 |
|---|---|---|
| 批次引擎 | 跟随应用默认 | 应用默认 / MiniCPM-OCR / Xiaomi-OCR-0 |
| 识别语言 | 自动检测 | 自动检测 / 中文（简体）/ English |
| 并发数 | 1 | 1 / 2 / 3 |
| 版面 | 保留版面结构（开） | 开 / 关 |
| 展开 / 收起 | 收起 | 按钮；展开后显示当前引擎的推理参数，收起时整块隐藏 |

---

## 15. 结果预览与导出设计

### 15.1 预览

预览遵循 `.ai/OCR 识别结果 AI 处理规范.md` §5：**同一条 IR、结构化 Markdown 为默认编辑源、HTML 只读由其渲染**。IR 层补齐了 `readingOrder` / `level` / `source` / `uncertain` / `items` 与 `List`/`Code`/`Header`/`Footer`/`Footnote` 块类型（`OcrModels.cs`），阅读顺序统一走 `OcrBlockOrdering`（`readingOrder` 优先，缺失的保持原序排最后，稳定 id 用原始下标）。

| 视图 | 规范 | 实现 |
|---|---|---|
| Markdown（结构化，默认） | §5.1.1 | `ResultMarkdownRenderer` 把 IR 按 §12 映射成 Markdown（标题 `level`、列表、管道表/内嵌 HTML 表、`$$` 公式、围栏代码），页眉页脚默认隐藏；图片块按 bbox 从页面原图裁图（最长边 1200 px、JPEG 85）到 `cache/crops/{task}_{time}/p{页}-{索引}.jpg` 并回填 `imagePath`，Markdown 输出 `![](文件名)`；按页编辑，失焦调用 `CommitMarkdown()` 解析回写 IR，能对应的块继承原 `bbox`/`confidence`/`readingOrder` 并置 `source=human`，`![](…)` 会按顺序还原成 Image 块并恢复裁图；视图默认左右分栏（左编辑、右渲染，中间细线分隔），右侧预览用 Markdown.Avalonia 12 `MarkdownScrollViewer`（`AssetPathRoot` 指向裁图目录，`MarkdownStyle.FluentTheme` + `SystemAccentColor` 链接色），字体族经 `Controls.axaml` 对齐 `FontFamilyUi`，选中色取 `AccentSoftStrong` |
| HTML（结构化，只读） | §5.1.2 | 整篇 Markdown 经 Markdig（`UseAdvancedExtensions`）转 HTML，套 `ResultHtmlRenderer.RenderShell` 的主题外壳；不提供编辑入口，脚本与事件属性在渲染后清洗 |
| 原图 + 框选 | §5.2 | 页面像素坐标直接落到 `Canvas`，外层 `Viewbox` 等比缩放保证 bbox 对齐；按块类型着色、低置信度红色虚线、`uncertain` 点线，点击框联动选中；位图来源显示原图，PDF 无渲染图时只显示框选并给出提示 |
| 纯文本 | §5.3 | 按 `readingOrder` 拼接，行号即原始块下标，当前块高亮 |
| 分块 | §5.3 / §5.4 | 每块展示类型/置信度/bbox/来源，文本框可编辑，失焦写回 IR 并置 `source=human`；表格与公式以源文本呈现并同样可编辑 |
| 原文 | — | IR 的 JSON 视图，便于对账 |

- 联动：`ResultPreviewViewModel.SelectBlock(id)` 统一入口，分块视图只更新选中态（不重建列表，避免输入框被替换）。HTML 只读视图由 Markdown 渲染、不含块级锚点，不参与选中高亮；联动在 Markdown / 原图 / 纯文本 / 分块之间生效。
- Markdown 编辑为**唯一结构化编辑面**：提交后统一走 `SavePageBlocks()` 写回 `IResultStore`，Markdown 与 HTML 同时重算，避免两套内容。
- 导出 Markdown 与预览 Markdown 同源（`ExportFormatter.FormatMarkdown` 复用 `ResultMarkdownRenderer`），HTML 预览与导出共用 `MarkdownHtmlRenderer` / `RenderShell`，保证快照一致。
- 低置信度阈值取规范建议值 `0.8`；`uncertain` 与低置信度在所有视图中都可见。
- 原生 WebView 由官方 `Avalonia.Controls.WebView` 提供的 `NativeWebView` 承载，平台映射：Windows → WebView2、macOS/iOS → WKWebView、Linux → WebKitGTK（缺 WPE 时）、Android → Android WebView。
- Windows 侧窗口是自绘圆角 + `Transparent` 的分层窗口，承载原生子窗口必须由应用清单（`app.manifest`）声明 supportedOS，否则 `NativeControlHost` 创建失败并终止进程；清单变更后需清 `obj/` 重建才会进 apphost。
- 组件不可用时（Windows 缺 WebView2 运行时、Linux 缺 WebKitGTK/WPE）隐藏 HTML 标签、给出横幅说明并回退文本预览，不允许抛未处理异常。
- 长列表必须虚拟化（规范 §17）；预览不触发重新识别，重跑走显式命令。
- 预览卡片、文本区、导出卡片使用统一圆角令牌；低置信度高亮使用 `WarnSoft` 令牌。

**结构化 JSON 优先**：部分 VLM（MiniCPM 系）即便提示词要求 Markdown，也会返回 `[{"type":"title_1","bbox":[x1,y1,x2,y2],"text":"..."}]` 这类带真实坐标的块数组。`PaddleOcrVlStructuredParser` 先尝试解析该形态（容忍外层包装字段、`bbox`/`box`/`x,y,width,height` 多种写法、`0–1` 归一化与像素两种坐标空间、可带 ```json 代码围栏），把 `type` 映射到 `OcrBlockKind`（title/heading → `Title` + `Level`，table/chart → `Table`，formula/equation → `Formula`，list、header/footer/footnote、image/seal、key_value 同理），按行（中心线接近为同行）→ 左到右排阅读顺序，缺坐标的块按原文顺序落到已定位区域下方。解析不出块时回落到下面的 Markdown 兜底，因此纯 Markdown 模型行为不变。

**MiniCPM 两阶段链路（按模型开关，MiniCPM 默认关闭）**：官方架构是 `PP-DocLayoutV3（版面）+ MiniCPM-OCR 1.0（区域识别）+ SDK（聚合）`。模型被定位为**区域级识别器**：输入「裁剪后的区域图 + 该区域类型对应的提示词」，只输出内容本身（纯文本 / HTML / LaTeX / JSON），**不输出 `kind`/`type`/`bbox`**——`type`（官方类别是 `Title`，不是 `heading`）与坐标由 PP-DocLayoutV3 给出，SDK 再写回结构化 JSON。官方提示词原文：`Text Recognition:`（Text/Paragraph/Title/Page）、`Recognition: Table in HTML format`（表格）、`Recognition: LaTeX`（公式）、`Text Recognition: LaTeX`（行内公式）、`Recognition:`（印章）、`Chart to Table:`（图表）。官方**没有版面检测提示词**，所以让模型输出 `{"kind":"heading","bbox":…}` 属于分布外请求，实测只会得到照抄的枚举字面量与假框（见 `PaddleOcrVlLayoutGuard`）。

两阶段执行（任务队列/单任务覆盖的「保留版面结构」开启且检测到 PP-DocLayoutV3 时启用；没有版面模型时保持整页识别）：

1. **版面阶段**：用版面提示词要求模型只输出 `[{"type":"title_1|text|table|...","bbox":[x1,y1,x2,y2]}]`（无正文、无代码围栏），`PaddleOcrVlStructuredParser.TryParseRegions` 解析出带真实坐标与类型的区域（复用同一套坐标归一/阅读顺序逻辑），过滤边长 < 8px 的噪声块，单页最多 64 个区域。
2. **区域识别阶段**：`PaddleOcrVlImage.CropAll` 只解码一次页面图，按区域外扩 6px 裁剪（夹到图像边界），再按 `OcrBlockKind` 选择官方提示词逐块识别；表格/图表结果由 `PaddleOcrVlOutputParser.ConvertTables` 统一归一（OTSL 与 HTML 两条来源都转成 Markdown 管道表格，见下），`Title` 保留层级、其余块按区域坐标写入 `OcrBlock`，`ReadingOrder` 沿用版面顺序。
3. **兜底**：版面阶段无区域、区域全部过小、逐区域全部识别失败时，自动回落到整页 `Text Recognition:` 单次识别（坐标转为估算版面）。

**OTSL 表格 → Markdown 管道表格**：PaddleOCR-VL 的表格提示词（`Table Recognition:`）按 OTSL（OmniDocBench Table Structure Language）输出——单元格标签 `<fcel>`（有内容）/ `<ecel>`（空）/ `<ched>`（列头）/ `<rhed>`（行头），合并标签 `<lcel>`（左合并）/ `<ucel>`（上合并）/ `<xcel>`（交叉合并），行分隔 `<nl>` 与 `<srow>`；部分模型还会用 `<otsl>…</otsl>` 容器或 otsl 代码围栏包裹整张表。`OtslTableConverter` 把它转成 Markdown 管道表格：容器标签与围栏先剥离（否则会作为正文残留在表格前后，并让 Markdown 解析器不把后续管道行当表格）、首行作表头并补 `| --- |` 分隔行、缺列补齐、合并位置的后续格输出空串（Markdown 没有合并单元格，内容留在起始格）、单元格内 `<br>` 压成空格、`|` 换成全角 `｜`、HTML 标签剥离。转换**自动执行、没有开关**，三条入口共用 `PaddleOcrVlOutputParser.ConvertTables`（先转 OTSL 再转 HTML，混排也能处理）：整页输出解析（含代码围栏包裹的 OTSL，容器行不产生正文块）、逐区域识别（`LlamaCppOcrEngine.NormalizeRegionText`）、结构化 JSON（`PaddleOcrVlStructuredParser` 里 `table` 类型的文本）。渲染端再做一层保护：`ResultMarkdownRenderer` 对表格块只保留管道行（块里混入 `<otsl>` 等非管道行时），保证 Markdown 视图与 `MarkdownHtmlRenderer`（Markdig GFM）都能渲染成真正的表格；`ResultHtmlRenderer.TryAppendTable` 与 `ExportFormatter` 同样按管道表处理。

开关：只有任务队列的「保留版面结构」（`OcrParameterOverride.PreserveLayout`）一个开关，批次与单任务覆盖都走同一字段；模型级细节在 `{引擎}.meta.json` 中用 `layoutScoreThreshold` / `maxRegionRequests` / `layoutMinRegionPixels` / `layoutMaxTokens` / `regionCropMargin` 调整。代价是每页 N+1 次请求，CPU 推理会明显变慢。

**PP-OCR 的版面接入**：PP-OCR 本身已完成整页文本检测，开启「保留版面结构」时只额外跑一次 PP-DocLayoutV3，把文本行按「中心点落入哪个区域」聚合为版面块（区域类型 → `OcrBlockKind`、层级、阅读顺序），未落入区域的文本行按原顺序补在末尾；不做逐区域重复检测。阈值 / 最小区域 / 最多区域分别由 `ppocr.meta.json` 的 `layoutScoreThreshold` / `layoutMinRegionPixels` / `layoutMaxRegions`（或批次 `layoutThreshold` 等引擎选项）控制；没有版面模型或检测失败时保持逐行文本输出。

**EXIF 方向（引擎内部，无界面开关）**：VLM 引擎在 `PaddleOcrVlImage.Prepare` 里可按 EXIF 方向转正（Skia 解码不会自动应用），由 `{引擎}.meta.json` 的 `autoRotate` 控制，默认关闭；批次/界面不再暴露该开关，EXIF 缺失或关闭时由下面的「方向分类」按像素内容兜底。`PageOrientationDetector` 的投影启发式只作为方向分类模型缺失时的回落（缩样灰度图比较水平/垂直投影离散度，判 90°，再用左右页边距决定是否再转 180°）。

**方向分类（PaddleOCR，恒开启）**：引擎层在**版面检测与识别之前**先跑 PaddleOCR 文档方向分类模型（`PP-LCNet_x1_0_doc_ori`，ONNX，4 类 0/90/180/270），把整页像素倒置 / 侧置的扫描件摆正后再检测与识别；PP-OCR、PaddleOCR-VL、llama.cpp 系引擎共用 `DocOrientationClassifier`，转正后的位图（PP-OCR）或 PNG（VLM）直接进入原流程，坐标随之落在转正后的坐标系。PP-OCR 在文本框检测前转正，VLM 在两阶段流水线的版面出框与逐区域识别之前转正。预处理按 PaddleX 约定：短边缩到 256 → 中心裁 224 → ImageNet 归一化。不同导出对「标签方向」的约定可能相反，实现不猜约定——先取最大类别，再把两种相反的纠偏方向各转一次，取转正后 `P(0)` 更高者，且 `P(0) ≥ 0.5` 才真正旋转；RGB / BGR 通道顺序只在首次判定后沿用。模型缺失、加载失败、判定为正向或置信度不足时不旋转，并回落到 `PageOrientationDetector` 的文字行投影启发式。该能力**对所有引擎恒开启**，没有批次开关（此前 `classifyOrientation` 选项与界面开关已移除）。

- 模型文件（可选附件，缺失时自动回落启发式）：`PP-LCNet_x1_0_doc_ori` 的 ONNX 导出（PaddleOCR / PaddleX 官方「文档方向分类」模型）
- 保存路径：`%LOCALAPPDATA%\Glyphix\models\orientation\doc_ori.onnx`（兼容 `PP-LCNet_x1_0_doc_ori.onnx` / `inference.onnx` / `model.onnx`，扁平或 `{模型}/{版本}` 子目录均可被递归发现）
- 大小：6,788,069 字节
- SHA-256：`af9a0a4f317ff0709ce752067807f819cb15d883f8ecad89f28df1c6ee2d9c92`
- 输入/输出：输入 `x [-1,3,224,224]`（mean `0.485/0.456/0.406`、std `0.229/0.224/0.225`）；输出 `fetch_name_0 [-1,4]`，类别即页面当前姿态。该导出的输出**已在图内做过 softmax**（四个值本身和为 1，如 `0.924/0.025/0.026/0.026`），实现按「取值都在 0–1 且和≈1」判定为概率、不再二次归一化，否则 softmax 会把 0.92 压成 0.45，`P(0) ≥ 0.5` 恒不成立、方向分类静默失效。

该模型同样**由人工下载**，放到上述路径即可；日志会打印「方向分类模型已加载」以及每页的预测角度与纠偏角度。

**PP-DocLayoutV3（ONNX 版面模型，可选附件）**：保留版面结构开启时，只要检测到版面模型就用它出框（真实坐标 + 官方类别），不再让 VLM 猜框；VLM 引擎在缺少版面模型时会记录一次警告并回落到整页识别。

- 下载地址：`https://huggingface.co/PaddlePaddle/PP-DocLayoutV3_onnx/resolve/main/inference.onnx`（镜像：`https://hf-mirror.com/PaddlePaddle/PP-DocLayoutV3_onnx/resolve/main/inference.onnx`）
- 保存路径：`%LOCALAPPDATA%\Glyphix\models\layout\PP-DocLayoutV3\layout.onnx`（保留 `inference.onnx` / `PP-DocLayoutV3.onnx` / `model.onnx` 也能被自动发现）
- 大小：130,502,049 字节
- SHA-256：`45bf71750b00739a41fc209f132eb104a4d6b5bb29483c9078164d8b87cf28ba`
- 输入/输出：输入 `1×3×800×800` RGB、仅 `/255`（mean=0/std=1）；输出 `logits`(Q×C) / `pred_boxes`(Q×4，归一化 cxcywh) / `order_logits`(Q×Q)；25 类标签 → `OcrBlockKind` 映射见 `PpDocLayoutLabels`（`doc_title`/`paragraph_title` → `Title` + 层级，`table`/`chart` → `Table`，`formula` → `Formula`，`seal`/`image` → `Image`，`header`/`footer`/`footnote` 等）。

该模型按 AGENTS.md 约定**由人工下载**（程序不自动拉取），下载后放到上述路径即可，日志会打印「版面模型已加载」与每页检出区域数。

**llama.cpp 启动参数**（官方 llamacpp_deploy.md）：`--jinja`、`--reasoning off`、`-c 8192`、`-np 1`、`--alias minicpm-ocr` 已由引擎固定下发；`--flash-attn on`（GPU）、`--no-mmproj-offload`（纯 CPU，配合 `gpuLayers=0`）、DSpark 草稿头等按运行时版本差异较大，通过 `extraArgs` 自行追加，避免旧版 llama.cpp 因未知参数启动失败。

**大段文本的结构化兜底**：VLM 只返回 Markdown/纯文本、不返回坐标时，`PaddleOcrVlOutputParser` 负责把文本切成 IR 块——标题层级、列表（`List` + `Items`）、代码围栏、表格、公式，整篇没有空行时按句末标点切段（续行以 `，`/`,` 等结尾时不切）。HTML 侧再按空行分段、段内保留换行、并把 `**粗体**`/`*斜体*`/`` `代码` `` 转成标签，避免「一大段文字无格式」。这类结果的 bbox 是按阅读顺序估算的整页宽条带，叠加视图会标注「估算版面」；只有一个整页块时不画框，直接提示原因。

**与规范的已知偏差（离线桌面形态）**：

- 公式不做 KaTeX 渲染（无 Web 资源、无脚本），以 LaTeX 源码等宽块呈现；表格在 HTML 视图中由 Markdig 渲染为真表格。
- Markdown 视图内的渲染预览是 Avalonia 原生控件（Markdown.Avalonia），与 HTML 视图（WebView + Markdig）是两条渲染路径：前者服务编辑时的即时反馈，后者是对外交付形态，两者都以同一份 `MarkdownContent` 为源。
- HTML 视图由 Markdown 经 Markdig 渲染，内嵌 HTML（复杂表格）会透传，因此渲染后清洗 `<script>`、`on*` 事件属性与脚本型 URL；不加载任何外部 HTML。
- Markdown 编辑回写依赖 `PaddleOcrVlOutputParser.Parse` 重建块：块数变化时多出的块使用解析器的估算位置，`bbox` 仅在能一一对应时保持不变。
- 图片块裁图是**预览时懒生成**的：只在打开结果页时按当前页补齐，缓存目录按「任务 + 完成时间」分类，不随结果持久化；导出 Markdown 默认写绝对路径，需要可移植的相对路径时再单独处理。
- HTML 只读视图没有可用的基址（WebView 加载的是 HTML 字符串），因此渲染时把裁图内联成 `data:` URI，单张上限 512 KB、总量 1.2 MB；超过 160 万字符的 HTML 直接跳过预览并提示（WebView2 的 `NavigateToString` 约 2 MB 上限，超限抛 E_INVALIDARG 会终止进程）。
- Markdown.Avalonia 12.0.2 的 `DefaultPathResolver` 未实现本地文件解析（抛 `NotImplementedException`），因此 `MarkdownScrollViewer.Plugins` 替换为 `LocalImagePathResolver`（按 `AssetPathRoot` 读取裁图，缺失时回退 1×1 PNG）。
- PDF 输入在编排层栅格化：`PdfPageRenderer`（PDFium/PDFtoImage）按页码范围把每页渲染成 PNG（默认 200 DPI），批量执行器逐页调用同一个引擎再合并成多页结果；页面图路径记入 `OcrPage.ImagePath`，原图视图与图片块裁图都按当前页取图，缓存落在 `{cache}/pdf/{文件名}-{时间戳}/` 并按同名文档清理旧目录。引擎适配器不感知 PDF。
- AI 后处理调用（§4）未接入，但 `source` / `uncertain` 字段与编辑回写通路已就绪。

### 15.2 导出

- 支持格式：`txt`、`json`、`csv`、`markdown`、`html`、`docx`、`xlsx`；PDF 作为可选，需评估依赖与字体嵌入后再纳入。
- Markdown 导出复用 `ResultMarkdownRenderer`（与预览逐字符一致），HTML 导出复用 `MarkdownHtmlRenderer`（裁图内联为 `data:` URI，单文件可离线分发）。
- `docx` / `xlsx` 由 `DocxExporter` / `XlsxExporter` 生成最小 OOXML 包（`System.IO.Compression` 直接写 Zip），不引入 Office 组件或第三方文档库：docx 映射标题/段落/列表/表格/图片与坐标置信度说明行；xlsx 把表格块按行列写入独立工作表（`Table 1..N`，首行加粗、冻结首行、纯数字写成数值单元格），非表格块进 `Blocks` 清单表，表格原文不再出现在任何单元格里。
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

**全局应用配置（`appconfig.json`）**：源码里按版本分成 `appconfig.cn.json` / `appconfig.intl.json`，构建时由 csproj 二选一嵌入程序集（LogicalName 固定为 `Glyphix.Desktop.appconfig.json`），产物中不再有独立配置文件。它与用户级 `settings.json` 分离：只读、不含用户偏好，改链接需改源码后重新构建。

```json
{
  // 外部链接：留空则界面不显示对应入口
  "links": {
    "officialWebsite": "https://example.com",
    "github": "https://github.com/example/project",
    "updateManifest": "https://example.com/apps/glyphix/update.json",
    "modelPackages": "https://example.com/models",
    "usageDocs": "https://example.com/docs",
    "videoTutorial": "https://example.com/video",
    "devTutorial": "https://example.com/dev",
    "donation": "https://example.com/donate",
    "kofi": "https://ko-fi.com/example",
    "buyMeACoffee": "https://www.buymeacoffee.com/example"
  },
  // 界面功能开关
  "features": {
    "enableInstall": true,
    "enableAi": false
  },
  // 下载设置
  "downloads": {
    "enableGithubProxy": true,
    "githubProxy": "https://gh-proxy.org/"
  }
}
```

- `links.officialWebsite`：关于页品牌卡右侧的「官方网站」地球图标；国内版与国际版各写各的域名。
- `links.github`：关于页品牌卡右侧的 GitHub 图标（实心 mark 路径），指向源码仓库；为空则不显示图标。
- `links.updateManifest`：设置页「立即检查」与启动检查读取的版本清单地址（见 §6.11）；为空时提示「未配置更新地址」，不发起请求。国内版暂用 `https://www.xkpro.top/apps/glyphix/update.json`，国际版可在部署后换成自己的域名。
- `links.modelPackages`：引擎中心提示条里「模型包下载地址列表」短语点击后打开的页面；只接受 http/https 地址（可省略 `https://`），为空或非法时同一短语按普通文案展示（不可点）。
- `links.usageDocs` / `links.videoTutorial` / `links.devTutorial`：关于页「资源链接」卡片里的使用文档、视频教程、开发教程；每项只在配置了合法地址时出现，三项全空则整块卡片隐藏。
- `links.donation` / `links.kofi` / `links.buyMeACoffee`：关于页「赞赏」卡片里的捐助项目、Ko-fi、Buy Me a Coffee 入口，同样按「配置了才显示」。国际版的 Ko-fi / Buy Me a Coffee 用官方品牌按钮图（`.res/ko-fi-w500.png`、`.res/bmc-button-w500.png`，仅 intl 构建嵌入）展示，整图可点、右上角带「打开」角标；图片缺失时退化为文本链接。
- 国内版的微信 / 支付宝赞赏码不在此配置——它们是 cn 构建内嵌的图片资源（见本节末「构建版本差异」），intl 构建里不存在。
- `features.enableInstall`：启用安装与下载，**默认 true**；置为 false 时隐藏安装/更新/取消下载入口，只保留导入离线包与导出。
- `features.enableAi`：启用校对（在线模型接入 + AI 校对），**默认 false**。关闭时不显示「在线模型」导航页与任务级 AI 开关、不出现 AI 未配置提示条，运行时注册 `NullAiPostProcessor` 且批次选项强制 `Enabled=false`，全链路不发起在线请求。
- `downloads.enableGithubProxy`：GitHub 资源加速，**国内版默认 true、国际版默认 false**。开启时清单里指向 GitHub 的下载地址（共享运行时包、运行库、GitHub 上的模型包/附属文件）在解析后统一改写为 `{前缀}{原地址}`，形如 `https://gh-proxy.org/https://github.com/...`；Hugging Face 与 hf-mirror 等非 GitHub 地址不受影响。改写只发生在内存里的领域对象（`GithubProxy.Apply`），清单文件与缓存保持原样，因此关闭开关即恢复直连。前缀拼接在镜像过滤之后执行，已带同一前缀的地址不重复拼接。
- `downloads.githubProxy`：加速前缀，只接受 http/https 绝对地址（可省略 `https://`），统一补结尾 `/`；留空或非法时回退默认值 `https://gh-proxy.org/`。开关关闭时该字段无效果。
- 嵌入资源缺失、JSON 损坏、解析失败一律整份回退空配置并记一条警告日志，不阻断启动；解析允许 `//` 注释与尾逗号。
- 关于页「赞赏」：国内版显示微信 / 支付宝赞赏码（图片仅 cn 构建内嵌），码下方用品牌色标注渠道（微信 `#07C160`、支付宝 `#1677FF`）；国际版显示 Ko-fi / Buy Me a Coffee 官方品牌按钮图（整图可点）。
- 视觉与交互：提示条正文自动换行，第二行由「前导文案 + 链接 + 尾句」在同一 `WrapPanel` 内排布，窗口变窄时整体换行；点击用系统默认浏览器打开，失败给轻提示（`Toast.OpenLinkFailed`）。所有外链按钮统一带「打开」图标。

**构建版本差异（cn / intl）**：`-p:GlyphixEdition=cn|intl` 只决定编译期常量与打包内容，运行期逻辑同一套。

- `AppEdition` 暴露 `Name` / `StripMirrorSources` / `IsChina` / `DefaultLanguage`，界面文案与分支（下载源提示、镜像过滤、默认语言）按它决定。
- 地区专属资源用「条件打包」而非运行时判断：cn 构建把 `.res/wxpay.png`、`.res/alipay.png` 以 `EmbeddedResource` + `LogicalName=Glyphix.Desktop.Assets.Donate.*` 嵌入；intl 构建不含这两个文件，`AboutViewModel` 读取不到资源即返回 null，赞赏码区域自动隐藏。
- 地址类差异走「按版本命名的配置文件」：源码里维护 `appconfig.cn.json` / `appconfig.intl.json`，csproj 按 `$(GlyphixEdition)` 只嵌入其中一份（`LogicalName=Glyphix.Desktop.appconfig.json`）。两个版本的链接互不串味，产物里也不会混入另一版本的地址；改链接 = 改对应文件后重新构建。
- 界面开关（`features.enableInstall` / `features.enableAi`）同样放在这两个文件里，可以按版本单独收敛。
- 下载源策略（`downloads.enableGithubProxy` / `downloads.githubProxy`）也按版本配置：国内版开 GitHub 加速前缀，国际版直连。
- 新增地区差异时按同一模式处理：**图片/文件走条件打包，地址/开关走按版本命名的 appconfig**。

---

## 18. 错误处理与用户反馈

| 通道 | 本应用用途 |
|---|---|
| 轻提示/横幅 | 下载失败、安装失败、导出失败、代理认证失败、平台能力不可用、清单源不可用；失败类可手动关闭，同文案合并计数 |
| 任务日志面板 | 批量任务逐项过程、下载/校验/安装阶段、清单源切换；每条带等级与样式类，可复制 |
| 调试日志 | 引擎异常、HTTP 状态、文件校验详情、平台探测结果、JSON Schema 错误；需要用户回传时落 `IAppPaths.LogDirectory` |

- `catch` 必须收窄；禁止裸 `catch {}`（规范 §14）。
- 用户可见文案必须是本地化键，不直接展示 `ex.Message`。
- 顶层兜底存在：未处理异常写日志，避免静默退出。
- 下载/安装失败提供动作：重试、打开日志目录、去代理设置。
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
- **清单刷新**：启动时优先缓存，后台刷新；清单与清单文件串行拉取，不并发轰炸。

---

## 22. 测试与验证

### 22.1 正式测试范围

`tests/Glyphix.Tests` 只引用 `Core` / `Media` / `Ai` / `Platform` 的纯逻辑，不引用 UI（规范 §18）。

必须覆盖：

- `ParameterMergeService` 合并优先级与可空覆盖。
- `ExportFormatter` 各格式输出、转义、空结果、多页合并。
- `FileNameSanitizer` 按平台处理非法字符与保留名。
- `VersionComparer` 模型版本比较与更新判定。
- JSON 清单解析：Schema 校验、绝对 URL 校验、缺字段容错、RID 过滤。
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
| JSON 清单源配置覆盖 | 必测 | 必测 | 必测 | 必测 | 必测 | 必测 |
| 下载/安装/取消 | 必测 | 必测 | 必测 | 必测 | 必测 | 必测 |
| 批量识别与导出 | 必测 | 必测 | 必测 | 必测 | 必测 | 必测 |
| 深浅色主题与圆角 | 必测 | 必测 | 必测 | 必测 | 必测 | 必测 |
| 高 DPI（150%/200%） | 必测 | 必测 | 必测 | 必测 | 必测 | 必测 |

### 22.3 人工验证清单

- 下载中断/恢复/取消/哈希失败/RID 不匹配。
- JSON 清单源改本地路径可离线安装；清单文件损坏时回退缓存或内置清单；Schema 错误提示可行动。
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
- `SettingsPage`：语言、主题、默认引擎、并发、代理表单、存储目录、更新开关。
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
17. JSON 清单可切换源、Schema 校验、缓存失效策略手测通过。
18. 深浅色主题、圆角令牌与高 DPI 无布局破损。
19. 工程基线版本一致：.NET 10 SDK 10.0.100、Avalonia 12.1.4、CommunityToolkit.Mvvm 8.4.2、SkiaSharp 4.154.0、Downloader 5.10.1。
20. `.tmp/` 已清理，`git status` 干净；构建输出到 `.tmp/out`。

---

## 25. 待确认项

1. macOS 标题栏是否接受“系统红绿灯 + 自绘内容”方案；原型为全自绘三按钮。
2. Linux Wayland 下是否强制回退系统装饰；需要目标发行版清单后验证。
3. 托盘在 Linux 各桌面环境的支持范围；无托盘时的关闭行为是否需要设置项。
4. ~~首批引擎的分发策略~~（已定：安装包不含模型与运行时，全部按需安装或导入）。
5. 导出格式是否必须包含 PDF；若包含，字体嵌入与依赖方案需单独评审。
6. 代理是否支持 PAC/自动脚本；Linux 下 GNOME/KDE 代理设置的读取优先级。
7. 秘钥存储不可用时是否允许“记住密码”勾选（仅会话有效）。
8. 批量任务最大文件数与单文件大小上限。
9. 结果预览是否需要版面坐标可视化叠加；若需要，自绘控件按规范 §15 设计。
10. 更新机制：macOS 是否使用 Sparkle；Linux 是否提供 Flatpak。
11. JSON 清单是否启用签名校验。
12. 圆角令牌是否需要在浅色主题下使用不同值；当前建议深浅色共用同一圆角尺度。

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
- 导航项：批量任务（计数 5）/ 引擎中心 / 任务日志 / 设置，计数徽标贴右侧对齐；启动默认落在首项（批量任务）。结果预览已并入任务队列，通过行内“查看结果”以独立窗口打开。
- 选中项：`AccentSoft` 背景 + 强调色文字 + 强调色图标，圆角 `RadiusButton`。
- 底部：模型目录提示 + 版本号 `v1.0.0`。

### A.3 页面 1：引擎中心

- 页头：标题“引擎中心” + 描述 + 右侧“打开模型目录 / 导入离线包 / 刷新目录”按钮；离线包按包内清单自动区分模型包与运行时包，也可直接拖入窗口。
- 左右两栏：左 300px 引擎列表，右详情区。
- 引擎卡片：名称、状态徽章（已安装 / 可更新 / 未安装 / 平台不支持）、版本与来源、能力 chips；卡片圆角 `RadiusCard`。
- 详情区：引擎概览卡片（推理后端 / 平均耗时 / 支持语言 / 磁盘占用 四宫格）+ 共享运行时区块 + 模型包表格（模型 / 语言 / 大小 / 状态 / 进度 / 操作）+ 下载源提示条。
- 共享运行时区块：标题右侧“导入运行时包”；行内操作 = 安装运行时（下载，仅允许在线安装时显示）、取消、导出运行时包（上传图标，仅已安装）、移除。
- 提示条文案按构建版本与部署开关区分：允许在线安装时说明模型与运行时的实际来源——国内版「优先从国内镜像（`hf-mirror.com`）下载、不可用时回落 Hugging Face / GitHub」，国际版「从 Hugging Face / GitHub 下载」，两者都提离线包导入；`enableInstall: false` 时只说明导入离线包，不提供安装与下载入口。
- 模型包表格：4 行，分别为已安装、已安装、下载中（62%）、未安装。
- 操作按钮：卸载（垃圾桶图标）、取消下载（停止图标）、安装（下载图标）、导出模型包（上传图标，仅已安装）。
- 平台不支持时：状态徽章为“平台不支持”，操作按钮禁用并附 ToolTip。
- 清单源不可用时：顶部横幅提示“使用缓存清单 / 重试 / 打开日志”。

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
- 仅两段结构：顶部 44px 标签栏 + 下方主体预览区，窗口不再保留页头、结果列表与右侧信息栏。
- 标签栏：左侧视图标签（Markdown/HTML/原图/文本/分块/原文，`BgSunken` 胶囊容器），右侧依次为复制图标按钮、导出选项按钮、导出格式下拉、导出图标按钮、最小化、关闭；标签栏空白处可拖动窗口。
- 导出：格式下拉只选择并记住（写入 `lastExportFormat`），不再选中即导出；点导出图标才按当前格式与选项弹出保存对话框。
- 复制：只显示图标，文案放在 Tooltip。
- 导出选项：按钮弹出浮层（包含坐标 / 包含置信度 / 合并多页 + 恢复默认），三项均为「标签在左、开关在右」的 `ToggleSwitch`（不用 CheckBox），改选项不触发导出；选项持久化到设置，偏离默认值时按钮右上角显示小圆点，ToolTip 汇总当前状态。
- 提示：预览窗口使用独立 toast 通道，复制/导出等提示只在预览窗口内弹出，主窗口不重复显示。
- 主体：单一预览卡片（圆角 `RadiusCard`），HTML 为默认项，整篇文档交给平台原生 WebView 渲染（卡片式分页、标题层级、列表、表格转真表格、公式等宽块、低置信度与 uncertain 标记）；原图为页面图 + 框选叠加；分块视图可编辑回写；原生 WebView 缺失时在卡片顶部常驻一条提示条。
- 窗口关系：预览窗口不设 `Owner`、不用 `ShowDialog`，打开时按主窗口位置居中；主窗口最小化不会连带隐藏预览窗口，预览窗口最小化后主窗口仍可正常拖动（主窗口不再有 `OverlayScrim` 遮罩）。
- HTML 视图正文不再重复文档头（预览窗标题栏已显示文件名），导出 HTML 仍保留标题。

### A.6 页面 4：设置

- 页头：标题 + 描述。
- 四张卡片：常规 / 代理 / 存储 / 更新；卡片圆角 `RadiusCard`。
- 常规：界面语言（简体中文/English/日本語分段）、主题（跟随系统/浅色/深色）、默认引擎（下拉）、默认识别语言（下拉）、并发任务数（下拉）。
- 语言默认：没选过时跟随构建默认（cn 中文 / intl 英文）；`settings.json` 记录 `buildEdition`，换发行包后首次启动把 `language` 置空、回到新版本默认，同一版本内的选择保留。
- 代理：只有手动 HTTP 代理一种模式（「使用代理」开关，默认关闭即直连）。主机与端口分两栏填写：主机可填 IP、域名，也兼容直接粘贴 `http://host:port` 或 `host:port`（端口始终以端口栏为准），无需 `http://` 前缀；不读取系统代理与环境变量。说明文字（`Settings.Proxy.Notice`）紧贴输入项，中文原文为「仅对填写的 HTTP 代理生效。请分别在左侧填 IP 地址（如 127.0.0.1），右侧填端口号（如 7890），无需输入 http://。」；开关打开但主机/端口缺失或非法时本次直连，并在说明下方给出校验错误。代理作用于模型清单/权重下载与在线校对请求。
- 存储：模型目录、日志目录（打开按钮）、默认导出格式（下拉）。
- 清单源：界面不再提供输入框与“恢复默认”按钮，当前源仅通过顶部横幅状态与任务日志反映。
- 更新：启动时检查更新开关、当前版本、立即检查按钮；发现新版本时多一个「下载新版本」按钮（打开清单 `downloadUrl`）。状态条只在有结果时出现（未配置清单 / 失败 / 已是最新 / 发现新版本），不再显示「更新机制尚未接入」。

### A.7 页面 5：任务日志

- 页头：标题 + 描述 + 右侧“清空 / 打开日志目录”按钮。
- 卡片：标题“会话日志” + 等级筛选段（全部/成功/警告/错误）。
- 日志行：时间 / 等级（信息/成功/警告/错误，带颜色）/ 消息（等宽字体，关键值加粗）。
- 示例日志覆盖：启动、平台探测、引擎加载、JSON 清单缓存/刷新、清单源切换、模型目录、下载开始/代理/断点续传/哈希校验/活动版本切换、批次开始、单项成功、参数覆盖、失败（错误码 OCR_4102）、回退、进度。

### A.8 浮层：单任务参数覆盖

- 成对 class：`overlay` + `modal`，默认 `opacity:0`，`.visible` 时淡入；模态内容圆角 `RadiusDialog=16px`。
- 标题“单任务参数覆盖” + 描述“未填写的项沿用批次参数”。
- 表单：文件（只读）、引擎（继承批次/MiniCPM-OCR/Xiaomi-OCR-0）、语言（继承批次/中文/English）、页码范围、版面开关。
- 底部提示条显示“最终生效参数”预览。
- 底部按钮：取消 / 应用覆盖。

### A.9 交互行为

- 侧栏导航切换页面；引擎卡片点选切换详情；开关点击切换；格式 chips 单选；分段控件单选；结果列表点选切换。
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
| 5 | 设置 · 清单源 | 原型未提供 | 移除清单源输入与恢复默认（改为配置覆盖） | JSON 清单仍支持替换下载源 | 已移除 |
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
| 下载源硬编码在代码 | 换源需发版 | JSON 清单 `packages[].urls` / `files[].urls` |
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
| 更新 | 自更新（zip） | Sparkle | AppImage / 包管理器 |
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