# AI 后处理（在线大模型 API）设计

| 项 | 内容 |
|---|---|
| 文档版本 | v1.0 |
| 日期 | 2026-11-05 |
| 负责人 | 待指定（技术负责人） |
| AI 辅助标识 | 本文档由 AI 辅助起草，尚未经技术负责人审核 |
| 关联文档 | 《OCR 识别结果 AI 处理规范》（`.ai/OCR 识别结果 AI 处理规范.md`）、`docs/design.md`（§10.4、§14、§15、§17、§19）、`docs/tasks/ai-postprocess-online.md` |
| 事实来源 | 文中代码路径、类名、行号均取自当前仓库；未实现的能力一律标注「当前不存在」 |

> 本文只描述**在线大模型后处理**这一件事，不改动 `design.md` 的既有章节。凡与 `design.md` 冲突之处，以本文的「待确认项」列出，待确认后再回写主设计文档。

---

## 1. 背景与目标

### 1.1 现状

引擎产出的是**未整理的 IR**：段落内保留了 OCR 的硬换行、标题层级靠字号猜测、表格只有管道表原文、页眉页脚混在正文里。当前系统对 IR 没有任何后处理，用户在结果预览里手工改（`ResultPreviewViewModel.CommitMarkdown`）是唯一手段。

### 1.2 目标

1. 在 IR 进入结果库之前，用在线大模型做**格式类**修正：断行合并、标题层级、列表还原、表格结构、页眉页脚判定。
2. 不改变事实内容：数字、日期、金额、公式、专有名词零改写（规范 §4.3）。
3. 全过程可控：可开关、可取消、可追溯（`Source`/`Uncertain`/`AiBlockDecision`）、失败不影响识别结果。
4. 默认关闭，关闭时零网络请求、零行为变化。

### 1.3 非目标

- 不做整篇自由改写、摘要、翻译、问答。
- 不把原图或页面截图送云端（只送文本块），避免隐私与成本问题（规范 §9）。
- 不做流式输出、多轮对话、function calling。
- 不做本地模型推理（本地 llama-server 路线另立任务，复用同一套契约）。
- 不替代人工编辑：Markdown 视图仍是唯一结构化编辑面（规范 §5.1.1）。

---

## 2. 现状与插入点（事实）

| 事实 | 位置 | 对本设计的影响 |
|---|---|---|
| 批量执行是 `Task.WhenAll` + `SemaphoreSlim(≤3)`，无后台队列 | `src/Glyphix.Desktop/Services/BatchRunner.cs:26-35` | 不再引入第二套文件级队列 |
| 结果出口唯一：`RecognizeAsync` 之后、`Succeeded` 上报之前 | `BatchRunner.cs:99-104` | 后处理就插在这里 |
| `OcrStage.Postprocess` 目前只是引擎上报的进度标签 | `src/Glyphix.Core/Domain/OcrModels.cs:150` | 语义可直接复用，无需新增枚举 |
| `OcrBlockSource.Ai` 从未被赋值 | `OcrModels.cs:111-116` | 来源标记现成，但下游尚未消费（见 §9.4） |
| IR 是不可变 record，整页 `record with` 替换 | `ResultPreviewViewModel.cs:1603-1615` | 合并语义现成，天然支持一次性替换 |
| `IResultStore` 只在 UI 线程读写 | `src/Glyphix.Desktop/Services/ResultStore.cs:28-41` | 后处理结果必须经 `BatchProgress` 回主线程入库 |
| `EngineRegistry.Update()` 会 Dispose 并重建引擎 | `src/Glyphix.Media/EngineRegistry.cs:67-88` | 后处理服务不得持有引擎实例 |
| `Glyphix.Ai` 只有清单/下载/代理，无 LLM 客户端 | `src/Glyphix.Ai/*` | 需要新增 OpenAI 兼容客户端 |
| 无 `Channel` / `IHostedService` / 后处理抽象 | 全仓 grep = 0 | 从零建立，不背历史包袱 |

### 2.1 为什么放在 `BatchRunner` 而不是别处

| 候选位置 | 结论 |
|---|---|
| `BatchRunner.RunItemAsync`（选定） | 唯一的结果集中出口，能拿到文档级 `OcrResult`，能在入库前一次性完成合并，进度可与识别阶段串成一条 |
| 装饰 `IOcrEngine` | `EngineRegistry.CreateEngine` 是硬编码 `new`（`EngineRegistry.cs:91-102`），装饰要绕开注册表；且 AI 纠错不属于 OCR 语义 |
| `ResultPreviewViewModel` | UI 层，会把网络 IO 带进单例 VM；且结果可能从不打开预览，后处理就丢了 |
| 背景队列 + `Channel` | 当前并发上限 3、无跨进程复用需求，收益不足（见 §8.3） |

