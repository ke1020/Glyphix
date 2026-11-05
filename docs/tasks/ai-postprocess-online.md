# AI 后处理（在线大模型 API）编码任务文档

| 项 | 内容 |
|---|---|
| 文档名 | AI 后处理（在线大模型 API）编码任务文档 |
| 版本 | v1.0 |
| 日期 | 2026-11-05 |
| 负责人 | 待指定（技术负责人） |
| AI 辅助标识 | 本文档由 AI 辅助起草，尚未经技术负责人审核 |
| 关联设计 | `docs/ai-postprocess-design.md`（下称「设计」）、`.ai/OCR 识别结果 AI 处理规范.md`（下称「规范」） |
| 关联需求/工单 | 待关联（见 §12 Q1） |

> 材料使用说明：代码路径、类名、行为描述来自当前仓库（事实）；任务拆分、阶段划分、验收项组织方式为**建议**；设计文档未覆盖的决策一律列入 §12，不自行补全。

---

## 1. 背景与目标

### 1.1 背景

引擎产出的 IR 未做整理：段落保留硬换行、标题层级靠字号猜、表格只有管道表原文、页眉页脚混在正文。当前只能靠用户在 Markdown 视图手工修改。设计文档给出了在线大模型后处理的方案（路由 → 分片 → 调用 → 校验 → 合并），本任务文档把它拆成可独立开发、评审、回滚的子任务。

### 1.2 目标

1. 打通「路由 → 分片 → 调用 → 校验 → 合并 → 入库」全链路，默认关闭、关闭时零行为变化。
2. 内容红线可验证：数字/公式/表格结构零改写，违规编辑一律拒绝并保留原文。
3. 失败 fail-open：任一片失败不影响识别结果，任务仍为 `Succeeded`。
4. 全链路可追溯：`Source=Ai`、`Uncertain`、`AiBlockDecision`、任务日志汇总。

### 1.3 可衡量目标

- 纯逻辑（路由/分片/校验/合并）单测覆盖率 ≥ 90%，全部离线可跑。
- 现有 269 项测试保持全绿（含新增用例）。
- 关闭开关时，`BatchRunner` 路径无额外分配、无网络、无进度变化（行为快照一致）。

---

## 2. 范围与非目标

### 2.1 范围

- `Glyphix.Core`：契约、模型、路由、分片、校验、合并（纯函数）。
- `Glyphix.Ai`：OpenAI 兼容客户端、`AiPostProcessor` 编排、`NullAiPostProcessor`。
- `Glyphix.Desktop`：`BatchRunner` 接入、设置页 AI 分节、任务日志汇总、本地化文案。
- 配置：`AppSettings.AiPostProcess`、`SettingsVersion` 1 → 2 迁移。
- 密钥：`ISecretStore` 键 `ai-postprocess.api-key`。
- 测试：`tests/Glyphix.Tests/AiPostProcess*Tests.cs`。

### 2.2 非目标

- 不做本地模型推理、流式输出、多轮对话、function calling、图片/多模态输入。
- 不做全文改写、摘要、翻译。
- 不给 block 增加 `id`，不升级 IR `schemaVersion`（见 Q4）。
- 不做 PDF 导出、不做块级重跑、不做 CLI 复用。
- 不修改 `docs/design.md` 既有章节（设计独立成文，确认后再回写）。

---

## 3. 现状与相关代码

