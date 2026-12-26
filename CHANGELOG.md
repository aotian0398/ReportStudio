# Changelog

本项目变更记录采用 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/) 风格，版本号遵循语义化版本。

## [Unreleased]

### Added

- 共享数据库连接配置：新增 `DatabaseConnection`（`connections.json` / `DefinitionKind.DatabaseConnection`、`ReportStore.DatabaseConnections`、`/api/connections` CRUD）；`DataSourceDefinition.ConnectionId` 引用连接配置，读取时按配置解析类型与连接信息（`DatabaseSourceReader` / `XlsxService` 客户端缓存与抽取 key 随之变化）；API 校验数据源连接引用、保存连接时同步引用数据源类型、拒绝删除仍被引用的连接；数据源编辑页新增「数据库连接」下拉与「管理连接」弹窗（新增/编辑/测试/删除、SQLite 上传），列表显示连接名称；旧版内联连接字符串 / 文件路径保持兼容。

- 报告设计器与预览/检测接口列式迁移：`DashboardEvaluator` 的表格卡片、热力图 / 序列图 / 散点图表格数据、交叉筛选与颜色规则改用 `BuildColumnar` + `TabularTable`（交叉筛选按需构造过滤行视图）；`TableEngine.TakeRowsPreservingSummary` 新增 `TabularTable` 重载；`/api/sources/columns` 与 `/api/tables/test` 改用 `BuildColumnar` / `ReadColumnar`，不再构造 `TableData` 行集。更新文档说明 `TableData` 保留为公开 API 兼容边界与度量/参数/模板扫描路径。

- 模板/渲染消费者迁移：新增只读 `TabularTable` 视图统一包装 `TableData` / `ColumnarTable`；`ReportTableLayoutEngine` 改用 `TabularTable`；HTML / Word 模板表格标签、Word 表格循环与布局标签、PPTX 表格文本摘要与表格形状、表格布局预览/导出 API、快照 `RenderTrace` / `SnapshotFactory` 均改为接收列式 `BuildColumnar` / `ReadColumnar` 结果；布局 API 预览/导出也直接消费列式结果。新增列式快照/表格视图测试。

- 交叉表 / 透视表动态布局：`ReportTableLayout.Pivot`（`RowFields` / `ColumnField` / `Values` / `ShowRowTotals` / `ShowColumnTotals` / `NullLabel`）；`ReportTableLayoutEngine` 按数据动态生成多级表头、动态列、数据行、行合计列与列合计行，支持多值字段、空值标签、缺失字段警告；`TableLayoutApi.Normalize` 校验透视配置；布局设计页新增开关与行/列/值字段配置，列表显示透视标记；复用布局预览、Excel / Word / HTML 导出、报告设计器表格卡片与模板标签；新增 5 个透视布局测试。

- 增量 / 分区 Parquet 抽取：`DataSourceDefinition.IncrementalColumn`（可选）启用 append-only 增量抽取——首次全量并记录最大值水位，之后只抽取 `column > watermark` 的新行并追加到 `<extractKey>-parts/part-*.parquet`，DuckDB 通配符读取全部分区；`ColumnarExtractStore.GetOrCreateIncremental` 负责元数据/分区原子写入、配额与并发锁；刷新/删除清理整个分区目录，保留清理按完整分区目录判断；数据源表单新增「增量分区列」输入，抽取缓存页显示增量列/水位/分区数，API 列表补充对应字段；预聚合数据源自动回退普通抽取。

- 查询诊断页面：新增 `/diagnostics`（侧边栏「系统 → 查询诊断」，仅租户所有者 / 平台管理员），展示 DuckDB 内存上限 / 查询超时 / 慢查询阈值、活动查询及取消按钮、最近查询（SQL / 耗时 / 行数 / 状态 / 错误）与 5 秒自动刷新；补充 i18n 与文档。

- DuckDB 查询诊断与显式取消：活动查询按请求租户隔离（`AsyncLocal` 租户作用域），`DuckDbRuntime` 维护活动命令注册表，`DuckDbSession` 查询/标量/序列命令登记与清理；新增 `GET /api/diagnostics/queries`（仅租户所有者 / 平台管理员，活动与最近查询 + 当前限制）和 `POST /api/diagnostics/queries/{id}/cancel`（调用 DuckDB 命令 `Cancel()`）。最近查询 / 慢查询日志记录租户 ID。