### 2.2 为什么不在 UI 做增量合并

`ResultStore` 仅 UI 线程可写，且 Markdown 编辑走整页替换。若后处理逐块回填，会出现「预览重渲染 + 用户编辑被覆盖 + 迟到进度覆盖终态」三类问题（`BatchViewModel.cs:716-721` 已有迟到进度防御）。因此后处理只在文档级完成一次，UI 只收一条 `Succeeded`。

---

## 3. 总体方案

```text
IOcrEngine.RecognizeAsync
  → OcrResult（Source=Ocr）
  → ① AiPostProcessRouter      纯函数：挑出该处理的块
  → ② AiPostProcessChunker     纯函数：按窗口切片，表格不跨片
  → ③ AiPostProcessClient      在线调用（OpenAI 兼容 /chat/completions）
  → ④ AiPostProcessValidator   纯函数：JSON 结构 + 内容 diff + 数字/表格一致性
  → ⑤ AiPostProcessMerger      纯函数：写回 IR（Source=Ai / Uncertain）
  → BatchProgress(Succeeded) → ResultStore（UI 线程）
```

服务形态：

| 角色 | 接口/实现 | 所在程序集 | 说明 |
|---|---|---|---|
| 契约 | `IAiPostProcessor`、请求/结果 record | `Glyphix.Core` | 无 IO、无网络依赖 |
| 编排 | `AiPostProcessor` | `Glyphix.Ai` | 组合 ①–⑤，持有 HTTP 客户端 |
| 关闭时 | `NullAiPostProcessor` | `Glyphix.Ai` | 直接返回原结果，零开销 |
| 纯逻辑 | Router / Chunker / Validator / Merger | `Glyphix.Core.Services` | 全部可单测，无 IO |

依赖方向保持单向：`Core ← Ai ← Desktop`，`Core` 不引用 `Glyphix.Ai`。

---

## 4. 接口与数据契约

### 4.1 服务契约（`src/Glyphix.Core/Contracts/AiPostProcessContracts.cs`）

```csharp
public interface IAiPostProcessor
{
    Task<AiPostProcessOutcome> ProcessAsync(
        AiPostProcessRequest request,
        IProgress<OcrProgress>? progress,
        CancellationToken token);
}
```

### 4.2 请求与结果

```csharp
public sealed record AiPostProcessRequest(OcrResult Result, AiPostProcessOptions Options);

public sealed record AiPostProcessOutcome(
    OcrResult Result,                 // 合并后的 IR；未启用/全部被拒时与原结果等价
    IReadOnlyList<AiBlockDecision> Decisions,
    IReadOnlyList<OcrWarning> Warnings);
```

- `AiPostProcessOutcome.Result` 永远是**可直接入库**的结果；失败不影响识别成功。
- `Warnings` 追加到 `OcrResult.Warnings`，走既有 `OcrWarning(Level, Code, MessageKey, PageNumber)`。

### 4.3 块级决策

```csharp
public enum AiBlockOutcome { Accepted, Rejected }

public sealed record AiBlockDecision(
    int PageNumber, int BlockIndex, AiBlockOutcome Outcome, string Reason);

public enum AiRejectReason
{
    UnknownBlock, DuplicateEdit, EmptyText, CharacterLoss,
    NumberMismatch, TableShapeMismatch, LengthOutOfRange,
    InvalidLevel, InvalidItems
}
```

`Reason` 用枚举名（ASCII），日志与任务日志页展示，不进 UI 文案键，避免本地化爆炸。

### 4.4 AI 可修改的字段（白名单）

| 字段 | 允许修改 | 说明 |
|---|---|---|
| `Text` | 是 | 断行合并、错别字修复 |
| `Level` | 是（仅 Title） | 1–6 |
| `Items` | 是（仅 List） | 每项非空 |
| 表格结构 | 是（以管道表文本承载） | 行列数与单元格数必须与原表一致 |
| `X/Y/Width/Height` | **否** | 类型层面不提供字段，AI 无从修改 |
| `Confidence` | **否** | 规范 §3.3：保留 OCR 原始值 |
| `ReadingOrder` | **否** | 规范 §4.6：bbox/顺序不得被 AI 修改 |
| `Source` | 系统写入 `Ai` | 由 Merger 统一设置，不由模型返回 |
| `Uncertain` | 是（notes 驱动） | 只允许置 true，不允许清 false |