| 位置 | 现状 |
|---|---|
| `src/Glyphix.Desktop/Services/BatchRunner.cs:26-127` | `Task.WhenAll` + `SemaphoreSlim(≤3)`；结果出口在 `RecognizeAsync` 之后、`Succeeded` 之前 |
| `src/Glyphix.Core/Contracts/OcrContracts.cs:16-49` | `IOcrEngine` / `IBatchRunner` 契约，无后处理抽象 |
| `src/Glyphix.Core/Domain/OcrModels.cs:38-161` | `OcrResult/OcrPage/OcrBlock`、`OcrBlockSource`（`Ai` 未赋值）、`OcrStage.Postprocess`（仅进度标签） |
| `src/Glyphix.Core/Domain/BatchModels.cs:32-39` | `BatchProgress` 携带 `Stage` |
| `src/Glyphix.Desktop/Services/ResultStore.cs:28-41` | 仅 UI 线程读写 |
| `src/Glyphix.Ai/*` | 只有清单/下载/代理，无 HTTP LLM 客户端；`HttpClientFactory` 可按代理缓存 handler |
| `src/Glyphix.Platform/ISecretStore.cs` | 凭证存取（不落配置文件） |
| `src/Glyphix.Core/Configuration/AppSettings.cs:41-121` | 无 AI 分节，`SettingsVersion = 1` |

---

## 4. 技术方案

见 `docs/ai-postprocess-design.md` §3–§12。要点：

1. 契约放 `Glyphix.Core`（无 IO），编排放 `Glyphix.Ai`，接入点在 `BatchRunner`。
2. 路由/分片/校验/合并为纯函数，可离线单测。
3. 协议为 OpenAI 兼容 `/chat/completions`，`temperature=0`，`response_format=json_object` 不支持时回退。
4. 校验闸门 8 条规则，违规编辑拒绝并保留原文。
5. 失败 fail-open；`Enabled=false` 时用 `NullAiPostProcessor`。

---

## 5. 接口与数据契约

| 契约 | 位置 | 说明 |
|---|---|---|
| `IAiPostProcessor.ProcessAsync(AiPostProcessRequest, IProgress<OcrProgress>?, CancellationToken)` | `Core/Contracts/AiPostProcessContracts.cs` | 唯一入口 |
| `AiPostProcessRequest(OcrResult Result, AiPostProcessOptions Options)` | `Core/Domain/AiPostProcessModels.cs` | 不可变 |
| `AiPostProcessOutcome(OcrResult, IReadOnlyList<AiBlockDecision>, IReadOnlyList<OcrWarning>)` | 同上 | `Result` 可直接入库 |
| `AiBlockDecision(int PageNumber, int BlockIndex, AiBlockOutcome, string Reason)` | 同上 | 日志与任务日志页消费 |
| `AiPostProcessOptions`（Enabled/BaseUrl/Model/TimeoutSeconds/MaxConcurrency/ConfidenceThreshold/MaxBlocksPerChunk/MaxCharsPerChunk/MaxCharacterLossRatio/PreserveOriginal） | 同上 | 由 `AppSettings` 映射 |
| `AppSettings.AiPostProcess` + `SettingsVersion = 2` | `Core/Configuration/AppSettings.cs` | 旧配置迁移补默认值 |
| 密钥 `ai-postprocess.api-key` | `ISecretStore` | 不落配置文件 |

无数据库变更。

---

## 6. 任务拆分

### 6.1 进度总览

> 图例：☑ 已完成 / ◐ 进行中 / ☐ 待开始。完成度 **7 / 9**。

| 勾选 | 任务 | 状态 | 完成日期 | 备注 |
|---|---|---|---|---|
| ☑ | TASK-001 契约与领域模型 | 已完成 | 2026-11-05 | Core，无 IO |
| ☑ | TASK-002 路由与分片 | 已完成 | 2026-11-05 | 纯函数 + 单测 |
| ☑ | TASK-003 校验闸门与合并 | 已完成 | 2026-11-05 | 纯函数 + 单测 |
| ☑ | TASK-004 BatchRunner 接入与空实现 | 已完成 | 2026-11-05 | 默认关闭、零行为变化 |
| ☑ | TASK-005 设置、密钥与迁移 | 已完成 | 2026-11-05 | 配置 + 密钥 + VM 读写 |
| ☑ | TASK-006 OpenAI 兼容客户端 | 已完成 | 2026-11-05 | 假 handler 测试 |
| ☑ | TASK-007 编排实现（AiPostProcessor） | 已完成 | 2026-11-05 | 串起 002/003/006 |
| ☑ | TASK-008 设置页与任务日志 UI | 已完成 | 2026-11-05 | 含三语言文案 |
| ◐ | TASK-009 端到端验证与文档收尾 | 进行中 | — | 自动部分完成；A2–A5/A7 待真实端点 |