- 表格执行计划：`TableEngine.DescribePlan` / `POST /api/tables/plan` 在不执行查询、不创建抽取的前提下返回 `source-sql` / `parquet-extract` / `legacy-memory`、参与来源、下推 SQL 与原因说明；表格预览弹窗新增「执行计划」按钮与展示面板；新增直接下推 / 表达式抽取 / JOIN 抽取 / SQL 回退计划测试。

- 列式消费者迁移（导出）：`TableExporter` 新增 `ColumnarTable` 的 CSV / XLSX 导出重载，`TableExporter` 与 `ColumnarTable` 保留 warnings / summaryRowIndex / summaryRowBold；`/api/tables/export` 改用 `TableEngine.BuildColumnar`，`/api/datasources/export` 改用 `XlsxService.ReadColumnar`，直接消费列式批处理结果；直接下推列式结果包含合计标签时自动回退常规合计固定逻辑。新增列式导出与汇总行加粗测试。

- DuckDB 运行限制与诊断：`DuckDb:MemoryLimitMb`、`QueryTimeoutSeconds`、`TempDirectory` 为所有会话设置内存上限 / 命令超时 / 溢写目录；`SlowQueryThresholdMs` + `SlowLogPath` 输出 JSON Lines 慢查询日志（含 SQL / 耗时 / 行数 / 错误）；`DuckDbRuntime` 维护最近查询环形诊断记录；`.duckdb-tmp` 溢写由清理任务回收。
- 抽取预热：`POST /api/extracts/prewarm` 按项目为支持的数据库来源创建缺失的默认参数抽取；抽取缓存页新增「预热全部」按钮；后台 `ExtractPrewarmService` 由 `Extracts:PrewarmIntervalMinutes`（默认 0 关闭）启用定时刷新与 `Extracts:PrewarmInitialDelaySeconds` 初始延迟。

- 自定义 SQL 抽取支持：单数据库来源的 `CustomSql` 也会基于 Parquet 抽取执行——先把后处理结果物化到本地 DuckDB 表，再永久关闭该内部会话的外部文件访问后运行用户脚本，返回视图可继续被表格引擎查询；自定义 SQL 与多源 JOIN 组合、非数据库来源仍回退原路径。

- 抽取缓存管理页与配额：新增 `/extracts` 页面（侧边栏「系统 → 抽取缓存」），展示来源 / 项目 / 行数 / 占用 / 列数 / 创建时间、租户总占用与配额；支持按默认参数重建（`POST /api/extracts/refresh/{sourceId}`）与删除（`DELETE /api/extracts/{key}`）；`GET /api/extracts` 补充项目、来源是否存在 / 是否支持抽取、配额信息。
- `Extracts:MaxBytesPerTenant` 单租户抽取磁盘配额（默认 0=不限制）：超限时 TableEngine 自动回退原有读取路径，管理操作返回明确错误；新增抽取刷新与配额单测。

- 列式批处理模型：新增 `ColumnarTable` / `ColumnarBatch`，按批（默认约 64K 行）使用类型化列数组，文本列字典编码 + 整型编码；新增 `ColumnarTableBuilder`、`ColumnarTable.FromTableData` / `ToTableData`、`DatabaseSourceReader.QueryColumnar`、`XlsxService.ReadColumnar`、`TableEngine.BuildColumnar`；源库直接下推的表格结果改由列式批处理接收后再转换为兼容 `TableData`。
- Parquet 抽取覆盖扩展：支持多数据库来源的表格 JOIN（每个来源各自抽取 Parquet 后在受控 DuckDB 视图上 JOIN）；原数据源的计算列、列选择与 `RowFilterSql` 在受控 DuckDB 视图上按原顺序重放，原始 Parquet 仍可复用；自定义 SQL / Excel / 派生源继续走原路径。
- 抽取缓存管理 API：`GET /api/extracts` 返回当前租户抽取的 key、来源、行数、字节数、创建时间和列信息；`DELETE /api/extracts/{key}` 删除指定缓存；元数据写入来源 ID / 名称。
- 测试补充：列式分批/字典编码/往返转换、直接下推列式结果、后处理抽取重放、多源 JOIN Parquet 抽取；677 个后端测试通过。