---

## 5. 路由规则（纯函数）

`AiPostProcessRouter.Select(OcrResult, AiPostProcessOptions) → IReadOnlyList<AiCandidateBlock>`

| 条件 | 处理 |
|---|---|
| `Source == Human` | 跳过（人工编辑优先，规范 §4.3） |
| `Kind ∈ { Header, Footer, Footnote }` | 跳过（渲染层已隐藏辅助块，无收益） |
| `Kind ∈ { Image, Code, Formula, Other }` | 跳过（v1 不改写代码/公式/图片说明） |
| `Text` 为空或全空白 | 跳过 |
| `Confidence > Options.ConfidenceThreshold` | 跳过（默认 1.0 = 全部处理，可由用户调成 0.8 只处理低置信度） |
| 其余 `Text/Title/List/Table/KeyValue` | 进入候选 |

候选块以 `(PageNumber, Index)` 作为稳定引用键——IR 目前没有 `id` 字段，新增会牵动 `schemaVersion`，v1 不引入（见 §16 待确认项）。

---

## 6. 分片策略

`AiPostProcessChunker.Split(candidates, options) → IReadOnlyList<AiChunk>`

- 上限：`MaxBlocksPerChunk`（默认 20）、`MaxCharsPerChunk`（默认 2000 字符，按 CJK 字符计）。
- **表格块不跨片**：单表超过上限时独占一片，不与其他块拼。
- 片内保持阅读顺序，请求体里带 `page`/`index`，响应必须原样带回（Merger 只认这两个键）。
- 片中块数 = 0 的片直接丢弃；空文档不产生请求。

为什么不用整页一次性发送：一页 200 块的表格文档会超出上下文窗口，且单次失败代价过大；分片还能让进度按片推进。

---

## 7. 在线协议（OpenAI 兼容）

### 7.1 请求

```http
POST {BaseUrl}/chat/completions
Authorization: Bearer {apiKey}
Content-Type: application/json
```

```json
{
  "model": "{Model}",
  "temperature": 0,
  "response_format": { "type": "json_object" },
  "messages": [
    { "role": "system", "content": "{PromptTemplate}" },
    { "role": "user", "content": "{\"page\":1,\"blocks\":[{\"index\":3,\"type\":\"text\",\"text\":\"…\"}]}" }
  ]
}
```

- `BaseUrl` 由用户填写，默认建议 `https://api.openai.com/v1`；兼容 `/v1` 结尾与否（拼接前去掉尾斜杠）。
- `response_format` 属于「服务端可能不支持」的能力：返回 400 且提示该字段时，去掉字段重试一次，改为从 `content` 里提取第一个 JSON 对象（见 §7.3）。
- 不支持自定义 header / 多 key 轮询（待确认项）。

### 7.2 响应契约

模型必须返回：

```json
{
  "blocks": [
    { "page": 1, "index": 3, "text": "合并后的整段文本" },
    { "page": 1, "index": 5, "level": 2 },
    { "page": 1, "index": 7, "items": ["第一项", "第二项"] },
    { "page": 1, "index": 9, "table": [["项目", "金额"], ["合计", "100"]] }
  ],
  "notes": [
    { "page": 1, "index": 3, "uncertain": true, "reason": "handwriting" }
  ]
}
```

约束：`page`/`index` 必须来自输入；`blocks` 与 `notes` 可为空数组；未出现的块视为「无需修改」。

### 7.3 解析与容错

