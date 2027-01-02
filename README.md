# 报告工坊 · ReportStudio

[English](README.en.md) | 简体中文

[![CI](https://github.com/aotian0398/ReportStudio/actions/workflows/ci.yml/badge.svg)](https://github.com/aotian0398/ReportStudio/actions/workflows/ci.yml)
[![CodeQL](https://github.com/aotian0398/ReportStudio/actions/workflows/codeql.yml/badge.svg)](https://github.com/aotian0398/ReportStudio/actions/workflows/codeql.yml)
[![License: MITNC-1.1 (source-available)](https://img.shields.io/badge/License-MITNC--1.1%20source--available-orange.svg)](LICENSE)

面向政企 / 集团的**报表交付自动化平台**：把 Excel / 数据库口径沉淀为可复用定义，通过 Word / PPTX / HTML 模板与报告设计器，按天 / 周 / 月自动生成、推送并保存快照对比。

> 完整使用手册（模板标签、SQL 下推细节、架构、API、已知限制等）见 [README.full.md](README.full.md)（[English full docs](README.en.full.md)）。

## 功能

### 数据接入与加工

- 数据源：Excel（`.xlsx` / `.xlsm`，多工作表、多级表头、多文件合并、隐藏行、合并单元格、合计行）、MySQL / MariaDB、PostgreSQL、SQLite、派生 SQL 数据源、手填表格
- 数据加工：列类型覆盖、计算列、列选择、行筛选、WHERE 片段、自定义 SQL
- 大表优化：筛选 / 行级安全 / 预聚合 / 指标聚合自动下推为 SQL；DuckDB 列式抽取（Parquet 缓存）；读取行数、内存、超时限制

### 指标与表格

- 度量值：求和 / 计数 / 去重计数 / 平均 / 最值 / 串接 / 首末条、筛选条件、分组序列、派生表达式（27+ 函数）、SQL 度量、输出格式
- 表格：明细表、分组汇总表、多来源关联（JOIN）、表上建表、SQL 模式、表达式列、汇总行、上期 / 同比对比列、列宽 / 列顺序、条件着色
- 项目与文件夹管理、项目级参数、参数化查询

### 报告与看板

- 模板：DOCX / PPTX / HTML；支持标签替换、表格循环、条件前缀后缀、条件字体颜色、原生图表、页眉页脚
- 快照对比：每次生成保存指标与表格快照，支持环比 / 同比
- 报告设计器：多画布、数字卡 / 图表 / 表格 / 文本 / 参数输入等卡片、13 种图表、图表联动、离线 HTML / PDF / PNG 导出
- 输出格式：DOCX / PDF / HTML / PPTX

### 自动化与推送

- 定时任务：按天 / 周 / 月生成报告并推送
- 指标告警：阈值越界告警，支持环比 / 同比对比
- 指标快照：按项目手动保存或定时自动保存一组度量值的真实结果，查看历史变化、趋势统计与数据质量提示
- 通知渠道：邮件、企业微信、钉钉、飞书、通用 Webhook（支持订阅配置）

### 多租户与企业治理

- 多租户、平台账号 / API Key、Owner / Member 与自定义行级安全（RLS）角色
- 定义版本历史、乐观锁与冲突检测、审计日志、签名下载链接、请求限流
- Vue 3 + Vuetify 界面：中文 / English、浅色 / 深色 / 跟随系统、主题色换肤、液态玻璃皮肤

### AI 助手（可选）

- 兼容任意 OpenAI `chat/completions` 模型服务（OpenAI、Ollama、vLLM、兼容网关等）
- 自然语言建模（数据源 / 指标 / 表格 / 看板草稿，确认后保存）、报告与看板解读、指标变化解释、HTML / DOCX 模板初稿、只读 SQL 临时取数
- 指标快照历史分析与趋势洞察（`list_metric_snapshots` / `get_metric_history`）：引擎返回逐点变化、趋势统计、序列分类变化与数据质量提示，模型只负责解读，不补造历史
- Agent 工作台增强：模板体检与一键修复（DOCX / HTML / PPTX 占位符校验，另存新模板）、报告自动点评、指标维度归因、告警分诊、敏感字段与行级安全建议、用自然语言生成定时任务 / 告警草稿、一句话生成完整报告包草稿
- 后台工作区巡检（`Agent:Inspection`）：定期检查模板引用、告警、定时任务与指标快照，结果可在 AI 助手「巡检报告」中查看，只给建议不改定义
- 旧报表迁移：上传 DOCX / PPTX / HTML / XLSX 或报告截图，保留原版式映射旧占位符 / 生成模板或内联数据源草稿；「深度模式」启用 Planner → Executor → Reviewer 多 Agent 工作流（规划、执行、复核与有限修订）
- AI 看板自动排版 / 美化 / 按参考图生成，DOCX 模板初稿生成带封面、目录、样式、表格、提示框和原生图表的专业 Word 文档（4 套风格预设）
- 数字、过滤、校验均由确定性引擎完成；模型只负责调用工具，不会自动保存定义
- 独立工程 Agent：`tools/ReportStudio.DevAgent`（`reportstudio-devagent`）可独立对仓库进行搜索、阅读、修改并运行构建测试（默认人工审批 / `--read-only`），详见该目录 README
- 独立 BI 分析 Agent：`tools/ReportStudio.BiAgent`（后端 + CLI）与独立的桌面端仓库 [`biagent`](https://github.com/aotian0398/biagent)（BiAgent，Tauri 桌面壳 + sidecar 源码）——一句话生成完整报告：自主查知识库（关键词 + 向量语义检索）、只读探索数据库、建模核对数字，默认产出 HTML（看板式）+ DOCX（叙述式），支持「全自动 / 计划确认」两种自动化模式；详见各目录 README

## 部署方式

### 环境要求

- **后端**：.NET 11 SDK（运行需要 .NET 11 运行时；项目通过 `RollForward=LatestMajor` 兼容更高主版本运行时）
- **前端**：仓库已包含构建好的 `wwwroot`，只运行后端可跳过；修改前端需要 Node.js 20+ 与 Yarn
- **PDF / 图片导出**：PDF 需要 Microsoft Word（Windows）或 LibreOffice；报告设计器 PDF / PNG 需要 Chromium / Edge / Chrome，可用 `Pdf__LibreOfficePath` / `Pdf__ChromiumPath` 指定
- **系统**：Windows 10/11、Linux、macOS；也提供 Dockerfile 与 docker-compose

### 本地运行

```bash
dotnet build ReportStudio.slnx
dotnet run --project src/ReportStudio.Web
```

打开 <http://localhost:5188>：

1. 首次使用点击「立即注册」，**第一个注册的账号自动成为平台管理员**；
2. 后续使用邮箱 + 密码登录（HttpOnly Cookie）；
3. 程序化调用使用 API Key：`Authorization: Bearer <key>`，默认租户 Key 在 `data/system/bootstrap.api-key`。

默认使用 JSON 存储（单实例，无需数据库）。`DataDir` 默认为项目根目录 `data/`；可通过环境变量 `DataDir` 改为绝对路径，或覆盖监听地址：

```bash
dotnet run --project src/ReportStudio.Web --urls http://localhost:8080
```

> `appsettings.json` 中的 `Urls` 优先级高于 `ASPNETCORE_URLS`，修改监听端口建议使用命令行 `--urls`。

### Docker Compose

```bash
cp .env.example .env
# 按需编辑 .env：至少建议设置 AUTH_ADMIN_TOKEN；需要 PostgreSQL / SMTP / Agent 时再填写对应变量
docker compose up -d --build
```

打开 <http://localhost:5188>，运行数据保存在命名卷 `reportstudio-data` 的 `/data`。

- 基础镜像包含 .NET 运行时与中英文界面，DOCX / HTML / PPTX 可用；**PDF / 报告设计器 PDF、PNG** 需在派生镜像安装 LibreOffice / Chromium，或通过 `Pdf__LibreOfficePath` / `Pdf__ChromiumPath` 指定；
- 默认 JSON 存储、单实例；使用 PostgreSQL 时设置 `STORAGE_PROVIDER=postgres` 与 `STORAGE_POSTGRES_CONNECTION`；
- `.env` 已被 `.gitignore` 忽略，不要把数据库密码、`AUTH_ADMIN_TOKEN`、SMTP 凭据提交到仓库；
- 对公网开放前请在反向代理启用 HTTPS，设置强随机 `AUTH_ADMIN_TOKEN`，并按需关闭自助注册（`TENANCY_SELF_SIGNUP=false`）；本地使用建议将端口映射改为 `127.0.0.1:5188:5188`。

### Linux / 生产部署

```bash
# 1. 构建前端（产物写入 src/ReportStudio.Web/wwwroot）
cd frontend && yarn install --frozen-lockfile && yarn build && cd ..

# 2. 发布后端（目标机需安装 .NET 11 运行时；去掉 --self-contained false 可做自包含）
dotnet publish src/ReportStudio.Web -c Release -r linux-x64 --self-contained false -o /opt/reportstudio
```

systemd 示例：

```ini
[Unit]
Description=ReportStudio
After=network.target

[Service]
WorkingDirectory=/opt/reportstudio
ExecStart=/usr/bin/dotnet /opt/reportstudio/ReportStudio.Web.dll --urls http://127.0.0.1:5080
Environment=DataDir=/var/lib/reportstudio
Environment=TZ=Asia/Shanghai
Environment=Auth__AdminToken=change-me
User=reportstudio
Restart=always

[Install]
WantedBy=multi-user.target
```

Nginx 反向代理（TLS 在代理层终止）：

```nginx
server {
  listen 443 ssl;
  server_name reports.example.com;
  client_max_body_size 64m;

  location / {
    proxy_pass http://127.0.0.1:5080;
    proxy_set_header Host $host;
    proxy_set_header X-Forwarded-Proto $scheme;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
  }
}
```

部署注意事项：

- `DataDir` 必须显式设为**绝对路径**并保证运行账号可读写；`data/system/`（租户表、账号、签名密钥、DataProtection 密钥环）与租户目录必须纳入备份；
- 反向代理 `/api` 时保留前缀：`proxy_pass http://127.0.0.1:5080;`（不要写成 `.../api/;`）；
- 直接访问或刷新 `/login`、`/generate` 等 SPA 路由需要由后端或 Nginx 的 `try_files $uri $uri/ /index.html;` 兜底；
- 时区建议设置 `TZ=Asia/Shanghai`；PDF 依赖 LibreOffice/Word，报告设计器 PDF/PNG 依赖 Chromium/Edge/Chrome；
- 生产环境建议按需设置 `Auth__CookieSecurePolicy=Always`、`Security__VerifyOrigin=true`，并限制上传大小（默认 64 MB）与访问来源。

### 可选：PostgreSQL 存储与迁移

默认 JSON 文件存储适合单实例。需要 PostgreSQL 时设置：

```bash
Storage__Provider=postgres
Storage__Postgres__ConnectionString="Host=127.0.0.1;Port=5432;Database=report_studio;Username=postgres;Password=***"
```

从现有 JSON 数据迁移（先停止应用并备份 `data/`；迁移是幂等 upsert，切换后不要再反复执行）：

```powershell
dotnet run --project tools\StorageMigrate -- --data data `
  --connection "Host=127.0.0.1;Port=5432;Database=report_studio;Username=postgres;Password=***" --create-db
```

切换后 `GET /api/health` 的 `storage` 应显示 `postgres`；JSON 文件保留用于回退。更详细的存储说明、API、模板标签与架构请见 [README.full.md](README.full.md)。

### 主要配置项

完整配置见 [.env.example](.env.example) 与 `src/ReportStudio.Web/appsettings.json`，常用环境变量：

| 环境变量 | 说明 |
| --- | --- |
| `DataDir` | 运行数据目录（生产建议绝对路径并持久化/备份） |
| `STORAGE_PROVIDER` / `Storage__Provider` | `json`（默认）或 `postgres` |
| `STORAGE_POSTGRES_CONNECTION` / `Storage__Postgres__ConnectionString` | PostgreSQL 连接串 |
| `AUTH_ADMIN_TOKEN` / `Auth__AdminToken` | 管理接口令牌（生产必须设置强随机值） |
| `AUTH_COOKIE_SECURE_POLICY` | 反向代理 HTTPS 后建议设为 `Always` |
| `TENANCY_SELF_SIGNUP` | 是否允许自助注册（按需关闭） |
| `PDF_LIBREOFFICE_PATH` / `Pdf__LibreOfficePath` | LibreOffice `soffice` 路径（自动查找失败时） |
| `PDF_CHROMIUM_PATH` / `Pdf__ChromiumPath` | Chromium / Edge / Chrome 路径 |
| `AGENT_ENABLED` / `AGENT_BASE_URL` / `AGENT_API_KEY` / `AGENT_MODEL` | 可选 AI 助手配置 |
| `NOTIFY_SMTP_*` / `Notify__Smtp__*` | 可选邮件通知配置 |

## 许可证

本项目以 **MIT + No Capture License（MITNC-1.1）** 发布，SPDX：`LicenseRef-MITNC-1.1`，属于源码可用（source-available）许可而非 OSI 开源许可。完整文本见 [LICENSE](LICENSE)，第三方组件声明见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
