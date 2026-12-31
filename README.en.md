# ReportStudio

[English](README.en.md) | [简体中文](README.md)

[![CI](https://github.com/aotian0398/ReportStudio/actions/workflows/ci.yml/badge.svg)](https://github.com/aotian0398/ReportStudio/actions/workflows/ci.yml)
[![CodeQL](https://github.com/aotian0398/ReportStudio/actions/workflows/codeql.yml/badge.svg)](https://github.com/aotian0398/ReportStudio/actions/workflows/codeql.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

**ReportStudio** (报告工坊) is a self-hosted platform that automates recurring report delivery for enterprises, utilities and government organizations. It turns "that weekly or monthly report with the fixed layout" from manual number-crunching into an automatic job:

- Definitions are captured once (data source → metric → table) and reused everywhere. Change a definition and every report that uses it follows.
- "Last period" and "same period last year" become repeatable snapshot comparisons.
- Deliverables are templates (Word, PowerPoint, HTML). The layout is preserved; only the numbers change.
- Reports are generated and delivered automatically on a daily, weekly or monthly schedule, and a metric that crosses a threshold raises an alert.
- An optional **AI assistant** helps with natural-language modeling, report/dashboard analysis, template drafts and ad-hoc data questions — every number is still computed by the deterministic engine.

It is deliberately not an exploratory BI tool. It focuses on metric governance, auditability, layout fidelity and periodic delivery.

> The full reference documentation is written in Chinese — see [README.md](README.md). This page is an English overview of the same project. The web interface supports Simplified Chinese and English with an in-app language switcher.

## At a glance

**30-second demo: pick a template → fill in the parameters → submit → download**

![Generating a report](docs/images/demo-generate.gif)

| Data sources | Metrics (with folders and colour rules) |
| --- | --- |
| ![Data sources](docs/images/datasources.png) | ![Metrics](docs/images/metrics.png) |

| Report designer (number, chart, table and text cards) | Exported offline HTML |
| --- | --- |
| ![Report designer](docs/images/dashboard-designer.png) | ![Report export](docs/images/dashboard-export.png) |

**A generated Word report (first page)**

![Word report](docs/images/word-report.png)

The report above was generated from the bundled sample template (DOCX → PDF → screenshot). The report number and the reporting period come from parameters, the figures in the body ("186 台 / 153 台 / 82.26%") come from metrics, and the detail table is expanded by a `{{#t:…}}` loop.

## Feature overview

| Module | Capabilities |
| --- | --- |
| Data access | Excel (`.xlsx` / `.xlsm`, multi-file merge and folder-pattern import), MySQL / MariaDB, PostgreSQL, SQLite, derived SQL data sources, hand-typed tables |
| Data preparation | Column type overrides, computed columns, column selection, row filters, WHERE fragments, custom SQL, filter / pre-aggregation / metric pushdown |
| Metrics | Sum, count, distinct count, average, min / max, concat, first / last; filters, grouping into series, derived expressions (27+ functions), SQL metrics |
| Tables | Detail and grouped summary tables, multi-source joins, tables built on other tables, SQL mode, expression columns, totals rows, previous-period / year-on-year comparison columns, column widths and order, conditional colouring |
| Report delivery | Word tags, table loops and native charts; HTML; PPTX; conditional prefixes and suffixes, conditional font colour, snapshot comparison |
| Report designer | Multiple canvases, 6 card types, 13 chart types, parameter input cards, cross-chart filtering (multi-select, across canvases), paper presets, rulers and guides, offline HTML / PDF / PNG export |
| Automation | Schedules (daily / weekly / monthly: generate a report and deliver it by email or WeCom), metric threshold alerts (including period comparisons), metric snapshots (manual saves plus scheduled captures) |
| Enterprise | Multi-tenancy, projects and folders, project-level parameters, row-level security, platform users and API keys, rate limiting, job and snapshot history |
| AI assistant (optional) | Natural-language modeling drafts (metric/table/datasource/dashboard, validated by the real engine), report/dashboard analysis, metric-change explanations, metric snapshot history and trend analysis, chart advice, HTML/DOCX template drafts, and read-only SQL ad-hoc questions — all tools run inside the caller's tenant and row-security scope |
| Interface | Vue 3 + Vuetify, light / dark / system themes, accent colours, optional "liquid glass" skin |

## AI assistant (optional agent layer)

The `/agent` page is an optional tool-calling layer on top of the deterministic engines. Configure any OpenAI-compatible `/chat/completions` provider with `Agent:BaseUrl`, `Agent:ApiKey` and `Agent:Model` (or `Agent__BaseUrl`, `Agent__ApiKey`, `Agent__Model`); leaving the model empty keeps the assistant unavailable with a setup hint, not an error at startup.

- Tools read the workspace, preview data sources/tables, evaluate metrics, run one read-only DuckDB `SELECT`/`WITH` over explicitly listed data sources, validate draft definitions, and create HTML/DOCX template drafts. DOCX template outlines may contain a standalone `{{chart:type|metricIds|title}}` line (type: `bar` / `barh` / `line` / `area` / `pie` / `doughnut`); it becomes a native Word chart whose series carry `{{m:id}}` tags, filled with real series data by ChartUpdater at render time. Template copy is written as polished business prose (executive summary, section lead-ins, chart interpretation and recommendations) with every dynamic fact as a placeholder — never hard-coded numbers or period-specific conclusions. DOCX drafts are professionally styled by `DocxDraftBuilder`: the model only writes Markdown semantics (`#` / `##` / `###` headings, paragraphs, `- ` bullets, `1. ` numbered lists, pipe tables, `> ` callouts, `---` dividers, `*italic*`, inline code) while the server deterministically adds a cover page, a table of contents (fields update on open), heading 1–3 styles with outline levels, a two-character first-line indent on body paragraphs (`Body Text` style, `firstLineChars=200`; headings, lists, tables and callouts stay flush), real bullet/numbering lists, banded tables with a primary-coloured repeating header row and content-sized columns, callout boxes, framed charts, a running header and a `第 X 页 / 共 Y 页` footer (no header/footer on the cover). Pick a look with the tool's `style` parameter: `default` (teal), `business` (blue), `tech` (cyan) or `warm` (orange); all presets keep body and header text at WCAG AA (>= 4.5) contrast and recolour the chart series, axes and gridlines. ReportStudio tags stay plain text, so scanning and rendering are unchanged.
- **Metric history and trend analysis.** `list_metric_snapshots` shows which metric snapshots exist for a project / metric / date window; `get_metric_history` returns engine-computed facts for up to 8 metrics — each snapshot's actual value, delta and percent change, first/last change, min/max, average, up/down counts, longest runs, largest single rise/drop, a linear trend slope and R² when there are at least 3 valid numeric points, category changes for series metrics, and data-quality warnings (missing captures, failed evaluations, parameter changes, duplicate business dates, too few points). The model only interprets these facts: it must cite values, dates and snapshot names, separate observations from possible causes and hypotheses, and say plainly when history is missing or insufficient instead of inventing data. A "Metric history" table card shows the underlying snapshot points behind the answer.
- **AI dashboard layout.** `arrange_dashboard` takes a saved dashboard `id` (or an unsaved `definition`), an optional `canvasId` (default the start canvas; other canvases stay unchanged) and an optional `plan` — `{ "rows": [{ "height"?: px, "cards": [{ "cardId": "...", "span"?: 1-24 }] }] }` listed top to bottom, where `span` is a relative column weight (four KPIs at span 3; a main trend at 8 beside a ranking at 4; title / filter strips, detail tables and wide trend charts as full rows). Without `plan` the engine arranges automatically by card type (KPI row, chart pairs, full-width tables); cards missing from the plan are appended in automatic rows and never dropped. The model never writes coordinates: `DashboardLayoutEngine` computes equal-height rows that stretch to the usable width and scale to fit the canvas without overlap or overflow, and the tool returns a saveable dashboard draft card (the stored dashboard is untouched) with a wireframe layout preview of the start canvas. `POST /api/dashboards/auto-layout` accepts the same `plan`.
- **AI dashboard styling.** `style_dashboard` takes a saved dashboard `id` (or an unsaved `definition`), an optional `preset` (`default` fresh teal, `business` blue, `cockpit` dark slate, `warm` orange on cream), optional `tokens` overrides and an optional `canvasId` (omitted = whole report, including the canvas background). The server accepts hex colours only and guards readability: when the text token has less than WCAG AA (4.5) contrast on the card surface it is replaced by contrast-safe ink and a warning is returned to the model. The resolved tokens are stored on the draft dashboard's `theme` and applied deterministically by `DashboardThemeApplier` to cards (canvas background, card surface / border / text, radius, padding, shadow, font, chart primary and series palette); a saveable dashboard draft card is returned and the stored dashboard stays untouched. The model picks a preset and overrides only a few tokens instead of hand-painting cards.
- **Dashboard from a reference image (screenshot / Figma PNG).** Attach an image in the assistant composer (PNG / JPG / WEBP, up to 8 MB, `Agent:Vision:MaxImageBytes`); it is stored only in the tenant temp directory for 24 hours and never inside a report. A vision model (`Agent:Vision:Model`, inheriting the chat model / base URL / key when left empty) reads it into a structured design spec — style tokens (primary, canvas background, card surface, text, border, radius, padding, shadow, font, chart palette) and top-to-bottom rows of blocks (role, title, relative span, candidate metric/table, chart type) — **never pixel coordinates**. The server then computes the layout with `DashboardLayoutEngine`, applies the tokens with `DashboardThemeApplier`, and binds only real workspace metrics / tables (by exact id or matching name); unmatched regions become text cards instead of invented data. `create_dashboard_from_image` returns a new saveable dashboard draft card (wireframe preview; the stored dashboards are untouched). Its result lists the bound regions and the `unmapped` ones; when the user corrects a binding, call it again with the same `uploadId` and `mapping` (region title -> metric/table id) — the cached design spec is reused without calling the vision model again (`refresh: true` forces re-analysis). The image is not placed in the dashboard and this is not a pixel-perfect clone: the same style and structure are rebuilt with real data. `POST /api/agent/uploads` stores the uploaded image and `/api/agent/status` reports `visionConfigured` / `visionModel`.
- Every tool executes in the current request's tenant and row-security scope. `run_query` and previews return only rows the caller may see; connection strings and handwritten-table rows are never passed as definition details to the model. Data previews and query results needed for a request are sent to the configured model provider.
- Drafts (metric, table, datasource, dashboard, HTML/DOCX template) are returned as review cards; nothing is persisted until the user clicks **Confirm and save** / **Save as template**, which calls the existing API endpoints.
- **Custom headers and session id.** `Agent:Headers` adds static HTTP headers to every model request (config JSON object, or `Agent__Headers__<Name>` env vars; CR/LF are rejected). The browser generates one `ses_…` id per conversation and sends it on every model call as `Agent:SessionHeaderName` (default `x-opencode-session`, required by OpenCode Go; set empty to disable). API callers may pass `sessionId` in the chat body; the response echoes the id. Clearing the chat rotates the id.
- **Saved conversation per account.** Each signed-in account has one conversation per tenant, persisted automatically after every successful exchange (messages, tool steps, draft/query cards). Opening the assistant reloads it with its `sessionId`. `Agent:MaxStoredTurns` (default 20, env `Agent__MaxStoredTurns` / `AGENT_MAX_STORED_TURNS`) keeps only the newest question/answer turns; 0 disables history. Clearing the chat deletes it. History is stored under the tenant's `data/agent/history/<userId>.json` (JSON backend) or in the `agent_conversation` table (PostgreSQL); API-key callers without a signed-in account do not read or write history, and stateless calls without `sessionId` are not saved.
- `GET /api/agent/status` reports availability, the model and `outputSql`; `GET/DELETE /api/agent/history` reads/clears the current account's history in this tenant; `POST /api/agent/chat` takes `{ prompt, history?, project?, sessionId? }` and returns `{ reply, steps, artifacts, sessionId, ... }`. A per-tenant limit (`Limits:AgentPerMinute`, default 10) applies.
- **SQL output & export.** `Agent:OutputSql` (default `true`, env `Agent__OutputSql` / `AGENT_OUTPUT_SQL`) controls whether raw SQL is emitted in query result cards, tool step traces and history; when `false` queries still execute but SQL text is omitted and the prompt instructs the model not to paste it. The page also has a "Show SQL" toggle (persisted in the browser; server-side `false` always hides it). Query result cards can be downloaded as Excel or CSV via `POST /api/agent/export` with `{ format: "xlsx"|"csv", fileName?, data }` where `data` is the card's `columns`/`rows`.

**Local Ollama example:** `Agent:BaseUrl = http://127.0.0.1:11434/v1`, `Agent:Model = qwen3.5:4b`, empty API key. **Context length:** Ollama often loads models with `num_ctx=4096` by default, while the agent's system prompt + 14 tool JSON schemas + tool results usually exceed that (even if the model supports a longer context). Set `OLLAMA_CONTEXT_LENGTH=32768` (or a Model file `PARAMETER num_ctx 32768`) before starting Ollama and restart it; verify `/api/ps` reports the expected `context_length`. Larger context uses more RAM and slows CPU inference; 16384 is a reasonable minimum if memory is tight. The client turns context-length errors into a configuration hint. `Agent:MaxHistoryChars` (default 12000) and `Agent:MaxToolResultChars` (default 6000) bound how much history and tool output is sent per turn (0 = unlimited).

**CPU inference speed tips (Ollama / qwen3.5:4b):** set `Agent:ReasoningEffort = "none"` (already set in the local `appsettings.json`, or `Agent__ReasoningEffort=none`) to skip qwen3.5 thinking output — on this machine a short request returned in ~0.2s with `none` vs ~4.9s when generating 64 thinking tokens. Enable the Intel Arc iGPU with `setx OLLAMA_IGPU_ENABLE 1` and restart Ollama (its log reports `dropping integrated GPU; to enable, set OLLAMA_IGPU_ENABLE=1`); check `/api/ps` for `size_vram > 0`. `Agent:TimeoutSeconds` is set to 180 in the local config; clear old conversations or lower `MaxHistoryMessages` / `MaxHistoryChars` / `MaxToolResultChars` if needed, and set `OLLAMA_KEEP_ALIVE=30m` to avoid reloading the model. If the iGPU/Vulkan path is unstable, remove the variable and fall back to CPU.

OpenCode Go example: `Agent:BaseUrl = https://opencode.ai/inference/go/openai/v1`, `Agent:ApiKey = oc_sk_…`, `Agent:Model = kimi-k3` (the client appends `/chat/completions`). The default session header needs no extra setup.

## Core concepts

```
Project (optionally organised in folders)
  ├─ Parameters   Project-level variables, referenced in SQL as {{p:Name}}
  ├─ Data source  Excel / database / derived SQL / hand-typed → one typed table
  ├─ Metric       An aggregation over a data source: sum / count / avg / …, with filters, grouping or expressions
  ├─ Table        A detail or grouped result set; templates and dashboards share the same definition
  ├─ Template     Word / PPTX / HTML; tags reference metrics, tables, parameters and snapshots
  ├─ Report       Cards on one or more canvases; exported as HTML / PDF / PNG
  ├─ Schedule     Generate and deliver a report on a daily / weekly / monthly rhythm
  └─ Alert        Watch one scalar metric and notify when it crosses a threshold
```

Generating a report = choose a template + fill in the parameters + choose a reporting period → render job → compute metrics and tables → replace the template tags → write a snapshot → produce the files.

## Architecture

```mermaid
flowchart LR
  UI["Browser<br/>Vue 3 + Vuetify"] --> API["ASP.NET Core 11<br/>Minimal API, auth, rate limiting"]
  API --> CORE["ReportStudio.Core<br/>data sources, metrics, tables, rendering, snapshots"]
  SCHED["Schedule and alert workers"] --> CORE
  CORE --> DB[("MySQL / PostgreSQL / SQLite<br/>Excel files")]
  CORE --> STORE[("Definitions, jobs, snapshots<br/>JSON or PostgreSQL")]
  CORE --> FILES[("Templates, reports, uploads<br/>local file store")]
  CORE --> NOTIFY["Email / WeCom notifications"]
```

- **The engine layer has no HTTP dependency.** The same `MetricEngine` and `TableEngine` serve previews, dashboards, template rendering and alerts, so the numbers in a preview and in a report cannot diverge.
- **One process.** The API, the render worker, the scheduler and the alert workers run in a single ASP.NET Core process.
- **One in-memory DuckDB session per request or render.** User-written SQL runs there, with external access disabled.
- **Two storage backends.** JSON files (the default, for a single instance) or PostgreSQL (definitions, jobs and snapshots shared across instances; render jobs are claimed with `FOR UPDATE SKIP LOCKED`).

## Quick start

### Requirements

- Windows 10/11, Linux or macOS. PDF output needs Microsoft Word or LibreOffice. Regenerating the sample template needs Windows and Word.
- .NET 11 SDK or later. The project targets `net11.0` and sets `RollForward=LatestMajor`, so it also runs on newer runtimes.
- Node.js 20 or later, only if you change the frontend. The compiled frontend is committed in `src/ReportStudio.Web/wwwroot`.

### Run

```bash
cd ReportStudio
dotnet build
dotnet run --project src/ReportStudio.Web
```

JSON storage is the default and needs no database. For PostgreSQL set `Storage__Provider=postgres` and `Storage__Postgres__ConnectionString=...` in the environment instead of committing credentials.

Open <http://localhost:5188>:

1. Click **立即注册** (Register) to create an account. **The first registered account becomes the platform administrator.**
2. Later sign-ins use email and password. The session is kept in an HttpOnly cookie.
3. Scripts use an API key (`Authorization: Bearer <key>`). The key of the default tenant is written to `data/system/bootstrap.api-key` on first start.

The port comes from `Urls` in `src/ReportStudio.Web/appsettings.json` and can be overridden:

```bash
dotnet run --project src/ReportStudio.Web --urls http://localhost:8080
```

On first start a `data/` directory is created:

```
data/
  system/
    tenants.json          tenants, members and key hashes
    platform-users.json   platform accounts
    bootstrap.api-key     API key of the default tenant (written once)
    signing.key           secret used to sign download links
  tenants/default/
    data/
      datasources.json    definitions (metrics, tables, templates, dashboards …)
      snapshots/          report snapshots, by template and period
      templates/          uploaded templates (docx / html / pptx)
      uploads/            uploaded xlsx / sqlite files
      reports/            generated reports
    samples/              sample data
```

### Frontend development

```bash
cd frontend
yarn install --frozen-lockfile
yarn dev      # Vite dev server on http://localhost:5173, proxies /api to :5188
yarn build    # writes src/ReportStudio.Web/wwwroot — commit the result
```

> `wwwroot` is committed and served by the backend. After changing `frontend/`, rebuild and commit `wwwroot` as well.

## Docker

The repository includes a `Dockerfile` and `docker-compose.yml`; the image builds the Vue frontend and publishes the ASP.NET Core host:

```bash
cp .env.example .env
# Edit .env: at least set AUTH_ADMIN_TOKEN; add PostgreSQL / SMTP settings when needed
docker compose up -d --build
```

Open <http://localhost:5188>; runtime data is stored in the named volume `reportstudio-data` under `/data`.

- The base image contains the .NET runtime and the Chinese/English UI, and supports DOCX / HTML / PPTX output. **PDF** still needs Microsoft Word or LibreOffice, and dashboard PDF/PNG needs Chromium / Edge / Chrome; extend the `Dockerfile` or configure `Pdf__LibreOfficePath` / `Pdf__ChromiumPath` if you need those.
- Defaults to JSON storage and a single instance; for multiple instances set `Storage__Provider=postgres` and mount shared file storage at the same path.
- `.env` is ignored by `.gitignore`; never commit `Auth__AdminToken`, SMTP credentials or database passwords. Put HTTPS in front of a public deployment, use a strong random `AUTH_ADMIN_TOKEN`, and set `TENANCY_SELF_SIGNUP=false` when open self-registration is not desired. For local-only use bind the port to `127.0.0.1:5188:5188`.
- `Urls` in `appsettings.json` takes precedence over `ASPNETCORE_URLS`; the image overrides it with `--urls http://0.0.0.0:5188`.

## Using it

1. **Data source.** Upload an `.xlsx` file (or connect a database, write SQL over other data sources, or type a small table by hand), choose the sheet and header row, and preview the data.
2. **Metric.** Choose a data source and an aggregation, with optional filters. For ratios, use a derived metric such as `[m_pass] / [m_total]`. Each metric can also set an optional unit (e.g. `台`), shown beside its current value and on number cards; format controls the number only. The sample metrics are seeded with units such as `台` for 送检总数.
3. **Table** (optional). Build a filtered detail list or a grouped summary that several templates can reuse.
4. **Template.** Prepare a Word, HTML or PowerPoint file with tags, upload it, and run **扫描** (Scan) to check that every tag resolves.
5. **Generate.** Pick a template, choose the output formats (DOCX / PDF / PPTX / HTML), fill in the parameters and submit. Reports render in the background; previews and downloads use signed links that expire.

Data sources, metrics, tables and templates are grouped by **project**.

### Relative date parameters

Date parameters accept relative variables and arithmetic in their default values (and supplied values); they are evaluated against the server clock at query / render time:

- Base variables: `现在` / `Now`, `今天` / `Today`, `昨天` / `Yesterday`, `明天` / `Tomorrow`, `本周` / `This week`, `上周` / `Last week`, `下周` / `Next week`, `本月` / `This month`, `上月` / `Last month`, `下月` / `Next month`, `今年` / `This year`, `去年` / `Last year`, `明年` / `Next year`.
- Relative offsets: `前7天` / `-7d`, `后2时` / `+2h`, `前30分钟` / `-30m`, `后30分钟` / `+30m`, `前2个月`, `后1年`, etc. (days, weeks, months, years, hours, minutes, seconds).
- Chained arithmetic: `今天-7天`, `现在+2时`, `本月-1天` (or `Today-7d`, `Now+2h`, `ThisWeek-7d`).
- By default weeks start on Monday, months start on day 1, and the day boundary is 00:00; years still start on January 1. Day/week/month/year offsets are based on today, while hour/minute/second offsets are based on now.
- Per-project cycles are configured in **Period settings** at the top right of the Parameters page (each cycle has its own boundary time):
  - **Day cycle**: day boundary time (`HH:mm`, default `00:00`) + current date; runs from that time today to the same time tomorrow. With `07:00`, before 07:00 `今天` / `Today` still refers to the previous day cycle.
  - **Week cycle**: week start weekday (Monday–Sunday, default Monday) + week boundary time (`HH:mm`, default `00:00`); runs from that weekday/time through the same weekday/time next week, e.g. Thursday 00:00 – next Thursday 00:00.
  - **Month cycle**: month start day (1–31, default 1) + month boundary time (`HH:mm`, default `00:00`); runs from that day/time through the same day/time next month, e.g. the 25th 00:00 – next month 25th 00:00. Before the boundary on the 25th it is still the previous cycle (on Dec 18 `本月` / `This month` resolves to Nov 25); short months clamp to their last day (31 becomes Feb 28/29).
  - When a cycle's boundary time is not `00:00`, resolved values for that cycle (`今天` / `Today`, `本周` / `This week`, `本月` / `This month`, etc.) carry the time part (`2026-12-18 07:00:00`), SQL literals keep it and preview/dashboard inputs switch to datetime controls; with `00:00` they stay date-only. `现在` / `Now` remains the current instant. The configuration is saved per project.
- Values with a time part keep their timestamp in SQL literals (`'yyyy-MM-dd HH:mm:ss'`); preview modals and dashboard parameter cards switch to a datetime-local input for them. Plain dates remain date-only.
- The parameter editor offers suggestions for common variables, validates expressions on save, and all queries, options filters, reports and dashboards use the resolved value without freezing the saved definition.

## Data sources

| Type | ID | How it is read |
| --- | --- | --- |
| Excel | `excel` | Uploaded or workspace file: multiple sheets, multi-level headers, merged cells, total-row handling, multi-file merge, column type overrides |
| MySQL / MariaDB | `mysql` | Connection string: pick a table or write a read-only query |
| PostgreSQL | `postgres` | Connection string: same as MySQL |
| SQLite | `sqlite` | Uploaded `.db` file or connection string |
| Derived | `derived` | SQL over one or more other data sources, executed in DuckDB |
| Hand-typed | `inline` | Columns and rows typed in the UI |

Adding a database type means implementing `IDatabaseProvider` and `ISqlDialect` and registering the provider; the reader, the API and the frontend pick it up automatically.

**Shared database connections.** Define a reusable connection profile once (name, type, project, SQLite file / connection string) under **Database connection → Manage connections** in the datasource editor, then pick it from **Select a saved connection** for any number of datasources. A datasource stores only `ConnectionId`; its type and connection details are resolved from the profile at read time, so editing one profile updates all referencing datasources (and extract cache keys are recomputed). Deleting a connection still referenced by datasources is rejected. API: `GET/POST /api/connections`, `DELETE /api/connections/{id}`; profiles live in the tenant's `connections.json`. Existing datasources with inline connection strings / file paths remain compatible.

**Pushdown.** For database sources, row filters, row-level security rules and optional pre-aggregation (`GROUP BY`) are translated into SQL, so only the rows that are needed leave the database. `{{p:name}}` parameters are supported in the database query SQL, filters, row-security clauses and metric filters, and are rendered with their declared types when the pushed-down SQL is built (simple metric pushdown also merges project parameter defaults); parameterized text LIKE filters with a single placeholder are pushed down too. Simple metrics (`sum`, `count`, `countDistinct`, `avg`, `min`, `max`) are aggregated inside the database; anything more complex falls back to in-memory aggregation with the same results.

**DuckDB runtime limits and diagnostics.** `DuckDb:MemoryLimitMb` (default 0 unlimited), `DuckDb:QueryTimeoutSeconds` (default 0 unlimited), `DuckDb:TempDirectory`, `DuckDb:SlowQueryThresholdMs` (default 0 disabled) and `DuckDb:SlowLogPath` (default `<data>/logs/slow-queries.jsonl`) configure process-wide DuckDB memory/spill limits and a JSON Lines slow-query log (timestamp, SQL, elapsed, rows, error). Treat the log as sensitive.

**Extract prewarm / schedule.** The Extract cache page has a **Prewarm all** action (`POST /api/extracts/prewarm`, optional project filter) that creates missing default-parameter extracts for supported database sources. Set `Extracts:PrewarmIntervalMinutes` (default 0 disabled) to run a background refresh sweep for every tenant; `Extracts:PrewarmInitialDelaySeconds` (default 30) sets the initial delay. Extract `.duckdb-tmp` spill files are purged by the temp-file retention sweep.

**Execution plan.** The table preview dialog has an **Execution plan** action (`POST /api/tables/plan` with `{ table, params }`). It returns the chosen `mode` (`source-sql`, `parquet-extract`, `legacy-memory`), `summary`, participating `sources`, generated `sql` (when pushed down) and `notes` explaining why a fallback was needed, without running a heavy query or creating extracts.

**Query diagnostics and cancellation.** `GET /api/diagnostics/queries` (tenant owner / platform admin) returns the tenant's active DuckDB queries (`id`, SQL, started time, elapsed, canceled), recent query traces, plus current memory limit / timeout / slow threshold; active queries are scoped by the request's tenant. `POST /api/diagnostics/queries/{id}/cancel` explicitly cancels one active query in that tenant via the underlying DuckDB command; failures/timeouts are recorded in recent traces and the slow-query log. The **System → Query diagnostics** page (`/diagnostics`, owner / platform admin only) shows current limits, running queries with cancel actions, and recent query traces with auto-refresh. `DuckDb:QueryTimeoutSeconds` remains the automatic timeout.

**Table pushdown and columnar extracts.** Structured tables over database sources are also pushed down: simple tables (no joins / expression columns / snapshot compare) generate source-database `WHERE` / `GROUP BY` / aggregate / `ORDER BY` / `LIMIT` SQL; tables that need DuckDB expression evaluation, snapshot compare or multi-source joins first create persistent **ZSTD Parquet extracts** by streaming each source query into a temporary DuckDB database (no full C# row materialisation), then execute the existing table SQL over `read_parquet` in an internal trusted DuckDB session. Source column selection, computed columns and RowFilterSql are replayed on the trusted DuckDB view; a single-source custom SQL script also runs on the extract view after the post-processed data is materialised into a local DuckDB table and external file access is permanently disabled for that trusted session (custom SQL combined with multi-source joins still uses the regular path). **Incremental / partitioned extracts.** A database source may set the optional **Incremental partition column** (`IncrementalColumn`). The first access extracts all rows and records the maximum value as a watermark; later accesses query only rows with a greater value and append each batch as a separate Parquet part (`<extractKey>-parts/part-*.parquet`). DuckDB reads all parts through a wildcard. This is append-only: updates, deletes and duplicate watermark values are not detected, and pre-aggregated sources (GroupBy / Aggregates) fall back to the regular path. Incremental extracts share the tenant disk quota and retention cleanup; delete/rebuild removes the whole part directory. Extract files live under `<tenant>/data/extracts/` and are keyed only by fields that change the extraction SQL (datasource id / type / connection and table / query SQL / row limit / pre-aggregation / filters / incremental column / column types used by filters, referenced parameters and types, row-security clauses); metadata edits such as name, description, project, version, UpdatedAt, column snapshot and post-read transforms (SelectedColumns / ComputedColumns / RowFilterSql / CustomSql) reuse the same cache. Preview cache misses only enqueue a background extract when the source has at least `Preview:AutoBuildExtractMinRows` rows (default `5000`; set `0` to auto-build every eligible source); manual refresh, prewarm and table access ignore the threshold. User SQL stays in the external-access-disabled session, and retention removes extracts after `Retention:ExtractDays` (default 30). **Columnar batches.** `ColumnarTable` / `ColumnarBatch` use typed arrays, per-batch dictionary-encoded text and bounded batches; `DatabaseSourceReader.QueryColumnar`, `XlsxService.ReadColumnar` and `TableEngine.BuildColumnar` expose the columnar path. The table export and datasource preview export endpoints (`/api/tables/export`, `/api/datasources/export`) consume columnar results directly with columnar CSV / XLSX exporters. A read-only `TabularTable` view wraps either `TableData` or `ColumnarTable`: HTML / Word template table tags, Word table loops and layout tags, PPTX table shapes, layout resolution/export, layout preview/export APIs, snapshot capture (`RenderTrace` / `SnapshotFactory`), report designer table cards / cross-filtering, table test preview and source column inspection APIs now consume columnar results. `TableData` remains the public API compatibility boundary: metric evaluation (MetricEngine), parameter option resolution, template scanning and table-engine paths that need C# expressions / SQL fallback still read through `TableData`. A **Extract cache** page (`/extracts`) lists tenant extracts with source / project / rows / size / columns / created time, incremental column / watermark / part count and total size vs quota; it can rebuild (`POST /api/extracts/refresh/{sourceId}`, default parameters) and delete (`DELETE /api/extracts/{key}`), with `GET /api/extracts` as the list API. `Extracts:MaxBytesPerTenant` (default 0 = unlimited) enforces a per-tenant extract disk quota; exceeding it falls back to the regular read path or returns a clear error. Retention still removes extracts per `Retention:ExtractDays` / `Retention:TempHours`.

## Template tags (Word)

| Tag | Where | Purpose |
| --- | --- | --- |
| `{{m:ID}}` | Body, header, footer | Inline metric |
| `{{m:ID\|format}}` | Body, header, footer | Inline metric with a format override, e.g. `{{m:m_rate\|0.00%}}` |
| `{{m:ID\|>0:up\|<0:down\|0.00}}` | Body | Conditional prefix; `pre:` and `post:` add fixed text |
| `{{p:name}}` | Anywhere | Template parameter |
| `{{now\|yyyy-MM-dd}}` | Anywhere | Current date and time |
| `{{#t:ID}}` | Template row of a table | Marks the row that is repeated for every data row |
| `{{t:ID.field}}` | Template row | Value of the current row |
| `{{t:ID.__index}}` | Template row | Row number, starting at 1 |
| `{{prev:ID}}` / `{{yoy:ID}}` | Body | Value in the previous period / in the same period last year |
| `{{prevDiff:ID}}` / `{{yoyDiff:ID}}` | Body | Difference to the previous period / to last year |
| `{{prevPct:ID}}` / `{{yoyPct:ID}}` | Body | Rate of change (default format `0.00%`) |
| `{{m:ID}}` | Chart series name or chart title | Binds a series metric to a native chart |

- Word often splits one tag across several runs. The renderer recognises tags across runs and keeps the surrounding formatting.
- Tags can be placed in body text, table cells, headers and footers, but not inside text boxes or content controls.
- A table loop expands one template row per data row; nested loops are not supported.
- Conditional font colour: `{{t:table.defects|color:>100=red,<50=green|#,##0}}`, or `rank:top3=red,bottom3=green` to colour the top and bottom rows of a column.
- Native charts keep their type, colours and legend; only the categories, the values and the embedded workbook are replaced.

**HTML and PPTX templates** use `{{params.name}}`, `{{metric.ID}}` and `{{table.ID}}`. In a PPTX template, a shape that contains only `{{table.ID}}` is replaced by a real table.

## Snapshots and comparisons

Every successful render stores the metrics and tables it used as a snapshot, filed by reporting period (day, week, month, quarter, year or a custom range). Later reports can refer to earlier periods with `{{prev:…}}` and `{{yoy:…}}` tags even after the source files have been replaced, and table definitions can append `_上期` and `_同比` comparison columns. When no matching snapshot exists, the tag renders empty and the job reports a warning instead of inventing a number.

## Metric snapshots and history analysis

The **Metric snapshots** page (sidebar: Workspace → Metric snapshots) saves real evaluations of a project's metric set over time so you can review changes, investigate problems and ask the AI assistant for trend or anomaly analysis. It is separate from report snapshots: report snapshots are stored per template on report generation for period-over-period / year-over-year tags; metric snapshots are project-scoped, template-independent, and never change report-snapshot matching or retention.

- **One snapshot belongs to one project.** By default it captures every metric currently in that project; you can instead tick a subset in the dialog. It stores a name, a data date (defaults to today; month-end dates are allowed), the real save time, a note, and the effective parameter scope used for evaluation (including project defaults).
- **Real engine results only.** Both scalar and series values (by category) are saved. If a metric fails to evaluate, the snapshot records the error and no value — never zero — and the history statistics exclude it; both the history panel and the AI see that failed capture.
- **Manual capture.** Click **Save snapshot** on the Metric snapshots page, or **Save as snapshot** on the Metrics page to open the capture dialog directly.
- **Scheduled snapshots.** Click **Scheduled snapshots** to create a daily / weekly / monthly plan. With **All metrics** selected, each run captures every metric in the project at that time (metrics added later are included automatically); you can also pin a fixed set. Plans show the last run, status and failure reason and support enable / disable, run now, edit and delete.
- **Reviewing history.** The left column lists snapshots; the right side shows every metric in the selected snapshot, and below it a per-metric history: first/last change, range, average, up/down counts, linear trend (slope per 30 days and R² when there are at least 3 valid points), each point's value / change / change %, a small trend chart, and per-category first/latest values and changes for series metrics. Data-quality warnings explicitly call out missing captures, failed evaluations, inconsistent parameters, duplicate business dates and too few valid points.
- **Ask AI.** **Ask AI about this metric** opens the assistant with the project, metric and a suggested question pre-filled (it is not auto-sent, so no model quota is spent unexpectedly). You can also ask directly in the assistant to analyse a metric's recent snapshot changes for anomalies or trends.
- **No invented history.** Only saved snapshots are used; dates that were never captured are not filled or guessed. To add older data, point the datasource back at the old data, capture again, and explain it in the note.

Configuration (`appsettings.json`):

```json
{
  "MetricSnapshots": { "WorkerEnabled": true, "PollSeconds": 30 }
}
```

- The scheduler sweeps every 30 seconds; `LastRunAt` is persisted, so a restart or a multi-instance deployment does not fire the same occurrence twice.
- In a multi-instance deployment only the leader runs the scheduler; set `MetricSnapshots:WorkerEnabled=false` to turn automatic captures off (manual capture, run now and AI history analysis still work).
- Metric snapshots are tenant-scoped: the default JSON backend keeps gzip files plus an index under the tenant's `metric-snapshots/` directory; `Storage:Provider=postgres` uses the `metric_snapshot` table. Tenant isolation and row-security scope apply (a restricted role only sees snapshots within its own scope).

## Table layouts (complex headers / merged cells / paging)

Table layouts are reusable presentation definitions stored separately from data tables (`table-layouts.json`), available under the project tree's **Table layouts** entry:

- A layout grid supports multi-row headers with row/column merges, a detail row template (field bindings plus vertical merge fields so consecutive equal group values share a cell), subtotal rows (grouped by a field with sum / count / count distinct / avg / min / max), a summary row (aggregated over all data) and footer rows (units/notes). Cells can be text, fields or aggregates with alignment, bold/italic, font size, text/background colors and number formats.
- **Generate from table** creates header and detail rows from the selected data table's columns. The grid editor supports merge right/down, split, add/remove columns, move/delete rows and live preview.
- **Cross-tab / pivot dynamic layout**: enable `Pivot` in the designer (up to 4 row fields, one column field, up to 8 value fields with aggregation / label / format, null label, row totals and column totals). At resolve time the engine generates dynamic multi-level headers, data rows and totals rows from the bound table; the static grid is ignored. Pivot layouts work with layout preview, Excel / Word / HTML export, report designer table cards and `{{layout.ID}}` template tags.
- Report designer table cards can pick a **Table layout**; the card then renders that layout while still supporting Start row / Max rows paging, pinned totals and the displayed-row-range note. Without a layout the legacy table rendering is unchanged; the card stores `tableLayoutId`.
- Exports: the layouts list exports `.xlsx` / `.docx` / `.html` (`GET /api/table-layouts/{id}/export?format=xlsx|docx|html`); report designer HTML / PDF / PNG exports render layouts consistently; HTML and Word templates support the `{{layout.IDorName}}` tag (in Word, the paragraph is replaced by a real merged table).
- Limits: static layouts support at most 50 columns, 100 rows and 200 cells per row; one detail template and one summary row; subtotals are single-level. Pivot layouts support at most 4 row fields, 1 column field and 8 value fields, with built-in totals styling rather than per-cell style editing.

## Report designer

The report designer is a free canvas of number, chart, table, text, image and parameter-input cards, with several canvases linked by card clicks. Chart types: bar, horizontal bar, line, area, pie, donut, scatter, bubble, waterfall, funnel, gauge, treemap and heatmap. Charts are drawn as static SVG without a browser-side chart library, so the offline HTML, PDF and PNG exports match what is on screen. Clicking a bar, a pie slice or a heatmap cell filters the other cards on the canvas.

The right-hand Card settings / Canvas settings panel no longer embeds scattered inline hints; all field help is grouped in the “?” button popover at the panel’s top-right (canvas settings, card settings, metric, chart, table, text, image and parameter cards).

**Theme tokens, auto arrange, align/distribute and undo**:

- **Report theme tokens (`theme`)**: a report can carry optional design tokens — `primary` (main accent / first chart series), `accent`, `positive`, `negative`, `background` (canvas), `surface` (card background), `text`, `muted`, `border`, `radius` (0–48), `padding` (0–64), `shadow`, `fontFamily` (`sans` / `serif` / `kai` / `mono`) and `chartColors` (up to 8 series colours). Unset tokens keep the existing look. Canvas settings → Report theme tokens offers presets (Default fresh / Business blue / Dark cockpit / Warm orange), which also fill radius / padding / shadow / font, plus per-token editing including unified padding; Apply to current canvas / Apply to whole report calls `POST /api/dashboards/apply-theme`, which deterministically writes the tokens onto cards (colours, radius, shadow, font, chart primary and series palette) so the designer, preview and HTML / PDF / PNG exports all agree. A surface without an explicit text token gets contrast-safe dark or light ink automatically. The canvas background token only applies with Apply to whole report.
- **Auto arrange (12-column grid engine)**: `DashboardLayoutEngine` is a pure, unit-tested deterministic arranger — it reads cards in their current top-to-bottom, left-to-right order, derives a column span from type and current width (KPI / param cards up to 4 columns, charts at least 4, tables and wide text full width), packs rows with equal heights, stretches each row to the usable width, shrinks gaps and then scales row heights when the stack would overflow, and never overlaps or leaves the canvas. `POST /api/dashboards/auto-layout` takes the unsaved report and canvas id and returns new `x / y / w / h` per card without saving; the designer’s Auto arrange button applies the result and can be undone. Later AI layout only proposes roles / order / spans — pixels always come from this engine.
- **Align & distribute**: Ctrl / Cmd+click cards to multi-select (the primary card stays in the right panel); two or more cards can align left / centre / right / top / middle / bottom, three or more can be distributed evenly horizontally or vertically, and results always stay inside the canvas (`frontend/src/lib/dashboardGeometry.ts`).
- **Undo / redo**: the designer keeps up to 50 snapshots (a drag, resize or property edit burst is one step), available from toolbar buttons and `Ctrl+Z` / `Ctrl+Shift+Z` / `Ctrl+Y`; saving or reloading resets the history baseline.

Canvas units can be switched between `px` and millimetres (`mm`) in both New report and Canvas settings; width/height, ruler ticks, card coordinates and guide coordinates follow the chosen unit while geometry is still stored in CSS pixels (96 DPI). Paper presets include A4 / A3 / A5 / B4 / B5 / Letter / Legal in portrait and landscape using real millimetre sizes (A4 portrait 210×297 mm ≈ 793.7×1122.52 px, B5 176×250 mm, etc.). While editing, rulers appear above and to the left of the canvas; drag from a ruler onto the canvas to create guides, or add, edit and delete them in the right panel. Cards snap to guides when dragged or resized. Guide lines are stored in the report's `guides` field and are hidden in preview and exports. Card borders support a Border mode: Follow theme (adapts to light/dark via `--rs-dash-card-border`), Primary color (`--rs-primary`) or Custom border color, mirrored in HTML / PDF / PNG exports. Table cards support Start row (1-based) and Max rows: to split one table across pages/canvases, place the same table card on each page with different start rows — e.g. with 10 rows per page, page 1 uses start 1 and page 2 uses start 11. The totals row remains pinned to the top or bottom on every page, and the card note shows the displayed data-row range. Table cards support separate title/cell alignment (left / center / right) and per-column show checkboxes (hidden columns are ignored by rendering, scrolling and frozen-column offsets). Table sorting applies only to data rows; the totals row stays pinned to the top or bottom according to its Position setting, is never sorted or dropped by preview / card row limits, and is rendered bold. Totals rows generated by SQL itself (a label such as 合计 / 总计 / 小计 / Total / Subtotal in the first four cells) are detected automatically, pinned to the bottom and bolded, so chart refreshes, sorting, pagination and filters never move them into the middle. Chart cards support title alignment, plus legend position (auto / top / right / bottom / left) and legend distance from each card edge (0–2000 px) for multi-series and pie/donut charts. Multi-series bar / horizontal-bar / line / area charts can set individual colors for every subsequent series (the first uses the primary color); line and area charts can enable smooth curve fitting, with the same output in the web preview and HTML / PDF / PNG exports. Distances accept compact shorthand: `l/t/r/b` plus a number (left/top/right/bottom), e.g. `l20,t10,r20,b15`; multiple edges may be separated by `-` or spaces (`l20-t10`), and unspecified edges keep the default 6 px.

Bar, horizontal bar, line and area charts support multiple series: either pick several grouped-series metrics, or pick several numeric value columns from a table sharing one category column. Multi-series charts use the card colour plus the palette cycle, draw a wrapping legend controlled by the Legend toggle, align categories by union (missing values filled with 0), and keep the single-series layout unchanged when only one metric or column is selected.

Excel datasources can also import a local folder: set a **file name match pattern** (wildcards `*` / `?`, comma-separated rules, `{name}` for the datasource name; when empty the datasource name is used), then choose a folder. Matching `.xlsx` / `.xlsm` files (ignoring `~$` Excel locks) are uploaded and sorted by relative path: the first becomes the main file, the rest are merged files; up to 50 files per datasource. The rule is stored as `filePattern` on the datasource.

For a whole project, use **Batch folder match** at the top of the Datasources page: choose a project and a local folder, and every Excel datasource in that project is matched independently by its editable file name rule (or datasource name when empty); matching files are uploaded once and distributed to all matching datasources (first file as main, rest merged). Rules may contain `*` / `?`, `{name}` and comma-separated alternatives; when a rule contains `/` it matches the path relative to the chosen folder with the outermost folder name optional, e.g. `去年/去年同期.xlsx` or `本年/2026年*抢修*.xlsx`. The dialog lists each Excel datasource with its current file count and rule input; saved rules are persisted with the updated datasources. Datasources with no matches stay unchanged, existing file lists are confirmed before replacement, per-datasource matches above 50 are skipped with a notice, and the page shows an updated / unmatched / skipped-or-failed summary.

X-axis category labels on bar, line, area, waterfall and heatmap cards are controlled by **X-axis label skip (0 = all)** in the card properties: `0` (default) shows every category label; setting `N` skips `N` labels after each shown label (one label per `N+1` categories). Only the axis labels are skipped — bars, lines, points and tooltips keep all data — and the card SVG matches the offline HTML / PDF / PNG export.

## Languages and internationalization

The web UI supports Simplified Chinese and English. A language switcher is available on the login / register pages, in the top header after signing in, in the theme settings drawer and in the report designer toolbar. The selection applies immediately and is persisted in `localStorage` under `rs-ui-locale`; Vuetify's built-in labels and date/number formatting follow the same locale.

To add another language, create `frontend/src/i18n/locales/<code>.ts` (for example `ja-JP.ts`) with the same shape as `en-US.ts`:

```ts
import type { LocaleModule } from '../index'

const locale: LocaleModule = {
  meta: {
    code: 'ja-JP',
    name: '日本語',
    englishName: 'Japanese',
    shortLabel: 'JA',
    htmlLang: 'ja',
    vuetify: 'ja', // optional Vuetify locale name; omit to fall back to English
    order: 2,
  },
  messages: {
    // keys are the Chinese source strings; missing keys fall back to Chinese
    '切换语言': '言語を切り替える',
  },
}

export default locale
```

Locale files are discovered automatically by Vite (`import.meta.glob('./locales/*.ts')`), so no code changes are needed — rebuild the frontend and the new language appears in every switcher. `zh-CN.ts` is the source locale (keys are the Chinese text), and `en-US.ts` is the English translation map.

### Server-side localization with Accept-Language

The frontend sends the selected language in the `Accept-Language` header on every API request (including uploads, exports and form posts). The server resolves that header and localizes API responses:

- `LocalizationMiddleware` buffers and translates only `application/json` responses; file downloads, PDF/PNG and other binary responses pass straight through.
- Message-bearing fields are localized: `error`, `message`, `note`, `warnings` / `warning`, `lastMessage`, `displayName`, `connectionHint`, `location` — covering login and validation errors, data source / metric / table preview warnings, snapshot and job warnings, dashboard card errors and tenant administration.
- `Accept-Language` honors q weights (e.g. `en-GB,en;q=0.9,zh-CN;q=0.8` resolves to English); missing or unsupported languages fall back to Chinese. Responses carry `Content-Language`, and Chinese requests have no translation overhead.
- Chinese source messages are the catalog keys; `{0}` placeholders and nested error messages are translated recursively.

Server resources are embedded from `src/ReportStudio.Core/Localization/messages.<code>.json` (for example `messages.en-US.json`). To add a server language, add another `messages.<code>.json` file in that folder: keys are the Chinese source templates (formatted variables use `{0}`, `{1}`) and values are the translated templates. It is discovered and embedded automatically; untranslated keys fall back to Chinese.

## Schedules and alerts

- **Schedules** generate a template daily, weekly or monthly and deliver it by email (SMTP) or to a WeCom (企业微信) group robot. The reporting period is passed to the template as the `period` parameter.
- **Alerts** evaluate one scalar metric on the same rhythm and notify when it crosses a threshold — by default only when the state changes. The message can include the previous-period or year-on-year value taken from the snapshots.

## Security and multi-tenancy

- **Tenants.** Each tenant has its own data directory, API key and definitions. Accounts are email and password (hashed with PBKDF2); the first account is the platform administrator. A tenant has the built-in roles `Owner` and `Member`; the Owner (or a platform administrator) can also create custom roles that are used only for row-level security.
- **Authentication.** The console uses an HttpOnly session cookie; scripts use an API key (`Authorization: Bearer rsk_…` or `X-Api-Key`). Only a salted hash of the key is stored.
- **Row-level security.** A data source can carry role-scoped `WHERE` rules, for example "branch A only sees its own rows". For database sources these rules are pushed down into SQL. Custom roles are deny-by-default: without a matching rule they see no rows. Rules are maintained by the tenant Owner, and reports / schedules / alerts created by a custom role keep that role's row filter.
- **SQL guard rails.** Hand-written SQL must be a single `SELECT` / `WITH` statement (data-source scripts may also use a whitelist of statement types), and DuckDB runs with external access disabled. Use a read-only database account for database sources; connection strings are stored in the tenant's configuration.
- **Downloads** use HMAC-signed links that expire (after 60 minutes by default).
- **Rate limits** are 300 requests and 30 render jobs per tenant per minute by default.
- **Retention** removes reports after 30 days, uploads after 7 days and temporary files after 24 hours (cleaned hourly). Uploads that are still referenced by a data source are kept.

## Configuration

Key settings in `src/ReportStudio.Web/appsettings.json`. Any of them can be overridden with environment variables, for example `Storage__Provider`:

```jsonc
{
  "DataDir": "../../data",
  "Urls": "http://localhost:5188",
  "Storage": {
    "Provider": "json",              // json | postgres
    "Postgres": { "ConnectionString": "", "AutoMigrate": true }
  },
  "Auth": { "AdminToken": "" },      // token for /api/admin — or sign in as a platform administrator
  "Files": { "UrlTtlMinutes": 60 },
  "Limits": { "RequestsPerMinute": 300, "JobsPerMinute": 30 },
  "Retention": { "ReportDays": 30, "UploadDays": 7, "JobDays": 30, "TempHours": 24, "ExtractDays": 30 },
  "Schedules": { "WorkerEnabled": true, "PollSeconds": 30 },
  "Alerts": { "WorkerEnabled": true, "PollSeconds": 30 },
  "Notify": { "Enabled": true, "Smtp": { "Host": "", "Port": 587 } },
  "Snapshots": { "Enabled": true, "MaxTableRows": 20000, "KeepPerTemplate": 60, "KeepMonths": 24 },
  "Pdf": { "LibreOfficePath": "", "ChromiumPath": "", "TimeoutSeconds": 120 },
  "Tenancy": { "SelfSignupCreatesTenant": true, "SeedNewTenants": false }
}
```

## Deployment

- Set `DataDir` to an absolute path on persistent storage, and back up `data/system/` (tenants and the signing key) together with the tenant directories.
- Terminate TLS at a reverse proxy, and set `Auth__AdminToken` to a long random value before exposing the admin API.
- Pass the listen address on the command line, for example `dotnet ReportStudio.Web.dll --urls http://127.0.0.1:5080`. `Urls` in `appsettings.json` takes precedence over the `ASPNETCORE_URLS` environment variable, so setting that variable alone has no effect and the service keeps listening on port 5188.
- **PDF**: Microsoft Word (on Windows, through COM) is used when it is available, otherwise LibreOffice in headless mode (`soffice --convert-to pdf`) on Windows, Linux and macOS. Dashboard PDF and PNG export uses headless Chromium, Edge or Chrome.
- **Several instances**: switch to `Storage:Provider=postgres` so that definitions, jobs and snapshots are shared. Templates, uploads and generated files still need a shared directory that is mounted at the same path on every instance.
- Set the time zone (for example `TZ=Asia/Shanghai`) so that the timestamps in reports are not written in UTC.

```bash
# Publish (Linux example)
cd frontend && yarn install --frozen-lockfile && yarn build && cd ..
dotnet publish src/ReportStudio.Web -c Release -r linux-x64 --self-contained false -o /opt/reportstudio
```

If Nginx serves the frontend directly, keep `try_files $uri $uri/ /index.html;` for the single-page-app routes, and proxy `/api` without changing the path prefix.

## Project layout

```
ReportStudio/
  src/ReportStudio.Core/     Engine layer: data, metrics, tables, dashboards, docx, rendering, storage, tenancy
  src/ReportStudio.Web/      ASP.NET Core host: Minimal APIs, auth, render worker, scheduling, notifications
  frontend/                  Vue 3 + Vuetify single-page app (builds into wwwroot)
  tests/ReportStudio.Tests/  xUnit tests; they run in temp directories and need no database or Word
  tools/TemplateSeed/        Regenerates the sample Word template (needs Word)
  tools/StorageMigrate/      Migrates tenant metadata from JSON to PostgreSQL
  tools/Benchmark/           Generates synthetic SQLite data and benchmarks pushdown / complex layouts / exports (see benchmark/README.md)
  samples/                   Sample workbook and template
  docs/articles/             Implementation notes (Chinese; two of them are also available in English)
```

## Known limitations

- Table loops expand by row. Nested loops, merged template rows and conditional rows are not supported.
- Charts are data-only: the chart type and its formatting come from the template.
- Tags must sit in normal paragraphs or table cells — not in text boxes, header images or content controls.
- Very large tables (multi-source joins, expression columns, totals rows) are still materialised in memory. Narrow them down with filters or pre-aggregation first.
- HTML templates are placeholder-level (no conditionals or loops), and PPTX support is minimal.
- PDF conversion is serialised per process, which limits throughput.

## Development

```bash
dotnet build      # build everything
dotnet test       # run the test suite

# Generate synthetic SQLite data and run the benchmark (default 200k rows; output under benchmark/out)
dotnet run --project tools/Benchmark/ReportStudio.Benchmark.csproj -c Release -- --rows 200000 --iterations 3
```

Set `RS_TEST_PG` to a PostgreSQL connection string to also run the storage and queue tests against a real database. Point it at a scratch database, not a production one.

A GitHub Actions workflow (`.github/workflows/ci.yml`) builds the solution and runs the backend tests on Windows, runs the PostgreSQL tests against a service container on Ubuntu, and builds/type-checks the frontend on Ubuntu on every push and pull request. The frontend job also verifies that the committed `src/ReportStudio.Web/wwwroot` matches the source build.

## Articles

Implementation notes (Chinese): [docs/articles](docs/articles/README.md). Two of them are also available in English:

- [A Word chart keeps two copies of its data](docs/articles/en/04-word-native-charts.md)
- [Why setting `w:color` does not change text colour in Word](docs/articles/en/05-word-text-colour-textfill.md)

## Contributing

Issues and pull requests are welcome. See [CONTRIBUTING.md](CONTRIBUTING.md) for the development setup, pre-submit checks and conventions; report security issues privately as described in [SECURITY.md](SECURITY.md), and follow the [Code of Conduct](CODE_OF_CONDUCT.md) when participating.

## License

Released under the [MIT License](LICENSE). See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for third-party components and fonts, and [CHANGELOG.md](CHANGELOG.md) for changes.
