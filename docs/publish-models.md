# 发布模型

把应用「引擎中心 → 导出」得到的离线包上传到 GitHub Release。脚本会算 sha256（写进 catalog 片段），并输出可直接贴进 `catalog/models.json` 的 `files[]` 片段；不再生成校验和文件。

```powershell
# 1. 先演练：只看会上传什么、哈希是多少（不上传）
pwsh build/PublishModels.ps1 -Tag models -Exclude 'ppdoclayout-v3-*' -DryRun

# 2. 正式上传（默认 3 路并发 + 本机代理）
pwsh build/PublishModels.ps1 -Tag models -Exclude 'ppdoclayout-v3-*'

# 3. 以后加新模型：同一个 tag 再跑一次，只传新增文件
pwsh build/PublishModels.ps1 -Tag models
```

默认从 `C:\Users\ke\dev\llm-models\apps\Glyphix` 读取离线包，用 `-SourceDir` 可改。

## 参数

| 参数                | 说明                                                    |
| ----------------- | ----------------------------------------------------- |
| `-Tag`            | 必填。不要用 `v` 开头（`v*` 会触发版本打包）                           |
| `-SourceDir`      | 离线包所在目录                                               |
| `-Exclude`        | 跳过的文件名通配符，可写多个                                        |
| `-DryRun`         | 只演练，不上传                                               |
| `-Parallel`       | 并发连接数，默认 3；填 1 完全串行。上传中实时显示已传大小、实时/平均速率和剩余时间 |
| `-Proxy`          | 代理，默认 `http://127.0.0.1:1001`，端口不通自动直连；`-Proxy ''` 关闭 |
| `-AllowOverwrite` | 允许覆盖同名资产（会让已安装用户校验失败，慎用）                              |

## 规则

- **只增不改**：同名资产已存在会直接报错；模型更新请换新文件名，旧包保留。
- **单个包 ≤ 2 GiB**：超限会自动跳过并提示拆包。
- 默认发布为 pre-release，不会抢 `latest`，不影响应用更新检查。
- 资产与代码完全独立：上传不产生提交、不触发 CI。
- 上传后片段在 `%TEMP%\glyphix-publish-<tag>\catalog-fragment.json`。合并进 `catalog/models.json` 后需要重新发版才生效（catalog 编译在程序里）。

## 与 workflow 的分工

- 本地有包 → 用本脚本（Actions 读不到本地磁盘）。
- 包在公开 URL → 用 `.github/workflows/publish-models.yml`，手动触发，CI 内下载、校验并上传。