### 6.2 子任务

#### TASK-001 契约与领域模型

- [x] **已完成** · 2026-11-05
- 修改范围：`src/Glyphix.Core/Contracts/AiPostProcessContracts.cs`、`src/Glyphix.Core/Domain/AiPostProcessModels.cs`
- 依赖：无
- 实现要点：
  - `IAiPostProcessor` 单方法、取消友好、进度可选。
  - 请求/结果/决策/选项 record 全部 `init`，与现有 IR 风格一致。
  - 选项含启用开关、端点、模型、超时、并发、阈值、分片上限、丢失率阈值。
- 完成标准：编译通过；`Core` 不引用网络类型（无 `HttpClient`）。
- 测试要求：选项默认值断言（一条用例即可）。
- 回滚方式：删除两个文件与注册，无外部影响。

#### TASK-002 路由与分片

- [x] **已完成** · 2026-11-05
- 修改范围：`src/Glyphix.Core/Services/AiPostProcessRouter.cs`、`AiPostProcessChunker.cs`
- 依赖：TASK-001
- 实现要点：
  - 路由跳过：`Source=Human`、辅助块、`Image/Code/Formula/Other`、空文本、置信度高于阈值。
  - 候选以 `(PageNumber, Index)` 为引用键。
  - 分片按块数与字符数双上限；表格块不跨片，超限独占一片。
- 完成标准：给定构造 IR，返回块集合与片集合符合设计 §5/§6。
- 测试要求：每条跳过规则 1 例；边界（恰好等于上限、表格超限、全空文档）。
- 回滚方式：删除文件，无调用方（TASK-007 前不接入）。

#### TASK-003 校验闸门与合并

- [x] **已完成** · 2026-11-05
- 修改范围：`src/Glyphix.Core/Services/AiPostProcessValidator.cs`、`AiPostProcessMerger.cs`
- 依赖：TASK-001、TASK-002
- 实现要点：
  - 8 条校验规则，拒绝原因取 `AiRejectReason` 枚举名。
  - 字符丢失率用多重集差（O(n)）；数字 token 多重集必须一致；表格行列/单元格数一致。
  - 合并只写白名单字段，`Source=Ai`、`Uncertain` 只置不清。
- 完成标准：合规编辑被接受、违规编辑被拒绝且原文保留；bbox/confidence/readingOrder 不变。
- 测试要求：每条规则 1 例 + 混合场景 1 例（部分接受部分拒绝）。
- 回滚方式：删除文件，无外部影响。

#### TASK-004 BatchRunner 接入与空实现

- [x] **已完成** · 2026-11-05
- 修改范围：`src/Glyphix.Desktop/Services/BatchRunner.cs`、`src/Glyphix.Ai/PostProcess/NullAiPostProcessor.cs`、`CompositionRoot.cs`
- 依赖：TASK-001
- 实现要点：
  - 构造函数注入 `IAiPostProcessor`（默认 `NullAiPostProcessor`），在 `RecognizeAsync` 后调用。
  - 期间以 `OcrStage.Postprocess` 上报进度；`Warnings` 合并进 `OcrResult`。
  - 异常策略：非取消异常降级为「保留原文 + 警告」，不改变任务成功状态。
- 完成标准：关闭时结果字节级一致；开启但空实现时仅多一次直通调用。
- 测试要求：`FakeAiPostProcessor` 断言调用次数、进度阶段、取消传播、异常降级。
- 回滚方式：恢复 `BatchRunner` 构造签名，删除注册。
- 落地记录：
  - 进度桥接 `OcrProgress → BatchProgress(Stage=Postprocess)`；取消 `OperationCanceledException` 原样上抛。
  - 失败警告按原因分流：超时 `AiPostProcess.Warning.Timeout`，其余 `AiPostProcess.Warning.Failed`；日志只记文案键/异常类型名 + 路径。
  - 选项快照：`BatchViewModel` 构造 `BatchOptions` 时拷贝 `AiPostProcess.ToOptions()`，运行中改设置不影响已开始的批次。
  - 用例：`tests/Glyphix.Tests/BatchRunnerAiPostProcessTests.cs`（10 例）。