- 列式抽取与表格引擎下推：新增持久化 Parquet 抽取（`<tenant>/data/extracts/`，ZSTD 压缩），数据库源先流式读入临时 DuckDB（不再构造 C# 全量 `TableData` 行集）再写出 Parquet，并以数据源定义 / 参数 / 参数类型 / 行级安全条件作为缓存键复用；后台按 `Retention:ExtractDays`（默认 30 天）与 `Retention:TempHours` 清理抽取和临时文件。
- 表格引擎下推：单个数据库来源、无关联 / 表达式 / 快照对比的结构化表格直接生成源库 `WHERE / GROUP BY / 聚合 / ORDER BY / LIMIT`（支持参数化筛选、可选参数、列条件聚合）；带表达式列或快照对比的表格自动改用受控内部 DuckDB 会话直接查询 Parquet 抽取，用户 SQL 仍在禁用外部访问的会话中执行；方言或条件不支持时自动回退原路径。新增列式抽取/下推/回退/行级安全测试与 benchmark 场景（200,000 行 SQLite 33.6 MB → Parquet 约 2.7 MB，抽取复用表达式表格约 29 ms）。

- Benchmark 工具与合成测试数据：新增 `tools/Benchmark`（生成固定随机种子的 SQLite 订单数据，支持 `--rows / --iterations / --warmup / --rebuild / --generate-only`），覆盖全量读取、参数化行筛选下推、预聚合下推、参数化指标聚合下推与回退对账、分组指标下推、报告设计器求值与 HTML、复杂布局解析及 HTML/XLSX/DOCX 导出；输出 Markdown/JSON 报告与正确性校验，并附带 `benchmark/README.md` 与 200,000 行样例结果 `benchmark/RESULTS.md`。

- SQL 数据源下推参数支持：数据库查询 SQL（`DbSql`）、行筛选、行级安全条件与预聚合在生成下推 SQL 时统一替换 `{{p:参数}}`（按类型渲染、多选枚举展开为 `IN (…)`），并在简单指标聚合下推中使用项目参数默认值、校验查询 SQL；文本列单个参数的 `contains / notcontains / startswith` LIKE 条件也会下推。
- 数据源编辑页「查询 SQL」增加参数下拉插入；「读取列 / 读取表」与 `/api/sources/columns` 透传参数值并应用项目参数默认值。

- 表格布局（复杂表头 / 合并单元格 / 跨页）：新增独立 `ReportTableLayout` 定义（`DefinitionKind.TableLayout`、`table-layouts.json`、PostgreSQL 同名枚举、项目树「表格布局」列表与文件夹 / 项目迁移），与数据表格分离可复用。
- 表格布局设计器：可视化网格编辑，支持 `从表格生成布局`、添加表头 / 明细 / 小计 / 合计 / 表尾行、添加 / 删除列、合并右侧 / 合并下方 / 拆分、行上移 / 下移 / 删除、单元格文本 / 字段 / 聚合绑定、对齐 / 垂直对齐 / 加粗 / 斜体 / 字号 / 颜色 / 格式、明细纵向合并字段、分组合计聚合（sum / count / countDistinct / avg / min / max）、实时预览与保存。
- 表格布局解析引擎与渲染：多行表头跨行 / 跨列合并、明细纵向自动合并、按字段分组小计、全表合计、表尾、合计行固定与跨页数据范围；报告设计器表格卡片新增「表格布局」选择（`tableLayoutId`），与「起始行 / 最大行数」分页兼容；未选布局保持原有默认表格。
- 表格布局导出：列表页支持导出 Excel / Word / HTML（`/api/table-layouts/{id}/export`，支持合并单元格、行高列宽与样式），报告设计器 HTML / PDF / PNG 导出同步渲染布局，HTML 模板与 Word 模板新增 `{{layout.ID}}` 占位符（Word 段落替换为真实合并表格）；新增解析引擎、聚合、渲染与导出测试。

