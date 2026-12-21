# Changelog

本项目变更记录采用 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/) 风格，版本号遵循语义化版本。

## [Unreleased]

### Added

- 项目级日 / 周 / 月周期配置：支持独立设置各周期切分时刻、周起始星期和月起始日；日期变量与日期参数默认值按项目周期计算（例如日 07:00–次日 07:00、周 周四–周四、月 25 号–25 号）。
- 日期参数默认值支持相对日期 / 时间变量与链式加减：`现在`、`今天`、`昨天`、`明天`、`本周`、`上周`、`本月`、`上月`、`今年`、`去年`，`前x天` / `后x时` / `前x分钟` 等，以及 `今天-7天`、`现在+2时` 等写法。
- 服务端按 `Accept-Language` 本地化 API 错误、警告和提示；前端界面支持简体中文 / English 即时切换。
- 数据结构、参数、表格等界面能力增强：枚举参数级联收窄、日期参数相对变量、表列聚合方式下拉选择等。
- 开源仓库基础文件：CI、CodeQL、Dependabot、Issue / PR 模板、贡献指南、安全策略、行为准则、第三方组件声明、示例数据说明和 `.env.example`。

### Changed

- 目标框架升级至 .NET 11（`net11.0`），同步更新 SDK、Docker 镜像、CI / CodeQL 与发布配置。
- 默认存储改回 JSON（开箱即用，无需数据库）；PostgreSQL 改为显式配置 `Storage__Provider=postgres` 和连接串。
- Docker Compose 支持通过 `.env` 配置管理员令牌、签名密钥、存储、公开地址和 PDF 转换器路径。
- CI 增加 PostgreSQL 服务测试，并检查提交的 `src/ReportStudio.Web/wwwroot` 是否与前端源码构建结果一致。

### Fixed

- 兼容 `IN {{p:多选参数}}` 不写括号的 SQL 写法，修复级联选项不生效。
- 编辑枚举参数时保留已保存的数据源列选择。
- 日期参数带时间部分时保留时间戳（`yyyy-MM-dd HH:mm:ss`），预览和看板自动使用日期时间输入控件。