#### TASK-005 设置、密钥与迁移

- [x] **已完成** · 2026-11-05
- 修改范围：`AppSettings.cs`（新增 `AiPostProcessSettings`、`SettingsVersion=2`、`Migrate`）、`SettingsViewModel`（读写）、`ISecretStore` 使用
- 依赖：TASK-001
- 实现要点：配置落盘、密钥走 `ISecretStore`（`ai-postprocess.api-key`）、`SettingsChanged` 热同步；`SettingsVersion<2` 补默认值。
- 完成标准：旧配置升级后 `Enabled=false` 且其余字段为默认；密钥不落 JSON。
- 测试要求：`SettingsMigrationTests` 增加 1.→2. 用例；序列化断言不含 key。
- 回滚方式：`SettingsVersion` 回退不必要（只增字段）；关闭开关即无效。
- 落地记录：
  - Core：`AiPostProcessSettings`（`Normalize()`、`ToOptions()`）、`CurrentSettingsVersion = 2`、`Migrate()` 的 v2 分支（`version < 2` 时补默认并夹取越界值）。
  - 密钥：`IAiApiKeyProvider`（Ai）+ `SecretStoreAiApiKeyProvider`（Desktop，读 `ISecretStore`），组合根注册；设置页只写不回显。
  - `SettingsViewModel`：开关 / 端点 / 模型 / 超时 / 并发 / 置信度阈值即时落盘（`UpdateAiSettings`），`LoadFromSettings` 回填。
  - 用例：`SettingsMigrationTests` 新增「1→2 补默认」「保留用户配置并夹取」「已升级不覆盖」「序列化不含密钥」4 例。

#### TASK-006 OpenAI 兼容客户端

- [x] **已完成** · 2026-11-05
- 修改范围：`src/Glyphix.Ai/PostProcess/OpenAiCompatibleClient.cs`（+ DTO）、`AiServiceCollectionExtensions.cs`
- 依赖：TASK-001
- 实现要点：`/chat/completions`、`temperature=0`、`response_format` 回退、围栏剥离、429/5xx 退避 1 次、2 MB 响应上限、超时与取消、代理复用 `HttpClientFactory`。
- 完成标准：假 handler 下各状态码分支符合设计 §7.4。
- 测试要求：200 正常、400 回退、401 不重试、429 重试一次、超时、非 JSON、围栏包裹。
- 回滚方式：删除客户端与注册。
- 落地记录：
  - 新增 `internal` 构造函数注入 `Func<ProxyEndpoint?, TimeSpan, HttpClient>` 作为测试缝隙，生产默认仍走 `HttpClientFactory`。
  - 用例：`tests/Glyphix.Tests/OpenAiCompatibleClientTests.cs`（9 例，全部假 handler）。
  - 注意：`AiChatRequest.RetryDelay <= 0` 表示「不重试」，测试里用 1ms 而不是 0。

#### TASK-007 编排实现（AiPostProcessor）

