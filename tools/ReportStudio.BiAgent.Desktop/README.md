# ReportStudio BI Agent — 桌面壳（Tauri 2）

`ReportStudio BI Agent` 的轻量桌面界面：Tauri 2 + Vue 3 + Vuetify 3 + Vite，启动内置的 `reportstudio-biagent` 后端 sidecar，通过本机 `127.0.0.1` 的 HTTP + SSE 通信。后端能力与工具详见 [`../ReportStudio.BiAgent/README.md`](../ReportStudio.BiAgent/README.md)。

## 功能界面

- **报告**：一句话输入框（如「出个 2026年1月销售分析报告」），可选「全自动 / 计划确认」与输出格式（HTML / DOCX / PDF / PPTX）；实时显示执行步骤、已保存的定义；`confirm-plan` 模式下展示**报告计划卡片**（标题、报告期、数据来源、指标口径、章节结构、假设与待澄清问题）供确认或填写修改意见/取消；完成后展示结论与产物（HTML 内嵌预览、用系统应用打开、打开所在文件夹）；支持历史会话与继续追问。
- **数据源**：管理数据库连接（SQLite / PostgreSQL / MySQL / SQL Server / ClickHouse 等），支持添加、编辑、测试、删除；连接串只写不读，仅保存在本机工作区。
- **知识库**：添加文件 / 文件夹（复制到 `knowledge/`）、删除文档、增量 / 强制重建索引；查看文档数、分块数、向量化进度与 Embedding 状态。
- **设置**：对话模型内置国内外常见服务商预设（DeepSeek、通义千问/百炼、智谱 GLM、Kimi、硅基流动、火山方舟、腾讯混元、百度千帆、MiniMax、OpenAI、Anthropic Claude、Google Gemini、OpenRouter、Mistral、xAI、Groq、Ollama / LM Studio / vLLM 等），下拉选择后自动填入 Base URL 与推荐模型，只需填写 API Key；模型名可自由输入或从推荐选择，也可切到「自定义」手动填写。Embedding 同样提供服务商预设或留空复用对话模型配置：本地 Ollama 提供 `qwen3-embedding:0.6b`（默认，中文首选）/ `4b` / `8b`、`bge-m3`、`embeddinggemma`、`nomic-embed-text`，硅基流动提供 `Qwen/Qwen3-Embedding-0.6B` / `4B` / `8B` 与 `BAAI/bge-m3`、`BAAI/bge-large-zh-v1.5`；中文知识库建议 Qwen3-Embedding 或 bge-m3，更换 Embedding 模型后需重建知识库索引；另有默认自动化程度、默认输出格式、步数 / 温度 / 超时、额外工作区指令；可测试对话模型与 Embedding 连通性；API Key 仅写不读。

## 环境要求

- Node.js 20+ 与 Yarn 1.x
- .NET 11 SDK（构建 / 运行后端 sidecar）
- Rust（rustup，stable，MSVC 工具链）与 Visual Studio C++ Build Tools（MSVC v143 + Windows SDK）——仅 Tauri 桌面打包需要
- WebView2 Runtime（Windows 10/11 已内置）

Windows 上可用 winget 安装工具链：

```powershell
winget install --id Rustlang.Rustup -e
winget install --id Microsoft.VisualStudio.2022.BuildTools -e
# 然后在「Visual Studio Installer」中为 Build Tools 勾选「使用 C++ 的桌面开发」工作负载（或执行：
#   setup.exe modify --installPath "...\BuildTools" --add Microsoft.VisualStudio.Workload.VCTools --includeRecommended）
```

## 开发

### 方式一：浏览器联调（不需要 Rust）

```powershell
# 1) 构建并启动本地后端（用 * 表示任意 --dev-cors 来源）
dotnet build tools\ReportStudio.BiAgent\ReportStudio.BiAgent.csproj -c Release
tools\ReportStudio.BiAgent\bin\Release\net11.0\reportstudio-biagent.exe serve `
  --dir D:\bi-workspace --port 5273 --token dev-token --dev-cors

# 2) 启动前端（默认读取 http://127.0.0.1:5273 与 token dev-token，可用 VITE_BIAGENT_URL / VITE_BIAGENT_TOKEN 覆盖）
cd tools\ReportStudio.BiAgent.Desktop
yarn install
yarn dev        # http://localhost:1420
```

### 方式二：Tauri 开发窗口

```powershell
# 先构建后端（Tauri 会从 tools/ReportStudio.BiAgent/bin/Release|Debug/net11.0 查找 sidecar，
# 或用环境变量 BIAGENT_SERVER_EXE 指定可执行文件）
dotnet build tools\ReportStudio.BiAgent\ReportStudio.BiAgent.csproj -c Release

