# ReportStudio DevAgent

独立的仓库工程 Agent 命令行工具：使用兼容 OpenAI `chat/completions` 的模型，配合仓库读写、搜索、文本替换和构建/测试命令工具，完成代码理解、修改、测试与排查任务。它不依赖 ReportStudio Web 服务，也不修改运行数据，只操作指定仓库目录。

## 快速开始

构建（仓库根目录）：

```bash
dotnet build tools/ReportStudio.DevAgent/ReportStudio.DevAgent.csproj -c Release
```

配置模型（三选一：命令行参数、环境变量或复用 `Agent__*`）：

```bash
# Windows PowerShell
$env:DEVAGENT_BASE_URL = 'https://api.openai.com/v1'
$env:DEVAGENT_API_KEY  = 'sk-...'
$env:DEVAGENT_MODEL    = 'gpt-4.1'   # 任意支持 tool calling 的模型
```

运行：

```bash
dotnet run --project tools/ReportStudio.DevAgent -- run "阅读 HttpApiTests，找出最近的失败原因并给出修复"
```

发布后可直接运行 `reportstudio-devagent`：

```bash
dotnet publish tools/ReportStudio.DevAgent -c Release -o ./out/devagent
./out/devagent/reportstudio-devagent.exe run "为 MetricEngine 增加边界测试并运行" --yes
```

## 命令与参数

```text
reportstudio-devagent run "<任务>" [选项]
reportstudio-devagent tools [--root <仓库根目录>]
reportstudio-devagent --help
```

| 参数 | 说明 |
| --- | --- |
| `--root <dir>` | 仓库根目录；默认从当前目录向上查找 `ReportStudio.slnx` / `.git` |
| `--yes` / `-y` | 自动批准文件写入与命令（谨慎使用） |
| `--read-only` | 只读模式：禁止写入文件和运行命令，只做分析 |
| `--max-steps <n>` | 最大工具轮数（1-60，默认 24） |
| `--max-tool-chars <n>` | 单次工具结果返回给模型的最大字符数（默认 10000） |
| `--base-url` / `--api-key` / `--model` | 模型服务配置，优先于环境变量 |
| `--temperature <n>` | 采样温度（0-2，默认 0.1） |
| `--timeout <sec>` | 单次模型调用超时（10-600 秒，默认 180） |

环境变量：`DEVAGENT_BASE_URL`、`DEVAGENT_API_KEY`、`DEVAGENT_MODEL`；未设置时回退到 `Agent__BaseUrl`、`Agent__ApiKey`、`Agent__Model`。本地 Ollama / vLLM 等无需密钥的模型可将 API Key 留空。

## 工具

| 工具 | 说明 | 审批 |
| --- | --- | --- |
| `list_files` | 按 glob 列出仓库文件（跳过 `.git`、`bin`、`obj`、`node_modules`、`wwwroot`、`dist`） | 不需要 |
| `search_text` | 文本或正则搜索，返回 `path:line: text` | 不需要 |
| `read_file` | 带行号分页读取文件（每次最多 300 行） | 不需要 |
| `write_file` | 创建或覆盖文本文件 | 需要确认 / `--yes` |
| `replace_text` | 精确替换文本（默认要求唯一匹配，也可 `all=true`） | 需要确认 / `--yes` |
| `run_command` | 运行白名单命令：`dotnet build/test/restore/format/run`、`yarn lint/test/build/install/api:types`、`npm run/test/ci/install`、`node <script>`、只读 `git` 子命令 | 需要确认 / `--yes` |

`--read-only` 会拒绝 `write_file`、`replace_text` 和 `run_command`。

## 安全边界

- 所有路径必须位于 `--root` 指定的仓库内，阻止 `../` 与绝对路径越界。
- 禁止写入 `.git`、`bin`、`obj`、`node_modules`、`wwwroot`、`dist`。
- 命令不允许 shell 管道、重定向、`;`、`&`、`|`、换行、`$()` 等元字符；只允许白名单子命令，阻止 `git push/reset/commit/...`、`dotnet nuget push`、`yarn publish` 等。
- 默认每次写入、替换和运行命令都需要人工输入 `y` 确认；非交互环境（如 CI）未传 `--yes` 时视为拒绝。
- 模型不读取运行数据或凭据文件；工具只返回仓库内文本和命令输出。
- Agent 不会自动提交或推送 Git；修改需要你 review 后自行提交。

## 测试

核心逻辑可测试：`tests/ReportStudio.Tests/DevAgentTests.cs` 覆盖路径沙箱、命令白名单、写入审批、文本替换、Agent 循环与 CLI 参数。运行：

```bash
dotnet test tests/ReportStudio.Tests --filter "FullyQualifiedName~DevAgentTests"
```