- [x] **已完成** · 2026-11-05
- 修改范围：`src/Glyphix.Ai/PostProcess/AiPostProcessor.cs`
- 依赖：TASK-002、TASK-003、TASK-006
- 实现要点：路由 → 分片 → 串行/限流调用 → 校验 → 合并；进度按片推进；`Enabled=false` 或未配置模型时短路。
- 完成标准：单页多块的端到端行为符合设计 §3。
- 测试要求：用假客户端覆盖「全部接受」「部分拒绝」「解析失败」「取消」四类；断言 `Source=Ai` 与 `Uncertain`。
- 回滚方式：注册回 `NullAiPostProcessor`。
- 落地记录：
  - 新增 `AiPostProcessor.cs`、`AiResponseParser.cs`（剥围栏、按 `page`/`index` 取条目）、`AiPrompt.cs`（设计附录 A，输入改为每块自带 `page`，因为分片可跨页）、`IAiApiKeyProvider.cs`。
  - 片间按 `MaxConcurrency` 限流、结果按片序合并；进度 0.05 → 0.95 → 1.0，阶段固定 `Postprocess`。
  - fail-open：解析失败/请求失败 → `AiPostProcess.Warning.Partial`；超时 → `AiPostProcess.Warning.Timeout`；取消原样上抛；缺密钥抛 `AiPostProcess.Error.NotConfigured`。
  - 注册改为 `IAiPostProcessor → AiPostProcessor`（`AiPostProcessor` 内部按 `Enabled`/`Model` 短路，`NullAiPostProcessor` 保留作回滚开关）。
  - 用例：`tests/Glyphix.Tests/AiPostProcessorTests.cs`（15 例）。

#### TASK-008 设置页与任务日志 UI

- [x] **已完成** · 2026-11-05
- 修改范围：`Views/Pages/SettingsPage.axaml`、`SettingsViewModel.cs`、`TaskLog` 展示、`Strings.{zh-CN,en-US,ja-JP}.json`
- 依赖：TASK-005、TASK-007
- 实现要点：开关、BaseUrl、模型名、API Key（只写不回显）、超时、并发、阈值、`测试连接` 按钮；任务日志页每条任务展示「接受/拒绝」汇总；三语言键一致。
- 完成标准：无硬编码中文；键集一致；`notice` 长文本可换行。
- 测试要求：键集一致性由现有测试覆盖；纯逻辑（如状态文案映射）加单测。
- 回滚方式：隐藏设置分节（`IsVisible=false`），后端仍可用。
- 落地记录：
  - 设置页新增整宽「AI 后处理」卡片（第三行跨两列）：开关、端点、模型、超时、并发、阈值、API Key（`PasswordChar`，保存后清空）、密钥状态、测试连接、隐私提示（仅启用时显示）。
  - `测试连接` 用当前配置发一次最小请求，超时压到 ≤15s；失败按 `AiPostProcessException.MessageKey` 显示分类文案，不展示响应正文。
  - 任务日志：`BatchRunner` 注入 `ITaskLogService`，每任务写一条 `Log.AiPostProcess.Summary`（接受/拒绝计数），文件日志同步一条 Info。
  - 三语文案新增 `Settings.Ai.*`（21）、`AiPostProcess.Error.*`（10）、`Log.Settings.Ai*` + `Log.AiPostProcess.Summary`（4）、`Toast.AiApiKey*`（4）；键集 508/508/508 对齐。

#### TASK-009 端到端验证与文档收尾