cd tools\ReportStudio.BiAgent.Desktop
yarn install
yarn tauri dev
```

Rust 宿主会在启动时：

1. 生成一次性随机 token，启动 `reportstudio-biagent serve --dir <工作区> --port 0 --token <token>`（Windows 下隐藏控制台窗口）；
2. 读取后端 stdout 的握手行 `BIAGENT_READY {"port":...,"token":...,"workspace":...}` 并保存连接信息；
3. 前端轮询 `backend_status` 命令拿到 `{baseUrl, token, workspace}` 后调用本地 API 并通过 `fetch` 流读取 SSE（带 Bearer 头）；
4. 应用退出时结束 sidecar 进程。

## 工作区位置

- 默认：`文档\ReportStudioBiAgent`（例如 `C:\Users\<你>\Documents\ReportStudioBiAgent`）
- **界面设置**：本地模式「设置 → 工作区」可点击「选择目录…」或直接输入绝对路径，点击「应用」后保存到应用配置目录的 `workspace.json`（与 `mode.json` 同目录），桌面宿主会结束旧 sidecar、以新的 `--dir` 重启并重新加载页面；「恢复默认」清除该配置。切换工作区不会复制或删除数据，不同工作区的数据源、知识库、报告与会话相互独立。也可点击「应用」创建尚不存在的新目录（要求可写，不允许磁盘根目录）。
- 优先级：环境变量 `BIAGENT_WORKSPACE`（最高，设置后界面中的目录设置显示为不可用）→ `workspace.json` → 默认目录。仍可用环境变量 `BIAGENT_WORKSPACE` 或 CLI 的 `--dir` 指向同一目录互通。
- sidecar 可执行文件查找顺序：`BIAGENT_SERVER_EXE` → 应用资源目录 `binaries/biagent-server/reportstudio-biagent.exe`（安装包内）→ 可执行文件同目录 → 开发目录 `tools/ReportStudio.BiAgent/bin/{Release,Debug}/net11.0`。

## 打包

```powershell
cd tools\ReportStudio.BiAgent.Desktop
yarn install

# 1) 发布自包含后端到 src-tauri\binaries\biagent-server（DuckDB / SQLite 等原生库随目录一起打包）
pwsh -File scripts\prepare-backend.ps1        # 或 Windows PowerShell: powershell -ExecutionPolicy Bypass -File scripts\prepare-backend.ps1

# 2) 构建桌面安装包（NSIS）
$env:Path = "$env:USERPROFILE\.cargo\bin;$env:Path"
yarn tauri build
```

> 如果打包时下载 Tauri 的 NSIS / WiX 工具很慢或失败（GitHub 网络受限），可设置镜像后再执行 `yarn tauri build`：
> `$env:TAURI_BUNDLER_TOOLS_GITHUB_MIRROR = 'https://gh-proxy.com/'`（前缀式镜像）。Rust 依赖下载慢时可在 `~/.cargo/config.toml` 配置 crates.io 镜像（例如 `sparse+https://rsproxy.cn/index/`）。

- 产物：`src-tauri\target\release\reportstudio-biagent-desktop.exe` 与 `src-tauri\target\release\bundle\nsis\ReportStudio BI Agent_0.1.0_x64-setup.exe`。
- `src-tauri\tauri.conf.json` 的 `bundle.resources` 会把 `binaries/biagent-server/*` 一起打入安装包；`capabilities/default.json` 仅授予窗口默认权限、文件对话框与打开/定位本地文件（opener）权限。
- 图标源文件：`src-tauri/app-icon.png`（由 `yarn tauri icon` 生成 `src-tauri/icons/*`）。

## 企业模式（桌面企业模式外壳）

桌面应用支持两种启动模式，保存在应用配置目录的 `mode.json`（`{ "mode": "local" | "enterprise", "serverUrl": "https://..." }`）：

- **本地工作区（默认）**：启动本地 sidecar，行为与原来完全一致。
- **企业服务器**：不启动本地 sidecar、不读写本地工作区；连接企业服务器，通过系统浏览器完成 OAuth2 Authorization Code + PKCE 登录（服务端登录页对接 OpenLDAP）。

实现要点：