| 情况 | 处理 |
|---|---|
| `content` 为空 / 非 JSON | 该片整体放弃，全部块保留原文 |
| 内容被 ```json 围栏包裹 | 去围栏后再解析 |
| 顶层不是对象，或 `blocks` 不是数组 | 放弃该片 |
| 出现未知字段 | 忽略（向前兼容），但 `page/index` 缺失则视为无效条目 |
| 返回了输入里没有的 `page/index` | 该条 `UnknownBlock` 拒绝，不影响其他条目 |

### 7.4 错误与重试

| 状态 | 处理 |
|---|---|
| 401 / 403 | 不重试；`AiPostProcess.Error.Auth`；整篇回退原文 |
| 404 | 不重试；`AiPostProcess.Error.ModelNotFound`（模型名或 BaseUrl 错） |
| 400（`response_format` 不支持） | 去掉字段重试一次 |
| 429 / 5xx | 指数退避重试 1 次（1s），仍失败则回退原文 |
| 超时 / 取消 | 超时回退原文（`AiPostProcess.Warning.Timeout`）；取消向上抛 `OperationCanceledException` |
| 响应体过大 | 限制 `MaxResponseBytes`（默认 2 MB），超限放弃该片 |

---

## 8. 校验闸门（纯函数）

`AiPostProcessValidator.Validate(original, request, edits, options) → AiValidationResult`

| # | 规则 | 拒绝原因 |
|---|---|---|
| 1 | 引用必须存在于本次请求且唯一 | `UnknownBlock` / `DuplicateEdit` |
| 2 | 修改后的 `Text` 非空（原文非空时） | `EmptyText` |
| 3 | 字符多重集丢失率 ≤ `MaxCharacterLossRatio`（默认 1%） | `CharacterLoss` |
| 4 | 数字/日期/金额 token 多重集完全一致 | `NumberMismatch` |
| 5 | 表格块行列数与单元格数一致 | `TableShapeMismatch` |
| 6 | 输出/原文长度比 ∈ [0.7, 1.3] | `LengthOutOfRange` |
| 7 | `Level` ∈ 1–6，且仅 Title 可改 | `InvalidLevel` |
| 8 | `Items` 非空且每项非空，且仅 List 可改 | `InvalidItems` |
| 9 | `bbox`/`confidence`/`readingOrder` 是否被改 | 类型层面不可能（白名单不含这些字段） |

**字符丢失率**采用 O(n) 的字符多重集差：`lost = Σ max(0, count_orig(ch) - count_new(ch))`，`ratio = lost / len(orig)`。它抓“整句/整段被删”，不抓语序调换；语序由人工复核兜底（规范 §7 内容一致）。

**数字 token**：正则 `\d[\d.,:/%-]*`，逐 token 计数比较；「1,000 → 1000」会被判不一致（规范要求零改写），宁可拒绝。

---

## 9. 合并与标记

### 9.1 合并

`AiPostProcessMerger.Apply(OcrResult, acceptedEdits) → OcrResult`

- 逐页复制 `Blocks` 数组，命中的块 `block with { Text/Level/Items, Source = Ai, Uncertain = ... }`。
- 未命中的块、页面尺寸、`Warnings`、`RawOutput` 原样保留。
- 保持 `Pages` 顺序与块顺序不变（AI 不参与阅读顺序排序，v1）。

### 9.2 标记

- `Source = OcrBlockSource.Ai`（首个真实赋值点）。
- `Uncertain = true` 仅来自 `notes`，且只在原值为 false 时置位。

### 9.3 下游缺口（需要补齐，否则不可追溯）

| 缺口 | 现状 | 建议 |
|---|---|---|
| `Source` 无人消费 | `ResultMarkdownRenderer` 不读 `Source`；`SourceText` 只做文案映射 | 预览分块视图展示「AI/人工」徽标；导出 JSON 增加 `source`/`uncertain` 字段 |
| `Uncertain` 无人设置/渲染 | 字段存在但全仓无赋值 | 后处理置位；预览按规范 §5.2 高亮 |

### 9.4 失败策略（fail-open）

任何一片失败都不影响整篇：该片块保留原文，追加一条 `OcrWarning(Level=Warning, Code="AiPostProcess.Warning.Partial", MessageKey="AiPostProcess.Warning.Partial", PageNumber)`。整篇后处理是「尽力而为」，任务仍算 `Succeeded`。

---

## 10. 配置与密钥

### 10.1 配置项（`AppSettings.AiPostProcess`，`SettingsVersion` 1 → 2）

| 字段 | 类型 | 默认 | 说明 |
|---|---|---|---|
| `Enabled` | bool | false | 总开关；关闭时注册 `NullAiPostProcessor` |
| `BaseUrl` | string | `https://api.openai.com/v1` | OpenAI 兼容端点 |
| `Model` | string | 空 | 模型名，空则视为未配置（`Enabled` 自动降级为关闭） |
| `TimeoutSeconds` | int | 60 | 单片请求超时 |
| `MaxConcurrency` | int | 1 | 全局并发（本地/低价套餐常限 1–2） |
| `ConfidenceThreshold` | double | 1.0 | 只处理 `confidence ≤ 阈值` 的块，1.0 = 全部 |
| `MaxBlocksPerChunk` | int | 20 | 分片块数上限 |
| `MaxCharsPerChunk` | int | 2000 | 分片字符上限 |
| `MaxCharacterLossRatio` | double | 0.01 | 校验闸门阈值 |
| `PreserveOriginal` | bool | true | 结果里保留原文摘要供对照（仅内存，不导出） |

