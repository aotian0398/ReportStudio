# ReportStudio

English | [简体中文](README.md)

[![CI](https://github.com/aotian0398/ReportStudio/actions/workflows/ci.yml/badge.svg)](https://github.com/aotian0398/ReportStudio/actions/workflows/ci.yml)
[![CodeQL](https://github.com/aotian0398/ReportStudio/actions/workflows/codeql.yml/badge.svg)](https://github.com/aotian0398/ReportStudio/actions/workflows/codeql.yml)
[![License: MITNC-1.1 (source-available)](https://img.shields.io/badge/License-MITNC--1.1%20source--available-orange.svg)](LICENSE)

A reporting delivery automation platform for enterprises: model Excel/database metrics as reusable definitions, then generate, schedule, notify and snapshot-compare Word / PPTX / HTML reports and dashboards.

> Full manual (template tags, SQL pushdown details, architecture, API, known limitations) is in [README.en.full.md](README.en.full.md)（[完整中文文档](README.full.md)）.

## Features

### Data sources and preparation

- Data sources: Excel (`.xlsx` / `.xlsm`, multiple sheets, multi-row headers, merging multiple files, hidden rows, merged cells, total rows), MySQL / MariaDB, PostgreSQL, SQLite, derived SQL sources, inline tables
- Preparation: column type overrides, computed columns, column selection, row filters, WHERE fragments, custom SQL
- Large-table support: filters / row-level security / pre-aggregation / metric aggregation pushed down to SQL; DuckDB columnar extracts (Parquet cache); row/memory/timeout limits

### Metrics and tables

- Metrics: sum / count / count distinct / average / min / max / concat / first / last, filters, grouped series, derived expressions (27+ functions), SQL metrics, number formats
- Tables: detail and grouped summary tables, multi-source joins, table-on-table, SQL mode, expression columns, summary rows, previous-period / YoY comparison columns, column width/order, conditional formatting
- Projects and folders, project-level parameters, parameterized queries

### Reports and dashboards

- Templates: DOCX / PPTX / HTML; tag replacement, table loops, conditional prefixes/suffixes, conditional font colors, native Word charts, headers and footers
- Snapshots and comparisons: each render saves metric/table snapshots; period-over-period and YoY comparisons
- Report designer: multiple canvases, KPI/chart/table/text/parameter cards, 13 chart types, chart cross-filtering, offline HTML / PDF / PNG export
- Output formats: DOCX / PDF / HTML / PPTX

### Automation and notifications

- Schedules: daily / weekly / monthly report generation with delivery
- Metric alerts: threshold alerts with previous-period and YoY comparisons
- Metric snapshots: save a project's metric set manually or on a daily / weekly / monthly schedule, then review history, trend statistics and data-quality warnings
- Notification channels: email, WeCom, DingTalk, Feishu, generic Webhook (subscription based)

### Multi-tenancy and governance

- Multi-tenant, platform users / API keys, Owner / Member and custom row-level security (RLS) roles
- Definition version history, optimistic locking and conflict detection, audit log, signed download links, rate limiting
- Vue 3 + Vuetify UI: Chinese / English, light / dark / system themes, accent colors, liquid glass skin

### AI assistant (optional)

- Works with any OpenAI-compatible `chat/completions` provider (OpenAI, Ollama, vLLM, gateways, etc.)
- Natural-language modeling (drafts for data sources / metrics / tables / dashboards, saved only after confirmation), report/dashboard explanations, metric change analysis, HTML / DOCX template drafts, read-only SQL queries
- Metric snapshot history and trend analysis (`list_metric_snapshots` / `get_metric_history`): the engine returns per-point changes, trend statistics, series category changes and data-quality warnings; the model only interprets them and never invents history
- Agent workbench upgrades: template doctor and one-click repair (DOCX / HTML / PPTX placeholder validation, saved as a new template), automated report review, dimension attribution, alert triage, sensitive-field and row-level-security suggestions, natural-language schedule/alert drafts and one-sentence report package drafts
- Background workspace inspections (`Agent:Inspection`): periodically checks template references, alerts, schedules and metric snapshots; results appear under “Inspection” in the AI assistant and are advisory only
- Legacy report migration: upload DOCX / PPTX / HTML / XLSX files or report screenshots to map old placeholders while preserving layout or create template / inline datasource drafts; “Deep mode” runs a Planner → Executor → Reviewer multi-agent workflow with bounded revisions
- AI dashboard auto-layout / styling / generation from a reference image, plus professionally styled DOCX template drafts (cover, table of contents, headings, lists, tables, callouts, native charts and four style presets)
- Numbers, filters and validation always come from the deterministic engine; the model only calls tools and never saves definitions automatically
- Standalone engineering agent: `tools/ReportStudio.DevAgent` (`reportstudio-devagent`) searches, reads and edits the repository and runs build/test commands independently (manual approval by default, or `--read-only`); see its README
- Standalone BI analysis agent: `tools/ReportStudio.BiAgent` (backend + CLI) and the separate desktop repository [`biagent`](https://github.com/aotian0398/biagent) (BiAgent, Tauri desktop shell + sidecar source) — one sentence produces a complete report: it explores the knowledge base (keyword + vector semantic search) and databases read-only, models and verifies numbers, then delivers HTML (dashboard-style) + DOCX (narrative) reports; supports fully automatic and plan-confirmation modes; see each folder's README

## Deployment

### Requirements

- **Backend**: .NET 11 SDK (runtime needs .NET 11; `RollForward=LatestMajor` allows newer major runtimes)
- **Frontend**: prebuilt `wwwroot` is committed; rebuilding requires Node.js 20+ and Yarn
- **PDF / image export**: PDF needs Microsoft Word (Windows) or LibreOffice; report designer PDF / PNG needs Chromium / Edge / Chrome (configurable via `Pdf__LibreOfficePath` / `Pdf__ChromiumPath`)
- **OS**: Windows 10/11, Linux, macOS; Dockerfile and docker-compose are included

### Run locally

```bash
dotnet build ReportStudio.slnx
dotnet run --project src/ReportStudio.Web
```

Open <http://localhost:5188>:

1. Click Register — the **first registered account becomes the platform administrator**;
2. Subsequent users sign in with email + password (HttpOnly cookie);
3. Programmatic access uses an API key: `Authorization: Bearer <key>`; the default tenant key is in `data/system/bootstrap.api-key`.

JSON file storage is the default (single instance, no database required). `DataDir` defaults to `data/`; override it with an absolute path via the `DataDir` environment variable, and override the listen URL with:

```bash
dotnet run --project src/ReportStudio.Web --urls http://localhost:8080
```

> `Urls` in `appsettings.json` takes precedence over `ASPNETCORE_URLS`; pass `--urls` on the command line to change the port.

### Docker Compose

```bash
cp .env.example .env
# Edit .env as needed: set AUTH_ADMIN_TOKEN at minimum; add PostgreSQL / SMTP / Agent settings if required
docker compose up -d --build
```

Open <http://localhost:5188>; runtime data is stored in the `reportstudio-data` volume at `/data`.

- The base image includes the .NET runtime and Chinese/English UI; DOCX / HTML / PPTX work out of the box. **PDF / report designer PDF and PNG** require LibreOffice / Chromium in a derived image or via `Pdf__LibreOfficePath` / `Pdf__ChromiumPath`;
- JSON storage / single instance by default; for PostgreSQL set `STORAGE_PROVIDER=postgres` and `STORAGE_POSTGRES_CONNECTION`;
- `.env` is gitignored; never commit database passwords, `AUTH_ADMIN_TOKEN` or SMTP credentials;
- Behind a public network, terminate TLS at the reverse proxy, set a strong random `AUTH_ADMIN_TOKEN`, and disable self-signup if needed (`TENANCY_SELF_SIGNUP=false`); locally bind `127.0.0.1:5188:5188`.

### Linux / production deployment

```bash
# 1. Build frontend (output goes to src/ReportStudio.Web/wwwroot)
cd frontend && yarn install --frozen-lockfile && yarn build && cd ..

# 2. Publish backend (install the .NET 11 runtime on the target, or drop --self-contained false for self-contained)
dotnet publish src/ReportStudio.Web -c Release -r linux-x64 --self-contained false -o /opt/reportstudio
```

systemd example:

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

Nginx reverse proxy (TLS terminated at the proxy):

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

Notes:

- Set `DataDir` to an **absolute path** writable by the service account and include it in backups (`data/system/` holds tenant/account stores, signing keys and DataProtection keys);
- Keep the `/api` prefix when proxying: `proxy_pass http://127.0.0.1:5080;` (not `.../api/;`);
- Direct navigation/refresh of `/login`, `/generate` etc. needs SPA history fallback (`try_files $uri $uri/ /index.html;` in Nginx or the built-in fallback);
- Set `TZ=Asia/Shanghai` if needed; PDF needs LibreOffice/Word and report designer PDF/PNG needs Chromium/Edge/Chrome;
- In production set `Auth__CookieSecurePolicy=Always` / `Security__VerifyOrigin=true` as appropriate, and restrict upload size (64 MB default) and network access.

### Optional: PostgreSQL storage and migration

JSON file storage suits a single instance. To use PostgreSQL set:

```bash
Storage__Provider=postgres
Storage__Postgres__ConnectionString="Host=127.0.0.1;Port=5432;Database=report_studio;Username=postgres;Password=***"
```

Migrating existing JSON data (stop the app and back up `data/` first; migration is an upsert, do not rerun after switching):

```powershell
dotnet run --project tools\StorageMigrate -- --data data `
  --connection "Host=127.0.0.1;Port=5432;Database=report_studio;Username=postgres;Password=***" --create-db
```

After switching, `GET /api/health` should report `storage=postgres`; JSON files stay on disk for rollback. See [README.en.full.md](README.en.full.md) for detailed storage, API, template tag and architecture docs.

### Key configuration

Full configuration is in [.env.example](.env.example) and `src/ReportStudio.Web/appsettings.json`. Common environment variables:

| Variable | Description |
| --- | --- |
| `DataDir` | Runtime data directory (absolute path with persistence/backup in production) |
| `STORAGE_PROVIDER` / `Storage__Provider` | `json` (default) or `postgres` |
| `STORAGE_POSTGRES_CONNECTION` / `Storage__Postgres__ConnectionString` | PostgreSQL connection string |
| `AUTH_ADMIN_TOKEN` / `Auth__AdminToken` | Admin API token (use a strong random value in production) |
| `AUTH_COOKIE_SECURE_POLICY` | Set to `Always` behind TLS reverse proxy |
| `TENANCY_SELF_SIGNUP` | Allow self-service registration (disable if needed) |
| `PDF_LIBREOFFICE_PATH` / `Pdf__LibreOfficePath` | LibreOffice `soffice` path if auto-detection fails |
| `PDF_CHROMIUM_PATH` / `Pdf__ChromiumPath` | Chromium / Edge / Chrome executable path |
| `AGENT_ENABLED` / `AGENT_BASE_URL` / `AGENT_API_KEY` / `AGENT_MODEL` | Optional AI assistant settings |
| `NOTIFY_SMTP_*` / `Notify__Smtp__*` | Optional email notification settings |

## License

Released under the **MIT + No Capture License (MITNC-1.1)**, SPDX `LicenseRef-MITNC-1.1`: a source-available license, not an OSI-approved open-source license. See [LICENSE](LICENSE) and [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