- **登录流程**：Rust 端在 `127.0.0.1` 随机端口监听一次性回调（`oauth_callback_start` / `oauth_callback_wait` / `oauth_callback_cancel`），通过 `oauth_open_browser` 用系统浏览器打开授权页；PKCE `code_verifier` / `state` 由 Web Crypto 生成，回调校验 `state` 后用授权码换取令牌（Authorization Code + PKCE S256）。
- **令牌存储**：access token 仅保存在 Webview 内存；refresh token 通过 Rust `secret_set/get/delete` 存入 **Windows 凭据管理器**（服务名 `ReportStudio.BiAgent.Desktop`，账户键 `enterprise:refresh_token:<服务器地址>`，Rust 仅接受 `enterprise:` 前缀的键）。刷新令牌时如服务端轮换则写回新值；`invalid_grant` 时清除并要求重新登录。启动时先尝试静默刷新，失败则显示登录页。
- **服务端契约**（企业服务端需实现）：
  - `GET  /oauth/authorize?response_type=code&client_id=reportstudio-desktop&redirect_uri=...&scope=openid%20profile&state=...&code_challenge=...&code_challenge_method=S256`：登录页，成功后 302 到 `redirect_uri?code=...&state=...`，失败带 `error` / `error_description`。
  - `POST /oauth/token`（`application/x-www-form-urlencoded`）：`grant_type=authorization_code`（`code`、`redirect_uri`、`client_id`、`code_verifier`）或 `grant_type=refresh_token`（`refresh_token`、`client_id`），返回标准 `{ access_token, token_type, expires_in, refresh_token }`。
  - `/api/**` 与本地后端返回结构一致，使用 Bearer access token 鉴权；需允许 Tauri Webview 来源的 CORS（`tauri://localhost`、`http://tauri.localhost`、`https://tauri.localhost`）。
  - `POST /api/knowledge/files`：企业模式下桌面端以 `multipart/form-data`（字段 `files`，可多个）上传，而不是提交本机路径。
  - 报告文件仍通过 `GET /api/runs/{runId}/files/{name}` 下载；桌面端在企业模式下不会直接打开服务端路径：HTML「预览」用 Blob 在 iframe 中显示；「打开」把带鉴权下载的 Blob 通过 Rust `open_report_temp_file` 保存到 `%TEMP%\ReportStudioBiAgent\reports\<时间戳>-<文件名>` 后调用系统默认应用打开（仅允许 html/htm/docx/pdf/pptx，≤256MB；打开前尽力清理超过 24 小时的临时报告）。
- **设置页瘦身**：企业模式隐藏模型 / Embedding / 工作区配置，只提交运行偏好（自动化程度、格式、步数、温度、超时、额外指令）；模型与密钥由租户管理员在服务端管理。
- **知识库上传**：企业模式下「添加文件 / 文件夹」通过 Rust `collect_knowledge_paths` 展开（最多 200 个、单个文件 ≤ 64MB、仅支持的扩展名），`read_knowledge_file` 读取字节后由前端组装 multipart 上传（本地 BiAgent 服务端同样支持该 multipart 路由，可用于联调；本地知识库单文件上限 30MB）。
- **运行模式切换**：设置页「运行模式」卡片（本地模式可填企业地址切换；登录页可随时切回本地工作区）；切换后 Webview 重新加载。浏览器开发模式固定使用 `VITE_BIAGENT_URL` 本地后端。
- **CSP**：`connect-src` 在原有 loopback 基础上允许 `https:`，以连接任意企业服务器地址（地址校验要求 `https://`，仅本机调试允许 `http://localhost` / `http://127.0.0.1`）。

## 安全说明

- 后端只监听 `127.0.0.1` 的随机端口并要求每次启动随机生成的 Bearer token；CSP 仅允许连接本机地址与预览用的 `blob:` iframe。
- API Key 只写不读；数据库连接串只保存在工作区 `data/` 目录，工具结果与模型上下文不包含凭据。
- 数据库查询只读；报告与定义只写入工作区目录。
- HTML 报告通过 `blob:` URL 在 `sandbox="allow-scripts"` 的 iframe 中预览，不获得对应用页面的访问权限。

## 校验

```powershell
yarn lint     # ESLint
yarn test     # Vitest（SSE 解析与格式化工具）
yarn build    # vue-tsc 类型检查 + Vite 构建
```

后端测试见 `tests/ReportStudio.Tests/BiAgent*.cs`（`dotnet test ... --filter "FullyQualifiedName~BiAgent"`）。
