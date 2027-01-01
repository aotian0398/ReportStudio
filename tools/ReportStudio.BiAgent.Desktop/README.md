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
- 可用环境变量 `BIAGENT_WORKSPACE` 指定其他目录（与 CLI 的 `--dir` 指向同一目录即可互通）。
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
