---
title: AI 编码规范（JavaScript）
sidebar_position: 10
description: 团队使用 AI 辅助编写 JavaScript 代码时的强制规范与评审清单
tags: [规范, javascript, ai, code-review]
keywords: [AI 编码, JavaScript, 规范, ESLint, 评审]
---

# AI 编码规范（JavaScript）

本文档定义团队在使用 AI 辅助工具（Copilot、Cursor、Claude、ChatGPT 等）编写 JavaScript 代码时必须遵守的规范。规范分为**强制（MUST）**、**推荐（SHOULD）**、**可选（MAY）** 三级，编号用于在 Code Review 与提示词中直接引用。

:::warning 适用范围
适用于所有由 AI 生成、修改或补全的 JavaScript 代码（含 Node.js、浏览器端、构建脚本、测试代码）。TypeScript 项目请参考《AI 编码规范（TypeScript）》。
:::

---

## 1. 核心原则

| 原则 | 说明 |
| --- | --- |
| 人类可审查 | 任何 AI 产出都必须能被一名工程师在 30 分钟内完整读懂 |
| 最小改动 | 只改与任务相关的行，禁止顺带重构无关代码 |
| 可验证 | 每段产出都必须有对应的验证手段（测试、类型检查、手动验证步骤） |
| 可回滚 | 变更应小步提交，便于 `git revert` |
| 不迷信 | AI 输出视为**实习生代码**，默认不可信，需逐行确认 |

---

## 2. 提示词（Prompt）规范

### 2.1 必须提供上下文

- **JS-AI-P01（MUST）**：提示词中必须说明运行时环境（Node 版本 / 浏览器）、模块系统（ESM / CJS）、目标文件路径。
- **JS-AI-P02（MUST）**：涉及已有代码时，必须粘贴相关文件的完整内容或明确给出上下文文件清单，禁止让 AI "猜"。
- **JS-AI-P03（SHOULD）**：提示词中显式列出禁止使用的 API（如 `var`、`eval`、`document.write`、已被废弃的内部工具函数）。

### 2.2 任务拆分

- **JS-AI-P04（MUST）**：单个提示词对应的变更不应超过 **200 行**或 **5 个文件**，超出请拆分。
- **JS-AI-P05（SHOULD）**：复杂任务按「先出方案 → 人工确认 → 再出代码」的顺序进行，不要一次生成到底。

### 2.3 提示词模板

```text
【环境】Node 20 / ESM / 项目使用 ESLint + Prettier + Vitest
【目标文件】src/utils/date.js
【任务】新增 formatRelative(date) 函数
【约束】
  - 不引入新依赖
  - 纯函数，不读取全局状态
  - 非法输入抛 TypeError，错误信息含参数名
  - 测试过程产生的临时文件统一写入项目根目录 .tmp/，不得写到仓库其他位置
  - 同时给出对应单测（Vitest）
【输出】仅输出文件完整内容，不要解释
```

---

## 3. 语言与风格

### 3.1 模块与语法

- **JS-AI-S01（MUST）**：统一使用 ESM（`import` / `export`），禁止在同一仓库混用 `require` 与 `import`。
- **JS-AI-S02（MUST）**：禁止使用 `var`，默认 `const`，需要重新赋值时才用 `let`。
- **JS-AI-S03（MUST）**：禁止使用 `eval`、`new Function`、`with`、`document.write`。
- **JS-AI-S04（MUST）**：禁止使用已废弃 API（`substr`、`escape`、`arguments.callee`、`fs.exists` 等）。
- **JS-AI-S05（SHOULD）**：优先使用可选链 `?.` 与空值合并 `??`，替代冗长的 `&&` / `||` 判断。

### 3.2 命名

| 对象 | 规则 | 正例 | 反例 |
| --- | --- | --- | --- |
| 变量 / 函数 | camelCase，动词开头 | `getUserList` | `user_list`、`data` |
| 常量 | UPPER_SNAKE_CASE | `MAX_RETRY` | `maxRetry` |
| 类 / 构造函数 | PascalCase | `OrderService` | `orderService` |
| 布尔值 | `is` / `has` / `can` 前缀 | `isValid` | `valid`、`flag` |
| 文件名 | kebab-case | `user-service.js` | `UserService.js` |

- **JS-AI-S06（MUST）**：禁止无意义命名（`data`、`temp`、`res1`、`foo`、`obj`），除非作用域不超过 3 行。
- **JS-AI-S07（SHOULD）**：缩写仅允许业界通用（`id`、`url`、`api`、`db`、`ctx`），禁止自造缩写。

### 3.3 函数

- **JS-AI-S08（MUST）**：单个函数不超过 **50 行**，圈复杂度不超过 **10**。
- **JS-AI-S09（MUST）**：参数不超过 **3 个**，超出改为对象参数。
- **JS-AI-S10（SHOULD）**：函数只做一件事，`and` / `or` 出现在函数名里说明需要拆分。
- **JS-AI-S11（MUST）**：禁止隐式返回 `undefined` 与显式 `return undefined` 混用；无返回值函数不要写 `return`。