- 报告设计器画布毫米单位：画布单位可选 `px` / `mm`，宽高、标尺刻度、卡片坐标与辅助线坐标按当前单位显示和输入（底层仍为 96 DPI 像素），新建报告与画布设置均可切换。
- 表格卡片排版：标题、单元格（表头与内容）可分别设置左 / 中 / 右对齐；新增「显示列」勾选，可隐藏任意表格列，隐藏列不影响冻结列偏移。
- 卡片边框模式：新增跟随主题 / 主题色 / 自定义三种边框模式，默认跟随主题并自动适配浅色与深色主题；导出 HTML / PDF / PNG 同步使用对应边框颜色。
- 自动识别 SQL 结果中的合计行（如 `GROUPING SETS` 产生的「合计」数据行，前 4 列匹配 合计 / 总计 / 小计 / Total / Subtotal）：统一固定到表尾并加粗，排序、分页、行数截断和图表联动刷新后不会移动到中间。
- 表格卡片跨页分页：新增「起始行（从 1 开始）」字段，配合「最大行数」可在不同画布/页中展示同一表格的不同数据行（例如每页 10 行，第二页起始行填 11），每页仍固定保留表首 / 表尾合计行，并在卡片底部提示当前显示行范围。
- 表格合计行固定：排序只作用于数据行，汇总行始终按「表首 / 表尾」位置固定；表格预览和看板表格卡片限制行数时保留并加粗汇总行，不再被截掉。
- 多系列图表自定义颜色：多系列柱状图 / 横向柱状图 / 折线图 / 面积图可为后续每个系列单独设置颜色，第一个系列继续使用主色。
- 折线图 / 面积图曲线拟合：新增「拟合成曲线（平滑折线）」勾选项，使用平滑三次贝塞尔曲线绘制，前端与 HTML / PDF / PNG 导出一致。
- 图表卡片排版：标题可设置左 / 中 / 右对齐；多系列图与饼图 / 环形图支持图例位置（自动 / 顶部 / 右侧 / 底部 / 左侧）和图例距边框距离（0–2000 px），支持 `l/t/r/b + 数值` 缩写及多边组合（如 `l20,t10,r20,b15`、`l20-t10`），未写的边沿用默认距离；网页与 HTML / PDF / PNG 导出一致。
- 报告设计器画布纸张预设：新增 A4 / A3 / A5 / B4 / B5 / Letter / Legal 的纵向与横向预设（按真实毫米尺寸与 96 DPI 换算像素），新建报告与画布设置均可选择，也可直接输入自定义宽高。
- 报告设计器标尺与辅助线：编辑时画布上方/左侧显示像素标尺，可从标尺拖入画布创建辅助线，或在右侧添加、精确修改、删除辅助线；支持显示开关、拖动卡片与缩放尺寸时吸附辅助线，辅助线随报告保存，预览与导出不显示。
- 度量值编辑界面新增「单位（可选）」字段并回填保存，修复此前保存度量值会把样例数据的 `unit`（如台/项）强制清空的问题；列表与导出单位显示不变。
- 项目级 Excel 文件夹批量匹配：数据源页「文件夹批量匹配」按项目选择本地文件夹，在弹窗内可逐个编辑每个 Excel 数据源的 `filePattern`（为空回退名称，支持 * ?、{name}，含 / 时按相对路径匹配并可省略最外层文件夹名），按规则独立匹配上传，同一文件只上传一次，规则随数据源保存，未命中保持、已有列表替换前确认，完成后显示更新/未匹配/跳过或失败明细。
- Excel 数据源支持选择文件夹按文件名规则匹配上传：支持 `*` / `?` 通配符、多规则逗号分隔、`{name}`/数据源名称回退，命中文件自然排序后首个为主文件其余合并，忽略 `~$` 锁文件，最多 50 个；规则保存为 `filePattern`，上传重名时自动追加序号避免覆盖。
- 看板图表 X 轴标签密度可配置：柱状图 / 折线图 / 面积图 / 瀑布图 / 热力图默认显示全部 X 轴标签，卡片属性「X 轴跳过标签数」可按需设置每显示 1 个标签后跳过 N 个（最多 999）；仅跳过标签，不减少数据，卡片 SVG 与离线 HTML / PDF / PNG 导出同步生效。
- 看板多系列图表：柱状图 / 横向柱状图 / 折线图 / 面积图支持多选多个分组序列度量值，或从表格中多选多个数值列（共用分类列）；多度量值分类并集、缺失补 0，自动图例与调色板配色，卡片 SVG 与离线 HTML / PDF / PNG 导出一致。
- 项目级日 / 周 / 月周期配置：支持独立设置各周期切分时刻、周起始星期和月起始日；日期变量与日期参数默认值按项目周期计算（例如日 07:00–次日 07:00、周 周四–周四、月 25 号–25 号）。
- 日期参数默认值支持相对日期 / 时间变量与链式加减：`现在`、`今天`、`昨天`、`明天`、`本周`、`上周`、`本月`、`上月`、`今年`、`去年`，`前x天` / `后x时` / `前x分钟` 等，以及 `今天-7天`、`现在+2时` 等写法。
- 服务端按 `Accept-Language` 本地化 API 错误、警告和提示；前端界面支持简体中文 / English 即时切换。
- 数据结构、参数、表格等界面能力增强：枚举参数级联收窄、日期参数相对变量、表列聚合方式下拉选择等。
- 开源仓库基础文件：CI、CodeQL、Dependabot、Issue / PR 模板、贡献指南、安全策略、行为准则、第三方组件声明、示例数据说明和 `.env.example`。