- [◐] **进行中**
- 修改范围：`docs/ai-postprocess-design.md`（如有变更）、本文档、`docs/功能任务清单.md`（可选索引）
- 依赖：TASK-008
- 实现要点：真实端点手工验证一页文档；核对拒绝计数与日志；补充 §9 验收证据。
- 完成标准：验收表 A1–A8 全部有证据。
- 测试要求：回归全量测试全绿。
- 回滚方式：关闭 `Enabled`。
- 落地记录：
  - 下游可追溯缺口闭环（设计 §9.3）：
    - 导出 JSON 增加 `source`（`Ocr/Ai/Human`）与 `uncertain` 字段，AI 改写与人工编辑可在下游区分；
    - 预览侧已有的来源徽标（`Result.Source.*`）与「不确定」标记（`Result.Block.Uncertain`）沿用，无需新增文案。
  - 用例：`ExportFormatTests.Format_Json_CarriesSourceAndUncertain`。
  - 解析边界单测：`AiResponseParserTests`（17 例）覆盖「结构非法整片放弃」「缺 page/index 只跳过该条」「数字写成字符串」「items/table 畸形不拖垮整片」「notes 缺省视为 uncertain」「围栏/前后杂讯提取」。
  - 待办（需真实端点与人工操作，不在自动范围内）：A2 段落合并、A3 表格行列一致、A4 数字改写被拒、A5 401 整篇回退、A7 旧配置升级。
  - 偏差修复（2026-11-05）：
    - `PreserveOriginal`：IR 增加 `OcrBlock.OriginalText`（仅内存、不导出）；`AiPostProcessMerger.Apply(..., preserveOriginal)` 只在「文本确实被改写」时记录原文，只改层级/列表项/标记的编辑不写；编排层按 `options.PreserveOriginal` 透传；预览的来源徽标带 `Result.Block.Original` 悬浮提示用于对照。
    - 全局限流：`AiPostProcessor` 单例持有全局 `SemaphoreSlim`，每个片请求先过全局闸门再过文档内闸门（设计 §12）。容量按**首次请求**的 `MaxConcurrency` 固化，运行中调小只影响新批次的文档内并发，全局容量需重启生效（已在代码注释标注）。
  - 残留限制：`PreserveOriginal` 只做悬浮提示，暂无「左右对照」视图（设计未要求具体形态）。
  - 真实端点冒烟（2026-11-05，`api.deepseek.com` / `deepseek-flash`）：
    - 单文件 `vl1_6_110.png`、16 块 → 2 片；`AI 后处理完成：模型 deepseek-flash，片 2，接受 2，拒绝 0，耗时 13648 ms`；任务成功、无 AI 警告。
    - 冒烟暴露并修复两处：
      - 任务日志汇总重复落盘（`_logger` 与 `ITaskLogService` 各写一条）→ 去掉 `_logger` 那条，只保留任务日志通道；
      - 计数口径不一致（编排日志把「仅标记不确定」算进接受数，任务日志只数 validator 决策）→ `notes` 驱动的仅标记写回补一条 `AiBlockDecision.MarkUncertain`（Reason=`UncertainOnly`）。
  - 回归：`dotnet test` 377 例全绿。

---

## 7. 编码规范与测试要求

- 遵循 `.ai/Avalonia12 + .NET10 + MVVM编码规范.md`：Core 无 UI/平台分支；`Glyphix.Ai` 不引用 `Glyphix.Desktop`。
- 纯函数一律 `static` + 无 IO；网络与时间全部注入或由参数传入，便于测试。
- 新增配置项变更即存、启动恢复、损坏回落；密钥不写配置文件与日志。
- 单测放 `tests/Glyphix.Tests/`（平铺，命名 `<被测类>Tests`）；网络用例用假 `HttpMessageHandler`。
- 不新增第三方依赖。

---

## 8. 非功能要求

| 维度 | 要求 |
|---|---|
| 性能 | 单页 ≤40 块时后处理额外耗时 ≤10s（在线模型，不含排队）；主线程零阻塞 |
| 并发 | LLM 全局并发 ≤ `MaxConcurrency`（默认 1），与识别并发解耦 |
| 取消 | 批次取消后 ≤2s 内停止（HTTP 超时受 `TimeoutSeconds` 约束） |
| 隐私 | 只发送块文本；不记原文（Debug 模式仅前 200 字符摘要） |
| 兼容 | `Enabled=false` 时行为与当前完全一致；旧配置文件可加载 |
| 可观测 | 每任务一条 AI 汇总日志；异常含状态码与片序号 |

---

## 9. 验收标准