### 3.4 注释

- **JS-AI-S12（MUST）**：所有导出函数 / 类必须有 JSDoc，包含 `@param`、`@returns`、`@throws`。
- **JS-AI-S13（MUST）**：禁止注释"翻译代码"（`// 把 a 加 1`），只解释**为什么**。
- **JS-AI-S14（SHOULD）**：非显而易见的取舍、魔法数字来源、临时兼容逻辑必须加 `// TODO:` 或 `// NOTE:` 并附 issue 链接。

```js
/**
 * 计算两个日期之间的自然日差（忽略时间与时区偏移）。
 * @param {Date|string} start 起始日期
 * @param {Date|string} end 结束日期
 * @returns {number} 天数差，end 早于 start 时为负数
 * @throws {TypeError} 参数不是合法日期
 */
export function diffInDays(start, end) {
  // ...
}
```

---

## 4. 异步与错误处理

- **JS-AI-A01（MUST）**：禁止出现未处理的 Promise（`no-floating-promises`），所有 `await` 必须位于 `async` 函数内或被 `.catch()` 兜底。
- **JS-AI-A02（MUST）**：禁止在 `forEach` 中 `await`，改用 `for...of` 或 `Promise.all`。
- **JS-AI-A03（MUST）**：`Promise.all` 仅用于互不依赖的操作；有依赖顺序的必须串行。
- **JS-AI-A04（MUST）**：`try/catch` 中禁止空 `catch`，必须记录日志或重新抛出。
- **JS-AI-A05（MUST）**：捕获后重新抛出时保留原始堆栈（`throw new Error(msg, { cause: err })`）。
- **JS-AI-A06（SHOULD）**：抛出的错误必须是 `Error` 实例，禁止 `throw 'xxx'`。

```js
// ✅ 正确
try {
  await saveOrder(order);
} catch (err) {
  logger.error({ err, orderId: order.id }, 'saveOrder failed');
  throw new Error(`保存订单失败: ${order.id}`, { cause: err });
}

// ❌ 错误：空 catch 吞掉异常
try {
  await saveOrder(order);
} catch (err) {}
```

---

## 5. 依赖与安全红线

- **JS-AI-D01（MUST）**：AI 不得自行新增 `package.json` 依赖，需要时必须先提出并由人工确认。
- **JS-AI-D02（MUST）**：禁止使用 `npm install` 生成的 AI 推荐包名（存在**幻觉包名 / 抢注包**风险），必须人工在 npm 官网核实。
- **JS-AI-D03（MUST）**：禁止硬编码任何密钥、Token、内网地址、真实用户数据。
- **JS-AI-D04（MUST）**：涉及 `child_process`、`fs` 路径拼接、SQL 拼接、`innerHTML` 的代码，AI 生成后**必须**人工逐行审查。
- **JS-AI-D05（MUST）**：禁止绕过鉴权、关闭校验、注释掉安全检查来"让测试通过"。
- **JS-AI-D06（SHOULD）**：新依赖体积 > 50KB 或已 6 个月无维护，须在 PR 中说明理由。

:::danger 绝对禁止
AI 生成的任何代码都不得被用于：绕过权限校验、伪造日志、采集未授权用户数据、关闭 TLS 校验（`rejectUnauthorized: false`）。
:::

---

## 6. 测试要求

- **JS-AI-T01（MUST）**：新增业务逻辑必须同时提供单元测试，覆盖率不低于团队阈值（默认 80% 行覆盖）。
- **JS-AI-T02（MUST）**：AI 不得修改已有测试的断言以迎合实现，除非在 PR 中说明原因。
- **JS-AI-T03（MUST）**：禁止 `expect(true).toBe(true)`、只断言不抛错、跳过测试（`test.skip`）等"假测试"。
- **JS-AI-T04（SHOULD）**：每个测试用例至少覆盖一条边界条件（空值、0、负数、超长字符串、异常路径）。
- **JS-AI-T05（MUST）**：测试过程产生的**所有临时文件**必须统一写入项目根目录的 `.tmp/` 下，包括但不限于：fixture 副本、下载文件、快照输出、SQLite 数据库、上传文件、e2e 截图 / 录像、覆盖率原始产物、测试日志。禁止写到仓库其他位置（如 `src/`、`test/`、仓库根目录），也禁止硬编码系统临时目录路径。
- **JS-AI-T06（MUST）**：`.tmp/` 必须加入 `.gitignore`，禁止提交任何临时文件；测试代码不得依赖 `.tmp/` 中已存在的历史文件，删除 `.tmp/` 后测试必须仍能通过。
- **JS-AI-T07（SHOULD）**：每个测试用例使用 `.tmp/` 下的独立子目录（`fs.mkdtemp`），并在用例结束（`finally` / `afterEach`）时清理，避免并行执行时互相覆盖、避免残留数据污染下次运行。