### Changed

- 报告设计器右侧设置面板精简：移除卡片设置 / 画布设置中的零散填写说明与字段 hint，统一收进面板右上角「?」帮助按钮的滚动弹层，按画布、通用卡片、数字、图表、表格、文本、图像、参数分组展示。
- 顶部面包屑改为「项目名称 > 当前菜单项」：带 `?project=` 时显示所选项目，项目页面未选项目时显示「全部项目」，全局页（如项目管理、使用帮助）显示 `ReportStudio`。
- 「看板」统一更名为「报告设计器」：菜单、项目树、列表页、编辑器与帮助页文案同步更新，路由与 API 保持兼容。
- 精简左侧菜单：移除「配置」分组及重复的数据源 / 度量值 / 表格 / 模板入口（仍可从项目树进入），将「使用帮助」移入「系统」分组；主内容底部的备案号移至侧边栏最底部（登录 / 注册页仍保留底部备案）。
- 目标框架升级至 .NET 11（`net11.0`），同步更新 SDK、Docker 镜像、CI / CodeQL 与发布配置。
- 默认存储改回 JSON（开箱即用，无需数据库）；PostgreSQL 改为显式配置 `Storage__Provider=postgres` 和连接串。
- Docker Compose 支持通过 `.env` 配置管理员令牌、签名密钥、存储、公开地址和 PDF 转换器路径。
- CI 增加 PostgreSQL 服务测试，并检查提交的 `src/ReportStudio.Web/wwwroot` 是否与前端源码构建结果一致。
- 统一许可与文档：许可文件 `MIT + NO CLAUDE` 改名回标准文件名 `LICENSE`（文本与 SPDX 标识不变，MITNC-1.1）；README / README.en.md 的许可徽章与「许可证 / License」章节由 MIT 更正为 MIT + No Capture License（源码可用、非 OSI 开源）的准确说明；THIRD-PARTY-NOTICES.md 的本项目许可引用与 ASP.NET Core 版本（11.0）同步更新。

### Fixed

- CI：样例选项排序测试不再依赖宿主语言区域（en-US runner 上中文排序与 zh-CN 不同）；`XlsxService` 共享缓存按数据根隔离，避免跨租户/并行测试命中相同 mtime+size 文件；前端源码与 `wwwroot` 固定 LF 行尾，保证 Windows / Linux 构建哈希一致。
- 兼容 `IN {{p:多选参数}}` 不写括号的 SQL 写法，修复级联选项不生效。
- 编辑枚举参数时保留已保存的数据源列选择。
- 日期参数带时间部分时保留时间戳（`yyyy-MM-dd HH:mm:ss`），预览和看板自动使用日期时间输入控件。
