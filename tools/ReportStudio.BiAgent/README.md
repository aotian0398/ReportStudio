# ReportStudio BI Agent（后端 + CLI）

独立的 BI 分析 Agent：只引用 `ReportStudio.Core`（不依赖 Web 服务、租户或前端），用户给出**一句话**（例如「出个 2026 年 1 月销售分析报告」），Agent 会自主：

1. 检索知识库（业务口径、指标定义、报告规范；关键词 + 向量语义混合检索）；
2. 只读探索已注册的数据库（表、字段、样例行、聚合探查）；
3. 定口径并提交**报告计划**（全自动模式直接继续，计划确认模式暂停等待用户确认或填写修改意见）；
4. 注册数据源、定义度量/表格/看板，用确定性引擎核对真实数字；
5. 渲染并输出报告文件：默认 **HTML**（看板式可视化报告）+ **DOCX**（叙述式 Word 报告，含原生图表）。

桌面端已迁至独立仓库 [`aotian0398/biagent`](https://github.com/aotian0398/biagent)（BiAgent：Tauri 2 + Vue 3 / Vuetify 桌面壳 + sidecar 源码，`ReportStudio.Core` 以 NuGet 包引用）。本仓库 `tools/ReportStudio.BiAgent` 为 sidecar 的上游源码。

## 快速开始（CLI）

```powershell
# 构建
dotnet build tools/ReportStudio.BiAgent/ReportStudio.BiAgent.csproj -c Release

# 1. 初始化工作区（默认当前目录，可用 --dir 指定）
$exe = "tools\ReportStudio.BiAgent\bin\Release\net11.0\reportstudio-biagent.exe"
& $exe init --dir D:\bi-workspace

# 2. 注册数据库连接（SQLite / MySQL / PostgreSQL / SQL Server / ClickHouse 等）
& $exe db add sales --type sqlite --file-path D:\data\sales.db --name 销售库 --dir D:\bi-workspace
& $exe db add pg_main --type postgres --connection-string "Host=...;Database=...;Username=...;Password=..." --dir D:\bi-workspace

# 3. 加入知识库文档（md / txt / csv / html / docx / xlsx / xlsm / pptx；复制到 knowledge/）
& $exe knowledge add .\glossary.md .\report-standards --dir D:\bi-workspace
& $exe knowledge reindex --dir D:\bi-workspace

# 4. 配置模型（环境变量；也可写在 biagent.json 或桌面应用的「设置」页）
$env:BIAGENT_BASE_URL   = "https://api.openai.com/v1"
$env:BIAGENT_API_KEY    = "sk-..."
$env:BIAGENT_MODEL      = "gpt-4.1"            # 需要支持 tool calling
$env:BIAGENT_EMBEDDING_MODEL = "text-embedding-3-small"   # 任意 OpenAI 兼容 /embeddings

# 5. 一句话出报告
& $exe ask "出个 2026年1月销售分析报告" --autonomy confirm-plan --dir D:\bi-workspace
& $exe ask "出个 2026年1月销售分析报告" --autonomy auto --dir D:\bi-workspace
& $exe chat --dir D:\bi-workspace     # 多轮对话，exit 退出
```

`ask --autonomy confirm-plan` 会在终端打印结构化报告计划并询问：回车或 `y` 确认，`n` 取消，其他文字作为修改意见（模型会据此修订计划并再次提交确认）。`--autonomy auto` 记录计划后直接执行。

## 工作区布局

```text
<workspace>/
  biagent.json          # 模型 / Embedding / 默认自动化与输出格式 / 温度、步数等
  data/                 # ReportStudio 格式的数据目录（datasources、metrics、tables、templates、dashboards、连接定义等）
  knowledge/            # 知识库文档（kb_write 写入 notes/；notes/definitions/ 为已保存定义的自动镜像）
  output/<runId>/       # 每次运行的报告文件：report.html、report.docx（以及 run 记录）
  state/kb.db           # 知识库索引：SQLite FTS5（trigram）+ 向量
  state/runs/<id>.json  # 运行记录（计划、步骤、保存的定义、产物、警告）
  state/sessions.json   # 会话历史
```

## 配置

`biagent.json` 字段（`BiConfig`）：

| 字段 | 说明 |
| --- | --- |
| `model` / `baseUrl` / `apiKey` | OpenAI 兼容 `/chat/completions` 模型（支持 tool calling） |
| `embeddingModel` / `embeddingBaseUrl` / `embeddingApiKey` | OpenAI 兼容 `/embeddings`；Base URL 与 Key 留空复用对话模型配置 |
| `autonomy` | `auto`（全自动）或 `confirm-plan`（计划口径确认后继续） |
| `formats` | 默认输出格式：`html`、`docx`（可选 `pdf`、`pptx`） |
| `maxSteps` | 单轮最大工具轮数（1-60，默认 28） |
| `maxToolResultChars` | 单个工具结果返回给模型的最大字符数（1000-100000） |
| `temperature` / `timeoutSeconds` | 采样温度（0-2，默认 0.1）/ 单次模型调用超时（10-600 秒） |
| `instructions` | 追加到系统提示词的额外工作区指令 |

环境变量（优先于 `biagent.json`）：`BIAGENT_MODEL`、`BIAGENT_BASE_URL`、`BIAGENT_API_KEY`、`BIAGENT_EMBEDDING_MODEL`、`BIAGENT_EMBEDDING_BASE_URL`、`BIAGENT_EMBEDDING_API_KEY`、`BIAGENT_AUTONOMY`；对话模型未配置时会回退读取 `Agent__Model` / `Agent__BaseUrl` / `Agent__ApiKey`（与 ReportStudio Web 一致）。

## 工具集

复用 ReportStudio 现有 AI 助手的 22 个工具（`AgentToolCatalog`：定义发现/试算、度量/表格/看板/模板草稿、报告点评、归因、模板体检、报告包等），并新增：

| 工具 | 说明 |
| --- | --- |
| `submit_report_plan` | 提交结构化报告计划（标题、报告期、范围、数据来源、指标口径、章节、假设、待澄清问题、输出格式）。**任何写/渲染工具之前必须先调用**；计划确认模式下会暂停等待确认或反馈 |
| `db_list_tables` | 列出连接下的表/视图（可 `search` 过滤）；不返回凭据 |
| `db_describe_table` | 字段、推断类型、行数（可快速统计时） |
| `db_sample_rows` | 抽样 1-20 行真实数据 |
| `db_query` | 执行单条只读 `SELECT/WITH`（数据库自己的 SQL 方言），行数上限 1-200 |
| `add_datasource` | 按「连接 + 表/SQL」保存数据源并返回列清单，供度量/表格/`run_query` 使用 |
| `kb_search` | 知识库混合检索（默认 `hybrid`，可 `keyword` / `semantic`），返回文档路径、标题层级、片段与分数；Embedding 不可用时自动降级为关键词并给出警告 |
| `kb_read` | 按行号分页读取知识库文档抽取文本 |
| `kb_list` | 列出已索引文档、分块数、向量化状态 |
| `kb_write` | 写入业务知识笔记（`knowledge/notes/*.md`）并立即索引（已保存定义会自动镜像，无需用 kb_write 重复写口径） |
| `render_report` | `kind="dashboard"`：评估 KPI/图表/表格/文字卡片并输出自包含 HTML（内联 CSS + SVG 图表）；`kind="template"`：渲染已保存的 DOCX / HTML / PPTX 模板。PDF 仅在存在 Word/LibreOffice（DOCX）或 Chromium/Edge（HTML）时可用，否则以警告说明 |

### 自动落盘（替代 Web 的「保存卡片」）

现有工具返回的 `definitionDraft` / `templateDraft`（`draft_definition`、`arrange_dashboard`、`style_dashboard`、`create_template_draft`、`draft_report_package`、迁移工具等）在本工具中由 `ArtifactApplier` **自动保存**到工作区：

- 度量/表格/数据源/看板/定时任务/告警 → `ReportStore.Save`（与 Web 同一套持久化与校验）；
- 模板草稿 → 写入模板 Blob + `TemplateDefinition`（同名同格式模板更新原记录）；
- 回给模型的工具结果追加 `savedToWorkspace: [{kind, id, name, action, message}]`，模型据此继续引用保存后的 id/名称。

## 自动化模式与计划检查点

- **全自动 `auto`**：调用 `submit_report_plan` 记录计划后立即返回，Agent 继续执行到出报告，中途不打断。
- **计划确认 `confirm-plan`**：提交计划后 Run 状态变为 `awaiting_confirmation` 并发出 `checkpoint` 事件；确认前写/渲染工具一律被拒绝。用户确认 → 继续执行；填写修改意见 → 计划退回，模型修订后重新提交；取消 → Run 变为 `cancelled`。
- 两种模式下都必须先提交计划：`draft_definition`、`add_datasource`、`create_template_draft`、`render_report` 等工具在计划之前调用会收到明确错误提示。

## 知识库（关键词 + 向量语义检索）

- 支持格式：`.md` / `.markdown` / `.txt` / `.csv` / `.html` / `.htm` / `.docx` / `.xlsx` / `.xlsm` / `.pptx`（暂不支持 PDF；单文件上限 30 MB）。
- 抽取纯文本（Word 标题样式转为 `#` 层级，Excel 按工作表/行转为文本，PPT 按页）→ 标题感知分块（约 1100 字/块，重叠 120 字）→ SQLite（`state/kb.db`）存储。
- 关键词索引：FTS5 **trigram** 分词（中文可检索）；查询不足 3 字符或 FTS 无结果时自动回退 `LIKE` 匹配。
- 向量索引：调用 OpenAI 兼容 `/embeddings` 批量生成，float32 存入 `vectors` 表；按内容哈希去重、按文档记录已向量化模型，换模型/改文档后自动重新向量化。
- 混合检索：BM25 与余弦相似度通过 RRF（Reciprocal Rank Fusion）融合；Embedding 未配置或调用失败时降级为关键词检索，并在结果 `warning` 与状态中说明原因。
- 增量同步：应用启动 / 每次 `ask`、`chat` 前自动增量同步（按 mtime/size，内容未变不重算）；`knowledge reindex --force` 强制重建。
- **定义自动镜像**：已保存的度量 / 表 / 数据源定义会自动渲染成只读 Markdown 笔记，写入 `knowledge/notes/definitions/{metrics,tables,datasources}/<id>.md`（名称、描述、聚合/公式/SQL、分组、过滤、格式、列清单等），随即进入关键词与向量索引，因此跨会话 `kb_search` 可以语义检索到历史口径。
  - `data/` 中的结构化定义仍是唯一真相源；保存定义时立即更新对应镜像，并在每次知识库同步（启动、重建、手动同步）前全量对齐：重写全部镜像、清理已删除定义的孤儿文件。
  - 仅管理 `knowledge/notes/definitions/` 目录；`notes/` 下的其他人工笔记与文档不会被改动。同一 Run 内保存定义后会立即同步索引，后续 `kb_search` 即可命中。
  - 镜像**绝不输出** `ConnectionString`、密码、`FilePath` 等凭据或本机路径；首次启动/升级后在下次同步时自动为已有定义补齐镜像。

## 数据库探索与只读保证

- 连接定义保存在工作区 `data/`（`DatabaseConnection`），支持 `DataSourceProviders` 注册的数据库：SQLite、MySQL/MariaDB、PostgreSQL、SQL Server、ClickHouse 等（Oracle / 达梦等外部驱动类型需部署对应 ADO.NET 驱动）。
- 连接串与密码只保存在工作区，不会出现在任何工具结果、提示词或 API 响应中（`GET /api/connections` 仅返回 `hasConnectionString`）。
- `db_query` / `add_datasource(sql)` 通过 `SqlGuard.Validate` 只允许**单条 `SELECT` / `WITH`**；`RawDatabase` 还会在 SQLite 设置 `PRAGMA query_only=ON`、PostgreSQL / MySQL 设置只读会话，并限制行数、返回长度与查询超时。
- SQLite 文件路径可为任意本机绝对路径（只读打开）；相对路径相对工作区根目录解析。

## 本地 HTTP + SSE 服务（供桌面壳使用）

```powershell
reportstudio-biagent serve --dir <workspace> --port 0 --token <token> [--dev-cors]
```

- 仅监听 `127.0.0.1`；所有 `/api/*` 请求需要 `Authorization: Bearer <token>`；启动后向 stdout 输出一行握手信息：
  `BIAGENT_READY {"ready":true,"name":"ReportStudio BI Agent","version":"0.1.0","port":54321,"token":"...","workspace":"..."}`
- `--dev-cors` 允许 `http://localhost:*` / `http://127.0.0.1:*` 来源（仅浏览器联调时使用）；Tauri 来源（`tauri://localhost`、`http://tauri.localhost`）始终允许。

| 方法 | 路径 | 说明 |
| --- | --- | --- |
| GET | `/api/health` | 名称、版本、工作区、模型/Embedding 是否已配置、默认自动化与格式 |
| GET / PUT | `/api/settings` | 读取 / 更新设置（API Key 只写不读，仅返回 `apiKeyConfigured` / `embeddingApiKeyConfigured`） |
| POST | `/api/settings/test-model`、`/api/settings/test-embedding` | 实际调用一次模型 / Embedding 验证连通性 |
| GET / POST / DELETE | `/api/connections`、`/api/connections/{id}` | 连接列表 / 新建或修改 / 删除（被数据源引用时拒绝删除） |
| POST | `/api/connections/test` | 测试已有连接（传 `id`）或表单中的连接配置 |
| GET | `/api/knowledge` | 索引状态（阶段、进度、分块、向量化数量、错误）与文档列表 |
| POST | `/api/knowledge/files` | JSON `{paths:[...]}` 把本机文件/目录复制进 `knowledge/` 并后台同步；也支持 `multipart/form-data`（字段 `files`，可多个，单文件 ≤30MB、支持的扩展名）直接上传，响应 `{added,count,skipped}`（同内容去重、同名不同内容加后缀、不支持/超限进入 `skipped`） |
| POST | `/api/knowledge/reindex` | `{force}` 后台增量 / 强制重建索引 |
| DELETE | `/api/knowledge/document?path=...` | 删除知识库文档及索引 |
| GET | `/api/sessions`、`/api/sessions/{id}` | 历史会话列表 / 详情 |
| POST | `/api/runs` | `{prompt, sessionId?, autonomy?, formats?}` → 立即返回 Run 记录并后台执行 |
| GET | `/api/runs?limit=`、`/api/runs/{id}` | 运行历史 / 单个运行（计划、步骤、保存的定义、产物、回复、错误） |
| POST | `/api/runs/{id}/confirm` | `{approved, feedback?}` 确认计划 / 提交修改意见 / 取消（`approved=false` 且无 feedback） |
| POST | `/api/runs/{id}/cancel` | 取消正在执行或等待确认的 Run |
| GET | `/api/runs/{id}/events` | SSE 事件流（先回放已有事件再实时推送，至 `done` 结束）：`status`、`plan`、`checkpoint`、`step`、`artifact`、`output`、`reply`、`error`、`done`；约 15 秒发送注释心跳。每条事件带 `id: <seq>`，支持 `Last-Event-ID` 请求头或 `?after=<seq>` 断点续传（只回放 `seq > after` 的事件，已结束的运行补发一条 `done`） |
| GET | `/api/runs/{id}/files/{name}` | 读取产物文件（`?download=1` 作为附件），用于 HTML 预览与下载 |

## 宿主扩展点（企业版接入用，本地行为不变）

本地单机版仍使用 JSON 文件与 SQLite；下列接口把「企业宿主」会替换的部分抽了出来，默认实现保持原行为：

| 扩展点 | 本地默认实现 | 说明 |
| --- | --- | --- |
| `IBiRunStore` / `IBiSessionStore` | `FileBiRunStore` / `FileBiSessionStore` | 运行记录与会话历史的持久化；企业宿主可改为数据库 |
| `IBiAuditSink` | `NullBiAuditSink` | 宿主记录运行生命周期、工具调用（名称/状态/耗时，不含参数）、设置/连接/知识库变更；`Detail` 不含密钥 |
| `IBiPrincipalAccessor` | `LocalBiPrincipalAccessor` | 本地恒为单用户；企业宿主按请求注入租户与用户 |
| `IBiToolAuthorizer` | `AllowAllBiToolAuthorizer` | 每次工具调用前的策略检查点；企业可按角色拒绝或接入写工具审批 |

通过 `new BiAgentHost(root, ..., services: new BiHostServices { ... })` 注入；不传时与单机版完全一致。`BiWorkspace.Chat` / `Embedding` 与 `BiAgentRunner` 仍使用原有循环。

**Microsoft.Extensions.AI 适配层**（`Ai/BiAiAdapters.cs`，包 `Microsoft.Extensions.AI`）：

- `CoreChatClientAdapter`：把现有 `IChatCompletionClient` 暴露为 `IChatClient`（含工具声明、工具调用/结果消息、图片 data URL、session id 附加属性；流式接口输出单个完整更新）。
- `ChatClientCompletionAdapter`：反过来把任意 `IChatClient` 接回现有 `IChatCompletionClient` 循环契约，供企业 Worker 使用。
- `CoreEmbeddingGeneratorAdapter`：`IEmbeddingClient` → `IEmbeddingGenerator<string, Embedding<float>>`。
- `AgentToolFunction`：把 `AgentTool` 包装为 `AIFunction`，schema 沿用工具自身的 `ParametersJson`。
- `BiAiPipeline.CreateChatClient / CreateEmbeddingGenerator`：可选地套上日志与 OpenTelemetry 中间件（数据源名 `ReportStudio.BiAgent`）。本地 Runner 默认不经过该管线。

**桌面端后端抽象**（`src/lib/backend.ts`）：`resolveBackendConnection()` 返回 `BackendConnection`（`baseUrl` + `info` + `token()` + 可选 `refreshToken()`），所有请求、文件下载与 SSE 事件流统一经 `authorizedFetch`，遇到 401 时只会刷新令牌并重试一次。本地模式用 Tauri sidecar 的启动令牌（`staticTokenProvider`）；企业模式后续通过 `setBackendResolver` 注入远程地址与令牌刷新，不需要改各个页面。

## 测试

```powershell
dotnet test tests\ReportStudio.Tests\ReportStudio.Tests.csproj -c Release --filter "FullyQualifiedName~BiAgent"
```

`tests/ReportStudio.Tests/BiAgent*.cs` 覆盖：知识库（抽取/分块/FTS5/向量/混合检索/更新/删除/无 Embedding 降级/定义镜像与同轮检索）、数据库工具（列表/结构/抽样/聚合查询/写操作与多语句/注入拒绝/`add_datasource` 后引擎可计算）、产物自动保存与 HTML+DOCX 渲染、脚本化模型的自动模式端到端、计划确认（反馈 → 修订 → 确认 / 取消）、计划前写工具拒绝、真实 HTTP 的 OpenAI 兼容对话与 Embedding 端到端、本地 API + SSE、CLI 参数与无模型时的提示。

## 已知限制

- 知识库不支持 PDF；向量检索为暴力余弦（适合数千～数万级分块的工作区知识库）。
- PDF 输出依赖本机 Word / LibreOffice（DOCX 转 PDF）或 Chromium / Edge（HTML 转 PDF）；不可用时只输出 HTML / DOCX 并给出警告。
- 仅支持工作区内的单机使用：不含租户、登录、多人协作、定时调度与推送（这些属于 ReportStudio Web 的职责）。
- Agent 不读取或修改源数据库，不会自动提交 Git；生成的报告与保存的定义都在工作区内，可随时查看与清理。