```js
// ✅ 正确：临时文件统一落在 .tmp/，用例独占子目录并清理
import { mkdir, mkdtemp, rm, writeFile } from 'node:fs/promises';
import path from 'node:path';

const TMP_ROOT = path.resolve(process.cwd(), '.tmp');

beforeAll(async () => {
  await mkdir(TMP_ROOT, { recursive: true });
});

afterEach(async () => {
  await rm(TMP_ROOT, { recursive: true, force: true });
});

it('should upload avatar', async () => {
  const caseDir = await mkdtemp(path.join(TMP_ROOT, 'upload-'));
  const file = path.join(caseDir, 'avatar.png');
  await writeFile(file, buffer);
  await expect(uploadAvatar(file)).resolves.toBeDefined();
});

// ❌ 错误：写到仓库根目录 / src / test 下，且未清理
it('should upload avatar', async () => {
  await writeFile('./avatar-test.png', buffer);
});
```

> 确需系统临时目录时，必须通过 `os.tmpdir()` 派生路径（如 `fs.mkdtemp(path.join(os.tmpdir(), 'acme-'))`），禁止硬编码 `/tmp/...`；但**默认优先使用项目根目录 `.tmp/`**，便于统一清理与排查。

---

## 7. 提交与 PR 规范

- **JS-AI-G01（MUST）**：AI 参与生成的提交必须打标签：

```text
feat(user): 新增用户导出接口

[ai-assisted] 本次提交包含 AI 生成代码，已逐行人工审查
Co-authored-by: Copilot <noreply@github.com>
```

- **JS-AI-G02（MUST）**：PR 描述必须包含「AI 使用说明」小节，列明使用的工具、范围、人工修改点。
- **JS-AI-G03（MUST）**：`git commit` 前必须本地通过 `lint`、`test`、`build`，禁止依赖 CI 发现明显错误。
- **JS-AI-G04（SHOULD）**：单次 PR 中 AI 生成代码占比超过 50% 时，需第二名 reviewer。

---

## 8. 评审清单（Checklist）

Reviewer 在评审 AI 生成代码时逐项确认：

- [ ] 没有引入未确认的新依赖
- [ ] 没有硬编码密钥 / 内网地址 / 真实数据
- [ ] 所有异步路径都有错误处理
- [ ] 没有 `var`、`eval`、废弃 API
- [ ] 没有注释掉的代码、`console.log`、调试残留
- [ ] 函数长度、参数个数、命名符合第 3 节
- [ ] 有对应的测试，且测试断言有效
- [ ] 测试产生的临时文件统一写入 `.tmp/`，未被提交，且不依赖历史残留
- [ ] 改动范围与任务描述一致，无夹带重构
- [ ] 错误信息对使用者有意义，不泄露内部实现细节
- [ ] 已运行 `npm run lint && npm test`

---

## 9. 基线配置示例

### 9.1 ESLint

```js
// eslint.config.js
import js from '@eslint/js';
import globals from 'globals';

export default [
  js.configs.recommended,
  {
    languageOptions: {
      ecmaVersion: 2023,
      sourceType: 'module',
      globals: { ...globals.node, ...globals.browser },
    },
    rules: {
      'no-var': 'error',
      'prefer-const': 'error',
      eqeqeq: ['error', 'always'],
      'no-eval': 'error',
      'no-implied-eval': 'error',
      'no-console': ['warn', { allow: ['warn', 'error'] }],
      'max-lines-per-function': ['error', { max: 50, skipBlankLines: true }],
      'max-params': ['error', 3],
      complexity: ['error', 10],
      'no-floating-promises': 'off', // 需 typescript-eslint 或 eslint-plugin-promise
      'require-await': 'error',
    },
  },
];
```

### 9.2 Prettier

```json
{
  "semi": true,
  "singleQuote": true,
  "trailingComma": "all",
  "printWidth": 100,
  "tabWidth": 2
}
```

### 9.3 npm scripts

```json
{
  "scripts": {
    "lint": "eslint .",
    "format:check": "prettier --check .",
    "test": "vitest run --coverage",
    "verify": "npm run lint && npm run format:check && npm run test"
  }
}
```

### 9.4 .gitignore

```gitignore
# AI / 测试过程产生的临时文件
.tmp/

# 历史遗留：如项目已有 local-tmp，可一并忽略
coverage/
*.log
```

---

## 10. 速查表

| 编号 | 规则 | 级别 |
| --- | --- | --- |
| P01–P05 | 提示词必须带上下文、任务拆分 | MUST/SHOULD |
| S01–S14 | 语法、命名、函数、注释 | MUST/SHOULD |
| A01–A06 | 异步与错误处理 | MUST/SHOULD |
| D01–D06 | 依赖与安全红线 | MUST |
| T01–T07 | 测试要求、临时文件 `.tmp/` 管理 | MUST/SHOULD |
| G01–G04 | 提交与 PR | MUST/SHOULD |

> 本规范与《代码评审规范》《安全开发规范》冲突时，以更严格者为准。
