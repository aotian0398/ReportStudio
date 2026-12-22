# 参与贡献 / Contributing

欢迎提交 Issue 和 Pull Request。项目以中文文档为主，Issue/PR 可以使用中文或英文。

## 开发环境

- .NET 11 SDK（目标框架 `net11.0`，`RollForward=LatestMajor`）
- 修改前端需要 Node.js 20+ 和 Yarn 1.22（见 `frontend/package.json` 与 `.nvmrc`）
- 生成示例 Word 模板需要 Windows + Microsoft Word；日常后端测试不需要 Word

```bash
# 后端构建与测试
dotnet build ReportStudio.slnx
dotnet test tests/ReportStudio.Tests/ReportStudio.Tests.csproj

# 前端安装、开发与构建
cd frontend
yarn install --frozen-lockfile
yarn dev
yarn build
```

> 仓库提交了 `src/ReportStudio.Web/wwwroot` 构建产物。修改 `frontend/` 后必须运行 `yarn build` 并把新的 `wwwroot` 一起提交，否则运行时界面不会变化。`yarn build` 会先清空整个输出目录，请避免与他人同时构建。`.gitattributes` 已把 `frontend/**` 与 `wwwroot/**` 固定为 LF 行尾（Vue scoped-style 哈希依赖源文件字节），请保持不要改回 CRLF。
>
> 可选：设置 `RS_TEST_PG` 为临时 PostgreSQL 连接串，可以额外运行 PostgreSQL 仓储 / 队列测试。请使用测试库，不要连接生产数据。

## 代码约定

- 后端：遵循现有分层（`ReportStudio.Core` 引擎层 / `ReportStudio.Web` 宿主层），错误消息和可本地化文本使用中文源文案，并同步补充 `src/ReportStudio.Core/Localization/messages.en-US.json`。
- 前端：Vue 3 + `<script setup>` + TypeScript + Vuetify；界面文案使用 `$t()` / `t()`，中文 key 放 `frontend/src/i18n/locales/zh-CN.ts` 的源语言体系中，英文对照放 `en-US.json`；新增语言按 `frontend/src/i18n/locales/` 下语言文件格式添加。
- 保持 SQL 守卫和租户隔离边界：手写 SQL 必须是允许的查询语句，不绕过 `SqlGuard`、行级安全或租户上下文。
- 不提交 `data/`、本机 `.vs/`、`.hallmark/`、`.tmp-*`、真实密钥、密码、个人邮箱列表或业务数据。
- 涉及数据库迁移、定义格式、API 或模板标签的变更，请说明兼容性并在 `README.md` / `README.en.md` / 帮助页补充说明。

## 提交前检查

- [ ] 后端构建和测试通过（`dotnet build ReportStudio.slnx`、`dotnet test`）
- [ ] 前端改动已通过 `yarn build`（包含 `vue-tsc` 类型检查），并提交 `wwwroot`
- [ ] 界面或服务端消息改动同时补齐中英文翻译
- [ ] 新增/修改的行为有测试覆盖（后端测试在 `tests/ReportStudio.Tests`）
- [ ] 文档已更新，且没有提交敏感数据

CI 会分别在 Windows 上运行后端测试、在 Ubuntu 上构建前端（见 `.github/workflows/ci.yml`）。

## 提交 Pull Request

1. 从最新的 `main` 创建分支，保持一个 PR 聚焦一个主题。
2. 填写 PR 模板，说明变更、验证步骤和兼容性影响。
3. 如果 PR 关联 Issue，请写 `Closes #<issue>`。
4. 安全问题不要走私开 PR/Issue，请按 [SECURITY.md](SECURITY.md) 私下报告。