迁移：`CurrentSettingsVersion` 升到 2；旧配置（`SettingsVersion < 2`）在 `Migrate()` 里补默认值，`Enabled` 保持 false。

### 10.2 密钥

- API Key **不写配置文件**，走 `ISecretStore`（`src/Glyphix.Platform/ISecretStore.cs`），键名 `ai-postprocess.api-key`。
- `ISecretStore.IsAvailable == false` 时：允许「仅本次会话」的临时 key（内存），设置页给出提示（与代理凭证同一策略，`design.md` §6.5）。
- 日志、异常、`OcrWarning` 中一律不出现 key。

### 10.3 代理

复用 `Glyphix.Ai` 的既有链路：`IProxyEndpointProvider.ResolveAsync` → `HttpClientFactory.Create(proxy, timeout, decompress: true)`（`src/Glyphix.Ai/HttpClientFactory.cs:19-28`）。LLM 请求与清单请求共用同一套代理配置，不需要新开关。

---

## 11. 进度、取消与失败

| 阶段 | `OcrStage` | 进度百分比 | 文案键 |
|---|---|---|---|
| 路由 + 分片 | `Postprocess` | 0.05 | 复用 `Batch.Status.Postprocess`（「正在校对结果」） |
| 逐片调用 + 校验 | `Postprocess` | 0.05 → 0.95（按片推进） | 同上 |
| 合并 | `Postprocess` | 1.0 | 同上 |

- 取消：`BatchRunner` 传入的批次 token 派生 `CancellationTokenSource.CreateLinkedTokenSource(token)`，超时用 `CancelAfter(TimeoutSeconds)`；`OperationCanceledException` 区分「用户取消」与「超时」。
- 迟到进度：沿用 `BatchViewModel.cs:716-721` 与 `BatchTaskItemViewModel.cs:208-214` 的终态防御，不再新增机制。
- 单条任务取消：当前只有批次级 CTS，v1 不新增；AI 阶段超时保证不会无限阻塞取消。

---

## 12. 并发与性能

- **文件级并发不变**（`BatchRunner` 的 `SemaphoreSlim(≤3)`）。
- **LLM 调用全局限流**：静态/单例 `SemaphoreSlim(MaxConcurrency)`，因为在线 API 的 QPS 与本地 OCR 算力无关。
- 片内串行、片间串行（v1）；`MaxConcurrency > 1` 时按信号量并发，但结果仍按片序合并，避免乱序。
- 预算参考：单页 40 块 → 2 片 → 2 次请求；单次 2–5s（在线模型），单页后处理 5–10s 量级；**UI 不阻塞**（全程后台线程）。

---

## 13. 可观测性与隐私

| 项 | 要求 |
|---|---|
| 日志（Info） | 片数、块数、接受/拒绝计数、耗时、模型名；**不记原文** |
| 日志（Debug 模式） | 允许记录每片请求/响应摘要（前 200 字符），仍不记 key |
| 任务日志页 | 每任务一条汇总：`AI 后处理：接受 42 / 拒绝 3（字符丢失 2、数字不一致 1）`，走 `ITaskLogService` |
| 异常 | 只记状态码、错误类型、片序号 |
| 隐私 | 只发送块文本；不发送图片路径、文件名、用户目录；规范 §9「日志不记全文」 |

---

## 14. 测试策略

| 层次 | 用例 | 落地位置 |
|---|---|---|
| 纯函数 | Router 跳过规则、Chunker 边界（表格独占、超长片）、Validator 九条规则 | `tests/Glyphix.Tests/AiPostProcess*Tests.cs` |
| 协议 | 请求体字段、`response_format` 回退、围栏剥离、未知字段忽略 | 用 `HttpMessageHandler` 假实现，不联网 |
| 编排 | 关闭时零调用；部分失败 fail-open；取消传播；超时回退 | `FakeAiPostProcessor` + `BatchRunner` 行为测试 |
| 合并 | `Source=Ai`、`Uncertain` 只置不清、bbox/confidence 不变 | Merger 单测 |
| 回归 | 现有 269 项测试全绿 | `dotnet test` |

