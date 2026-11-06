# 根据以下功能与编码规范输出应用设计文档

```txt
应用功能描述：
- 引擎与模型可以在线下载与安装 (使用 json 清单，方便修改下载源)
- 多平台多引擎支持
- 支持批量任务，单任务参数覆盖
- 支持多语言
- 支持配置代理（下载模型）
- 识别结果预览，指定格式导出
- 新增与编辑处理链时，增加模型选择与参数配置(尽可能列出模型可配置参数，按重要性优先原则，指定建议默认值)
```

- 引入 PDF 渲染器

快速创建 `docusaurus` 项目

```bash
npx create-docusaurus@latest glyphix classic --typescript --package-manager pnpm
```