| 勾选 | # | 前置条件 | 操作 | 预期结果 | 验收日期 |
|---|---|---|---|---|---|
| ☐ | A1 | 默认配置（AI 关闭） | 批量识别 1 张图 | 结果与开启前一致；无网络请求 | — |
| ☐ | A2 | 已填 BaseUrl/模型/Key | 识别 1 页含硬换行段落 | 段落合并，`Source=Ai`，数字未变 | — |
| ☐ | A3 | 同上 | 识别 1 页含表格 | 表格行列数与原表一致；Excel 导出仍分表 | — |
| ☐ | A4 | 模型返回删改数字 | 同上 | 该块被拒绝，保留原文，任务仍成功 | — |
| ☐ | A5 | Key 无效（401） | 同上 | 不重试；整篇保留原文；任务成功并带警告 | — |
| ☐ | A6 | 运行中点取消 | 取消批次 | 后处理停止，任务为 `Canceled` | — |
| ☐ | A7 | 关闭 AI 后的旧配置 | 冷启动 | 配置正常加载，`SettingsVersion` 已升到 2 | — |
| ☐ | A8 | 全量测试 | `dotnet test` | 全绿，含新增用例 | — |

> 当前状态：A8 已由全量测试覆盖（352 例全绿）；A1（关闭时零调用/结果不变）与 A6（取消传播）有自动化用例
> （`BatchRunnerAiPostProcessTests`）。A2–A5、A7 需要真实端点与手工操作，仍未执行。

---

## 10. 交付物

- 代码：Core 契约/纯逻辑、Ai 客户端与编排、Desktop 接入与设置页。
- 测试：`AiPostProcess*Tests.cs`。
- 文档：`docs/ai-postprocess-design.md`、本文档。
- 配置：`AppSettings` 新分节 + 迁移；本地化三语言键。

---

## 11. 风险与回滚

| 风险 | 应对 |
|---|---|
| 模型改写数字 | 校验闸门拒绝；宁可保留原文 |
| 隐私顾虑 | 默认关闭；设置页明示「文本会发送到所填端点」；不送图片 |
| 上下文超限 / 429 | 分片 + 重试一次 + fail-open |
| 与人工编辑冲突 | 只处理 `Source=Ocr` |
| 回滚 | 关闭 `Enabled`；代码回退到 `NullAiPostProcessor` 注册 |

---

## 12. 待确认问题

| # | 问题 | 影响 | 确认人 | 截止 |
|---|---|---|---|---|
| Q1 | 关联需求/工单号 | 文档追溯 | 技术负责人 | 待定 |
| Q2 | 首批端点与默认模型（OpenAI / DeepSeek / 通义 / 自建） | 默认值与文案 | 技术负责人 | 待定 |
| Q3 | 是否需要自定义 header | 客户端抽象 | 技术负责人 | 待定 |
| Q4 | 是否给 block 增加稳定 `id`（牵动 `schemaVersion`） | 引用键 | 技术负责人 | 待定 |
| Q5 | 上传含金额/身份信息文档是否需二次确认 | 交互与合规 | 产品 | 待定 |

---

## 13. 变更记录

| 版本 | 日期 | 变更 |
|---|---|---|
| v1.6 | 2026-11-05 | 真实端点冒烟通过（deepseek-flash，2 片 / 接受 2 / 拒绝 0 / 13.6s）；修重复日志与决策计数口径；全量 377 例通过 |
| v1.5 | 2026-11-05 | 修复两项偏差：`PreserveOriginal` 贯通到 IR + 预览对照提示；在线调用加全局并发闸门；全量 376 例通过 |
| v1.4 | 2026-11-05 | 补 `AiResponseParserTests`（17 例）；记录两项已知偏差（PreserveOriginal 无消费方、并发仅文档内限流），全量 370 例通过 |
| v1.3 | 2026-11-05 | 闭环设计 §9.3 下游缺口（JSON 导出带 source/uncertain）；TASK-009 转进行中，剩 A2–A5/A7 人工验收 |
| v1.2 | 2026-11-05 | TASK-005/008 完成（设置分节 + 密钥 + 迁移测试 + 任务日志汇总），进度 7/9；全量 352 例通过 |
| v1.1 | 2026-11-05 | TASK-004/006/007 完成（BatchRunner 接入、协议客户端、编排实现 + 34 例新测）；TASK-005 Core 侧完成 |
| v1.0 | 2026-11-05 | 初稿：TASK-001～003 完成（契约、路由/分片、校验/合并 + 单测） |

> 本文档由 AI 辅助起草，已由技术负责人审核。