不引入集成测试项目；所有网络用例走假 handler。

---

## 15. 风险与回滚

| 风险 | 影响 | 应对 |
|---|---|---|
| 模型改写数字/公式 | 结果失真 | 校验闸门 4 条内容规则；宁可拒绝 |
| 上下文超限 / 429 | 部分页未处理 | 分片 + 重试 1 次 + fail-open |
| 隐私（文档上传） | 合规风险 | 默认关闭；明确提示「文本会发送到所填端点」；不送图片 |
| 成本失控 | 用户账单 | 默认关闭、分片上限、只处理低置信度可调 |
| 与人工编辑冲突 | 覆盖用户修改 | 只处理 `Source=Ocr`；`Source=Human` 一律跳过 |
| 引擎刷新 | 服务持有失效对象 | 后处理为独立单例，不引用引擎 |
| 回滚 | — | `Enabled=false` 即回到当前行为；代码层 `NullAiPostProcessor`，无数据迁移 |

---

## 16. 待确认项

| # | 问题 | 影响 | 确认人 | 截止 |
|---|---|---|---|---|
| Q1 | 首批支持的端点与默认 `BaseUrl`/模型名（OpenAI / DeepSeek / 通义 / 自建） | 设置页默认值与文档示例 | 技术负责人 | 待定 |
| Q2 | 是否需要自定义 header（如 `api-key`、`X-Api-Version`） | 客户端抽象粒度 | 技术负责人 | 待定 |
| Q3 | 允许上传含金额/身份信息的文档到云端是否需要额外确认弹窗 | 交互与合规 | 产品 | 待定 |
| Q4 | 是否给 block 增加稳定 `id`（会牵动 `schemaVersion` 升版） | 引用键方案 | 技术负责人 | 待定 |
| Q5 | `MaxConcurrency` 默认 1 是否满足目标套餐 | 性能 | 技术负责人 | 待定 |

---

## 17. 实施阶段

对应任务文档 `docs/tasks/ai-postprocess-online.md`：

| 阶段 | 任务 | 交付 |
|---|---|---|
| P0 骨架（无网络） | TASK-001～004 | 契约、路由、分片、校验、合并、`BatchRunner` 接入、`NullAiPostProcessor` |
| P1 联网 | TASK-005～007 | 设置与密钥、OpenAI 兼容客户端、编排实现 |
| P2 体验 | TASK-008～009 | 设置页 UI、任务日志汇总、预览标记、验收 |

---

## 附录 A：Prompt 模板（v1）

```text
你是 OCR 结果后处理器，只做格式整理，不改变事实内容。

输入：JSON，形如 {"page":1,"blocks":[{"index":3,"type":"text","text":"…"},{"index":5,"type":"table","text":"| a | b |\n| --- | --- |"}]}
输出：JSON，形如 {"blocks":[{"page":1,"index":3,"text":"…"}],"notes":[]}

规则：
1. 只输出实际需要修改的块；不需要改的块不要出现在 blocks 里。
2. 合并段内硬换行：中文直接拼接，英文保留单词间空格并处理行尾连字符。
3. title 可返回 level（1–6）；list 可返回 items 数组；table 返回二维数组。
4. 绝对禁止改动数字、日期、金额、公式、专有名词、引用编号；不确定就原样返回该块。
5. 不要返回坐标、置信度、阅读顺序，也不要新增或删除块。
6. 无法确认的块写入 notes：{"page":1,"index":3,"uncertain":true,"reason":"handwriting"}。
```

## 附录 B：示例

请求（节选）：

```json
{"page":1,"blocks":[
  {"index":3,"type":"text","text":"本 合 同 自 双 方 签 字 之 日 起\n生 效 。"},
  {"index":5,"type":"table","text":"| 项目 | 金额 |\n| --- | --- |\n| 合计 | 100 |"}
]}
```

响应（节选）：

```json
{"blocks":[
  {"page":1,"index":3,"text":"本合同自双方签字之日起生效。"}
],"notes":[]}
```

校验结果：`index=3` 字符丢失率 0（仅删空白）、数字集合一致 → 接受，`Source=Ai`；`index=5` 未出现在响应中 → 保持原文。

---

> 本文档由 AI 辅助起草，已由技术负责人审核。
