# 报告工坊 · ReportStudio

一个通用的报表生成平台：读取 Excel（xlsx）或数据库（MySQL / SQLite）数据，按可配置的度量值计算指标，替换 Word 模板中的标签、表格和**原生图表**数据，并提供浏览器管理台完成配置、预览和下载。

- 数据源：`.xlsx / .xlsm`，支持多工作表、多级表头、读取区域（含「数据起始行」）、隐藏行、合并单元格、合计行处理（在数据上方会自动跳过、在下方会截断）、列类型覆盖，也支持**多个同构 Excel 合并**为一个数据源；以及 **MySQL / MariaDB、SQLite、PostgreSQL** 的表或只读查询（行筛选自动下推 `WHERE`，可选预聚合下推 `GROUP BY`）；还可以**以其它数据源为输入写 SQL**（派生数据源），或者**直接在页面上手填一张小表**（无需上传文件）。
- 加工：数据源可做列选择、行过滤、SQL 片段与自定义 SQL（DuckDB）。
- 度量值：求和、计数、去重计数、平均、最值、串接、首末条，支持过滤条件、分组序列、派生表达式和直接写 SQL。
- 表格：明细筛选、分组汇总、多表关联、直接写 SQL，可被模板复用。
- 看板：自由画布上拖放数字 / 图表 / 表格 / 文本 / 图片卡片，支持多画布跳转与图表联动，导出离线 HTML / PDF / PNG。
- 模板：`.docx`（标签、表格循环、原生图表）、`.html`、`.pptx`（占位符与图表）。
- 输出：可编辑 `.docx`、`.pdf`（本机有 Microsoft Word 或 LibreOffice 时）、`.html`、`.pptx`。
- 界面：Vue 3 + Vuetify 管理台，支持浅色/深色/跟随系统与主题色换肤，由 ASP.NET Core 托管构建产物。
- 服务化：多租户 SaaS（自助建租户、已注册邮箱邀请成员、租户切换、Owner/Member）、平台用户登录（Cookie）或 API Key、异步渲染任务、签名下载、限流与保留清理。

## 快速开始

环境要求：

- Windows 10/11、Linux 或 macOS（PDF 需要 Microsoft Word 或 LibreOffice；生成示例模板仅支持 Windows + Word）
- .NET 9 SDK 或更高版本（本项目目标框架为 `net9.0`，并通过 `RollForward=LatestMajor` 允许在更高版本运行时上运行）
- 修改前端时需要 Node.js 20+（仓库已提交构建好的 `wwwroot`，只跑服务可以跳过）

启动后端：

```powershell
cd D:\work\ReportStudio
dotnet build
dotnet run --project src\ReportStudio.Web
```

浏览器打开 <http://localhost:5188>：

1. 首次使用点击「立即注册」创建账号，**第一个注册的账号自动成为平台管理员**。
2. 注册后即可进入管理台；后续用邮箱 + 密码登录，登录态保存在 HttpOnly Cookie 中。
3. 程序化调用仍然使用 API Key（`Authorization: Bearer <key>`），Key 在 `data/system/bootstrap.api-key`。

```powershell
Get-Content data\system\bootstrap.api-key
```

默认端口在 `src/ReportStudio.Web/appsettings.json` 的 `Urls` 中配置，也可以启动时覆盖：

```powershell
dotnet run --project src\ReportStudio.Web --urls http://localhost:8080
```

首次启动后，`data/` 下会生成运行数据：

```
data/
  system/
    tenants.json        租户、成员与密钥哈希
    platform-users.json 平台账号（邮箱 / 密码哈希 / 角色 / 当前租户）
    bootstrap.api-key   默认租户的 API Key（仅首次生成）
    signing.key         下载链接签名密钥
  tenants/default/
    data/
      datasources.json  数据源定义
      metrics.json      度量值定义
      tables.json       表格定义
      templates.json    模板登记
      dashboards.json   看板定义（画布与卡片）
      jobs.json         渲染任务历史
      snapshots/        报表快照（按模板与报告期）
      images/           看板图片
      templates/        上传的模板（docx / html / pptx）
      uploads/          上传的 xlsx / sqlite
      reports/          生成的报告
      tmp/              渲染临时文件
    samples/            示例数据（相对路径以租户根目录解析）
```

> 旧版本（单租户、文件直接放在 `data/` 下）首次启动时会自动迁移到 `tenants/default/`，原文件保留不动。
>
> `system/tenants.json`、`system/platform-users.json`、各租户下的 `datasources.json` / `metrics.json` / `tables.json` / `templates.json` / `dashboards.json`，以及 `jobs.json` 与 `snapshots/` 只在 `Storage:Provider=json` 时是数据源；切到 PostgreSQL 后它们不再被读写（保留下来供回退）。

## 使用流程

1. **数据源**：填写或上传 xlsx，选择工作表和表头行，先“预览数据”确认列名与类型，再保存。需要把多个同构文件合成一张表时，在「合并文件」里追加文件。也可以创建 MySQL / SQLite 数据源，选择表或填写查询 SQL。
2. **度量值**：选择数据源和聚合方式，按需添加过滤条件；需要比率等指标时使用“派生度量”，例如 `[m_pass] / [m_total]`。
3. **表格**（可选）：从数据源筛出子集，或按字段分组汇总，得到可重复使用的表格；模板里用 `{{#t:表格ID}}` 引用。
4. **模板**：在 Word / HTML 编辑器 / PowerPoint 中准备模板，插入标签或占位符后上传；点击“扫描”检查标签、字段与图表是否都能绑定。模板同样归属于项目，上传时可选择项目，之后可在“编辑”中修改。
5. **生成报告**：选择模板、勾选输出格式（DOCX / PDF / PPTX / HTML）、填写参数，提交渲染任务；任务在后台完成，预览与下载都通过带签名的临时链接。需要与上期对比时，在「报告期与对比」里选择报告期类型与日期。

数据源、度量值、表格和模板都按“项目”归集：各页顶部有项目筛选条，生成报告页也按项目过滤模板。项目名称是自由文本（直接输入即可），不存在独立的项目表。

## 认证与账号

系统有两套并行的访问方式，`/api` 下的接口按以下顺序识别身份：

1. **平台用户 Cookie**（管理台使用）：`POST /api/auth/login` 成功后写入 HttpOnly Cookie `rs_auth`，其中带有用户 ID、邮箱、角色和默认租户。
2. **API Key**（程序化调用）：`Authorization: Bearer rsk_...` 或 `X-Api-Key`。

- **注册**：`POST /api/auth/register`，邮箱 + 密码（至少 6 位）。**第一个注册的账号自动成为 `PlatformAdmin`**，加入默认示例租户；之后每个注册账号会自动创建一个独立租户并成为所有者（`Tenancy:SelfSignupCreatesTenant=true`），新租户默认不带样例（`Tenancy:SeedNewTenants=false`）。密码使用 PBKDF2-SHA256（100,000 次迭代）加盐存储。
- **登录 / 登出 / 当前用户 / 切换租户**：`/api/auth/login`、`/api/auth/logout`、`/api/auth/me`、`/api/auth/switch-tenant`。`/me` 会返回当前租户和用户可访问的租户列表；Cookie 里的租户失效时会自动回落到一个有效租户。
- **租户成员**：`GET /api/tenant`（租户信息与成员）、`POST /api/tenant/rename`、`POST /api/tenant/members`（按已注册邮箱邀请）、`POST /api/tenant/members/{userId}/role`、`DELETE /api/tenant/members/{userId}`。只有租户所有者（或平台管理员）可以写。
- **用户管理**（仅平台管理员）：`/api/admin/users` 列出账号，支持禁用/启用与重置密码（不填新密码时生成临时密码并一次性返回）。
- **租户管理**：`/api/admin/tenants*`，可用 `X-Admin-Token`（`Auth:AdminToken`）或平台管理员 Cookie 调用；创建时可用 `ownerEmail` 指定一个已注册账号作为所有者。
- **API Key**：每个租户一把，`rsk_` 开头，只保存加盐哈希；首次启动生成的明文写在 `data/system/bootstrap.api-key`。

```jsonc
"Tenancy": {
  "SelfSignupCreatesTenant": true,  // 自助注册自动创建独立租户
  "SeedNewTenants": false           // 新租户是否复制设备巡检样例
}
```

- 一个用户可属于多个租户（`tenants.json` 里每个租户的 `members`），`DefaultTenantId` 只是当前租户；
- 租户内角色只有 `Owner`（管理成员/改名）和 `Member`（读写数据）；
- 同一租户的数据共享，不同租户的数据目录、任务、快照、看板完全隔离。

> 生产部署请在反向代理层启用 HTTPS，并把 `Auth:AdminToken` 设置为足够长的随机串，避免管理接口暴露在公网。

## 界面主题

右上角的太阳/月亮按钮可快速切换浅色与深色模式，调色板按钮会打开主题设置面板：

- 浅色 / 深色 / 跟随系统三种模式
- 青碧、拂晓蓝、翡翠绿、薰衣草、琥珀橙等主题色
- 主题偏好保存在浏览器 `localStorage`，不会影响其他用户
- 登录页也可以直接切换主题

## 数据库数据源

在“数据源”页面新增数据源时，可以把类型切换为 **MySQL / MariaDB** 或 **SQLite**。

### MySQL / MariaDB

填写标准 ADO.NET 连接字符串，例如：

```text
Server=127.0.0.1;Port=3306;Database=mydb;User ID=report_reader;Password=***;SslMode=None;AllowPublicKeyRetrieval=True
```

MySQL 8 在未启用 SSL 时通常需要 `AllowPublicKeyRetrieval=True`；生产环境建议配置 SSL。

然后点击“读取表”选择表/视图，或直接填写一条只读 `SELECT` 查询。查询 SQL 只允许单条 `SELECT` / `WITH` 语句。

### SQLite

上传 `.db / .sqlite / .sqlite3` 文件，或填写工作区内的数据库文件路径（相对项目根目录）。
也可以展开“连接字符串（可选，高级）”使用 `Data Source=...` 形式的连接字符串。

### 下推（大表必读）

数据库数据源会把**行筛选条件自动下推成 SQL 的 `WHERE`**，只把符合条件的行读回内存：

```sql
-- 选表 + 两个筛选条件，实际发给数据库的是：
SELECT * FROM (SELECT * FROM "sales") AS __rs_src
WHERE "company" = '浦东' AND "qty" >= '10'
```

- 支持 `= != > >= < <=`、`in / notin`、`isnull / notnull`，以及文本列的 `contains / notcontains / startswith`；
- `{{p:名称}}` 参数会按类型渲染成字面量，多选枚举自动展开成 `IN ('a','b')`；
- 可选参数留空时整条条件被丢弃（等于「全部」）；
- 无法安全翻译的条件（数字列 `contains`、带参数的 `LIKE`、未知列名）**不下推**，仍在读取后按原逻辑过滤；
- 没有「读取列」快照的数据源不启用下推（无法校验字段名），点一次「读取列」即可。

**预聚合（可选）**：勾选分组字段并添加聚合列后，数据库直接 `GROUP BY` 返回汇总行，百万行明细不会全部进内存：

```sql
SELECT "company", SUM("qty") AS "数量合计" FROM (SELECT * FROM "sales") AS __rs_src GROUP BY "company"
```

> ⚠️ 开启预聚合后，下游度量值请用 `sum` 汇总这些列，**不要用 `count`**（会变成分组数）。数据源预览会给出提示。

### 新增一种数据库

连接器和 SQL 方言已经抽象出来，加一种数据库只需要三步，**不用改读取器、API 和模型**：

```csharp
// 1) 方言：引号、LIMIT、目录查询、LIKE（多数库可直接继承 AnsiSqlDialect）
public sealed class SqlServerDialect : AnsiSqlDialect
{
    public SqlServerDialect() : base("sqlserver") { }
    public override string QuoteIdentifier(string name) => "[" + name.Replace("]", "]]") + "]";
    public override string ApplyLimit(string sql, int limit) => $"SELECT TOP {limit} * FROM ({sql}) AS __rs_limited";
    public override string ListTablesSql => "SELECT TABLE_NAME FROM INFORMATION_SCHEMA.TABLES ORDER BY TABLE_NAME";
}

// 2) Provider：建连接 + 声明方言
public sealed class SqlServerProvider : IDatabaseProvider
{
    public string Id => "sqlserver";
    public string DisplayName => "SQL Server";
    public string Kind => "database";
    public IReadOnlyList<string> Aliases { get; } = new[] { "mssql" };
    public ISqlDialect Dialect { get; } = new SqlServerDialect();
    public string ConnectionHint => "请填写 SQL Server 连接字符串。";
    public DbConnection CreateConnection(DataSourceDefinition source, Func<string, string> leaseFile)
        => new SqlConnection(source.ConnectionString);
}

// 3) 注册（启动时一次）
DataSourceProviders.Register(new SqlServerProvider());
```

注册后自动生效：类型规范化（`mssql` → `sqlserver`）、前端下拉（`GET /api/datasources/providers`）、
筛选/预聚合下推、表清单、列类型映射都会走新方言。

### 指标聚合下推

数据源是数据库、且指标足够简单时，聚合会**直接在数据库里算**，不再把整表读进内存：

```sql
-- 指标「数量合计 = sum(qty)」实际发给数据库的查询
SELECT SUM(CAST("qty" AS DOUBLE)) AS val
FROM (SELECT * FROM (SELECT * FROM "sales") AS __rs_src
      WHERE "company" = '浦东') AS __rs_agg
```

- 适用：`sum / count / countdistinct / avg / min / max`，可带指标筛选与分组（分组指标返回分类序列）；
- 指标的筛选条件会合并进数据源的过滤条件，参数、多选 `IN`、可选参数「全部」都沿用同一套翻译；
- 行级安全（RLS）的规则同样会被带上；
- **不适用时自动回退**到原来的「读取后在 DuckDB 里聚合」：数据源配了计算列、WHERE 片段、自定义 SQL、
  预聚合，或指标配置了自定义排序、用了 `concat` 等非简单聚合——行为与结果不变，只是慢一些；
- 结果与回退路径一致（有对比测试覆盖）。

### 读取与安全

- 数据库数据会读入内存中的 DuckDB，之后的列选择、行过滤、度量和表格计算与 Excel 数据源完全一致。
- “读取行数上限”可限制单次读取行数，适合较大的表；不填则读取查询返回的全部行。
- 连接字符串会保存在租户的 `datasources.json` 中，请在部署环境限制 `data/` 目录访问权限。
- 建议为报表连接使用只读数据库账号。
- 测试连接、读取表/字段使用 `/api/datasources/db/test` 与 `/api/datasources/db/inspect`。

### 列选择与加工

无论 Excel 还是数据库数据源，加载后都可以继续加工（编辑数据源的「列 / 过滤 / SQL」标签页）：

| 能力 | 说明 |
| --- | --- |
| 列选择 | 只保留勾选的列，顺序即勾选顺序；不选表示保留全部 |
| 行过滤 | 字段 + 运算符 + 值，在内存中执行，运算符与度量值过滤一致 |
| SQL 片段 | DuckDB 的 WHERE 片段，例如 `amount > 100 AND status = 'OK'` |
| 计算列 | 按 SQL 表达式新增一列（例如从「登记时间」取「登记日期」），列选择、行筛选、SQL 都能引用 |
| 自定义 SQL | 加载并加工后整表交给 SQL 脚本处理，源表名固定为 `__raw`；可多条语句（`;` 分隔），最后一条必须是查询 |

处理顺序固定为：**读取 → 计算列 → 列选择 → 行过滤 → SQL 片段 → 自定义 SQL**。

数据源和表格的**预览窗口**（工具栏「预览」）可以在看完前几十行后直接**导出 Excel / CSV**：

- Excel：真正的 `.xlsx`，保留列类型与列格式（日期是日期、数字是数字、`#,##0.00` / `0.00%` 等格式会带过去），首行加粗、冻结并带筛选；
- CSV：UTF-8 **带 BOM**（Excel 打开中文不乱码），按 RFC 4180 给含逗号 / 引号 / 换行的字段加引号，数值按列格式显示；
- 导出的是**全部行**（不受预览的 30/50 行限制），超过 20 万行会提示先筛选；列定义随请求发送，所以未保存的草稿也能导出。

### 计算列

在「数据源设置」的「计算列（可选）」里可以按行新增列：填**列名** + **SQL 表达式**（可选显示格式）。表达式在 DuckDB 里执行，日期/字符串/数学函数都能用；新列会先算出来，所以后面的列选择、行筛选、SQL 片段、自定义 SQL 都可以引用它。

| 列名 | 表达式 | 格式 |
| --- | --- | --- |
| `登记日期` | `CAST("登记时间" AS DATE)` | `yyyy-MM-dd` |
| `月份` | `strftime(CAST("登记时间" AS TIMESTAMP), '%Y-%m')` | |
| `数量翻倍` | `"数量" * 2` | `#,##0` |

- 最多 20 个计算列；列名 1–60 字符，不能与已有列或其它计算列重名。
- 表达式是**单个 SQL 表达式**，不能包含 `;` 或注释（不允许写语句）。
- 中间结果只在本次读取的内存库里，不改动源文件/数据库；派生数据源同样支持（在其 SQL 结果上再算）。

```sql
-- 自定义 SQL 示例：按月汇总
SELECT 月份, COUNT(*) AS 送检数, SUM(缺陷数) AS 缺陷数
FROM __raw
GROUP BY 月份
ORDER BY 月份
```

自定义 SQL 可以是**多条语句**，用 `;` 分隔：

- 前面的语句用来准备中间结果，允许 `CREATE [OR REPLACE] [TEMP] TABLE ... AS SELECT ...`、`CREATE [OR REPLACE] [TEMP] VIEW ... AS SELECT ...`、`ALTER TABLE ... ADD COLUMN ...`、`ALTER VIEW ...`（如重命名）、`UPDATE ...`、`INSERT INTO ...`；
- **禁止 `DELETE` 与 `DROP`**（也不允许 `ALTER TABLE ... DROP COLUMN`），脚本只能往中间结果里加工数据，不能删东西；
- **最后一条必须是 `SELECT` / `WITH`**，它决定这个数据源最终的列和数据；
- 中间表只存在于本次读取的内存库里，不会写盘；DuckDB 也关闭了外部访问，读不到本地文件或网络。

```sql
CREATE TEMP TABLE oct AS
SELECT * FROM __raw WHERE "月份" = '2026-10';

SELECT "所属站点", COUNT(*) AS "送检数"
FROM oct
GROUP BY "所属站点"
ORDER BY "送检数" DESC;
```

### 手填表格（无需上传文件）

只有几行数据（预算、目标值、人工维护的对照表）时，专门做个 Excel 反而麻烦。数据源类型选 **「手填表格（无需上传）」**（`type=inline`）就能在页面上直接编辑：

- **表头**：点「添加列」写列名、选类型（文本 / 数字 / 日期 / 布尔）；
- **数据行**：点「添加行」逐个填；也可以把 Excel / 网页里的表格复制过来，粘进「粘贴导入」框（首行表头，Tab 或逗号分隔），点「粘贴导入」会按表头生成列并自动猜类型；
- 勾选「用 SQL 生成这张表」则不填数据行，直接写一条查询（`SELECT ... UNION ALL SELECT ...` 或 `VALUES` 列表），结果列名就是表头。SQL 与其它数据源一样支持多条语句，最后一条必须是 `SELECT` / `WITH`。

规则：

- 手填表格不读文件、不连数据库：列定义 + 数据行（或 SQL）就是全部内容，因此不参与「列选择 / 行筛选 / WHERE 片段」，但**计算列**仍然可用。
- 规模上限：50 列、5000 行、单元格 500 字符；数字 / 日期 / 布尔解析失败的单元格会置空，并在预览里给出警告（如「第 2 行「数量」不是有效数字：abc（已置空）」）。
- 保存后和普通数据源完全一样：可以被度量值、表格、看板引用，也能导出 Excel / CSV。

```jsonc
{
  "type": "inline",
  "inlineColumns": [
    { "name": "月份", "type": "Text" },
    { "name": "预算", "type": "Number" },
    { "name": "下达日期", "type": "Date" }
  ],
  "inlineRows": [
    ["2026-01", "120.5", "2026-01-05"],
    ["2026-02", "135", "2026-02-03"]
  ]
}
```

### 派生数据源（以其它数据源为输入）

新增数据源时把类型选成 **「其他数据源（SQL 派生）」**（`type=derived`）：它不读文件、不连数据库，而是把**已有的数据源**当作输入表，用一条 SQL 做二次筛选 / 关联 / 汇总，结果本身就是一张新的数据源，可以直接给度量值、表格、看板使用。

配置：

1. 勾选依赖数据源（可多选，按 ID 引用）；
2. 在「二次加工 SQL」里写 SQL，**数据源 ID 就是表名**（加双引号）：

```sql
SELECT "所属站点", COUNT(*) AS "送检数"
FROM "ds_devices"
WHERE "月份" = '2026-10'
GROUP BY "所属站点"
ORDER BY "送检数" DESC
```

多个依赖可以直接 JOIN：

```sql
SELECT t."名称", s."站点" AS "站点全称"
FROM "ds_devices" AS t
LEFT JOIN "ds_stations" AS s ON t."所属站点" = s."站点"
```

规则：

- 与「自定义 SQL」一样**可以写多条语句**（`;` 分隔）：前面可以用 `CREATE TEMP TABLE ... AS SELECT ...` 准备中间结果，最后一条必须是 `SELECT` / `WITH`。
- **刷新顺序**：读取派生数据源时**先刷新它的依赖**（依赖本身也可能是派生的，递归到最底层），再执行本层 SQL；任何一层的数据文件变了都会反映到结果里，派生结果不做缓存。
- 支持多层派生与多依赖 JOIN；循环依赖在保存和读取时都会被拒绝。
- 保存时校验：至少一个依赖、不能依赖自身、依赖必须存在、依赖链不能成环。
- 派生数据源不参与文件 / 工作表设置，「列选择 / 行筛选 / SQL WHERE 片段」对它不生效——SQL 就是它的全部加工。
- 上传文件保护照旧：文件只要被某个上游数据源引用，就不会被保留策略删除。


## 定时任务与推送

「定时任务」页按天 / 周 / 月自动生成报告，并通过邮件或企业微信群机器人推送。

| 配置 | 说明 |
| --- | --- |
| 频率 | 每天 / 每周（选星期）/ 每月（选几号），时区取服务器本地时间 |
| 报告期 | 不指定 / 当天 / 前一天 / 本周 / 上一周 / 本月 / 上个月，自动写入渲染任务的 `period` 参数 |
| 输出格式 | docx / pdf / html / pptx，可多选；服务器没有 PDF 转换器时自动跳过 PDF |
| 参数 | 额外的参数 JSON，与报告期一起传给模板 |
| 邮件收件人 | 逗号或换行分隔；附件为生成的报告文件（单封邮件附件合计上限 20 MB） |
| 企业微信 | 群机器人 Webhook（`https://qyapi.weixin.qq.com/...`），发送 Markdown 摘要 |
| 启用 | 关闭后不再自动触发，仍可「立即运行」 |

配置（`appsettings.json`）：

```json
{
  "Schedules": { "WorkerEnabled": true, "PollSeconds": 30 },
  "Notify": {
    "Enabled": true,
    "PublicBaseUrl": "https://reports.example.com",
    "Smtp": { "Host": "smtp.example.com", "Port": 587, "EnableSsl": true,
              "User": "report", "Password": "***", "From": "report@example.com" }
  }
}
```

- 调度器每 30 秒扫描一次；任务的「上次运行时间」会持久化，重启不会重复触发同一时刻。
- 多实例部署时建议只在一台实例上开启调度器（其余实例设 `Schedules:WorkerEnabled=false`），避免重复生成。
- 邮件未配置时任务仍会生成报告，只是不发送；页面顶部会提示。
- 手动「立即运行」与自动触发走同一套渲染管线，完成后在「概览 / 生成报告」里可下载。

## 界面皮肤（Liquid Glass）

`frontend/src/styles/glass.css` 在现有设计系统之上叠了一层「液态玻璃」外观：

- 页面背景是跟随主题色的柔和极光渐变（`--rs-primary-rgb`，换主题色自动跟随）；
- 卡片 / 工具栏 / 侧栏 / 弹窗 / 菜单使用半透明底 + 高光边；
- 只有顶栏、侧栏、搜索条、弹窗、菜单做 `backdrop-filter` 毛玻璃，普通卡片只做半透明，
  避免一页几十张卡同时模糊拖慢内网机器；
- 不支持 `backdrop-filter`、或系统开启「减少透明」时自动退回不透明底；
- 打印时自动还原白底，不影响报告打印。

关闭方式：删除 `main.ts` 里 `import './styles/glass.css'` 这一行，或直接删除该文件。

## 行级安全（RLS）

数据源可以按**角色**限制可见的行，用于「A 分公司只能看自己的数据」这类要求。

在数据源编辑页的「行级安全」里添加规则：

| 字段 | 说明 |
| --- | --- |
| 规则名 | 仅用于说明，例如「只看浦东」 |
| 适用角色 | Owner / Member；**留空 = 所有人** |
| 条件 | SQL WHERE 片段（DuckDB 语法），例如 `"公司" = '浦东'`、`"状态" <> '已删除'` |

行为：

- 多条规则命中时按 **AND** 组合，只会缩小可见范围；
- 读**数据库**数据源时条件会**一起下推到 SQL**，被过滤的行不会传出来；读 Excel 时在读取后过滤；
- **API Key 与定时任务渲染属于系统身份**（没有角色），按角色的规则不套用；需要连系统身份一起限制时，把规则的角色留空；
- 数据源缓存按「数据源 + 参数 + 角色」分开，不同角色不会拿到彼此的缓存结果；
- 保存时校验片段：不允许分号、SQL 注释和写操作关键字。

## 指标告警

「告警」页按天 / 周 / 月检查一个**标量指标**是否越过阈值，异常时通过邮件或企业微信通知。

```
当 [送检总数] > 100 时告警（每天 08:30，报告期 = 上一周）
```

- 条件支持 `>` `>=` `<` `<=` `=` `!=`；序列度量（带分组字段）不能用于告警；
- 频率与报告期复用定时任务的规则（每天 / 每周 / 每月 + `HH:mm`，报告期写入 `period` 参数）；
- 默认**仅在状态变化时通知**：正常 → 告警发一次「【告警】」，告警 → 恢复发一次「【恢复】」；
  关掉该开关则每次触发都通知；
- 每次评估都会记录 `最后状态 / 当前值 / 最后消息`，页面可直接「立即检测」；
- **消息对比**（可选）：选「环比 / 同比」后，消息会附上快照里的上期 / 去年同期值与变化率，
  例如「指标「送检总数」当前值 186，条件 > 100 成立，较上期 +12.0%（165）。」
  对比取渲染快照（与 Word 报告同一份历史），需要先设置**报告期**；找不到快照时写「较上期无数据」；
- 通知渠道与定时任务一致（SMTP 邮件 + 企业微信群机器人），未配置邮件时仍会记录状态。

配置（`appsettings.json`）：

```json
{ "Alerts": { "WorkerEnabled": true, "PollSeconds": 30 } }
```

接口：`GET/POST /api/alerts`、`POST /api/alerts/{id}/run`、`POST /api/alerts/{id}/toggle`、`DELETE /api/alerts/{id}`。

## 文件夹（分组）

内容多了以后，可以在项目内部再分一层文件夹（项目 → 度量值 → 文件夹）。文件夹只是分组标签，不是独立实体：

- 在任一列表行点「📁 移动到文件夹」，选已有文件夹或直接输入新名称；留空即「未分类」；
- 左侧项目树会在对应类型下显示文件夹节点，点击即按该文件夹过滤列表（URL 上是 `?project=…&folder=…`）；
- 文件夹按 **类型 + 项目** 隔离：同名文件夹在度量值和表格之间互不影响；
- 重命名采用「批量改写」语义，改名到已存在的文件夹等于合并；
- 删除项目时文件夹随内容一起迁移到「默认项目」，不会丢数据。

接口：`GET /api/folders`、`POST /api/folders/move`、`POST /api/folders/rename`。

## 项目参数

参数是**项目级定义**，在「项目管理 → 参数」里维护：

| 字段 | 说明 |
| --- | --- |
| 参数名 | SQL 里 `{{p:参数名}}` 的名字，同一项目内唯一 |
| 类型 | `number` 数值 / `text` 文本 / `bool` 布尔 / `date` 日期 / `enum` 枚举 |
| 默认值 | 看板与报表没有给值时使用 |
| 枚举选项 | 仅枚举类型，逗号分隔 |

- 保存数据源 / 度量值 / 表格时，`{{p:}}` 引用会按**所属项目**校验：未定义的参数直接报错「参数「x」未在项目「y」中定义」。
- 类型决定 SQL 里的写法：数值不加引号、布尔写成 `TRUE/FALSE`、日期规范成 `'yyyy-MM-dd'`、文本/枚举加引号转义。
- 看板参数输入卡片的控件由参数类型决定（数值框 / 文本框 / 开关 / 日期 / 下拉），下拉选项来自枚举定义。
- 「参数管理」在项目卡片右下角的「参数」按钮里；参数随项目改名一起迁移。
- 可选参数留空即「全部」；多选枚举留空（空数组）同样视为「全部」，不会拿空串去比较。

## 参数化查询

数据源、度量值、表格的 SQL / 筛选里可以写 `{{p:名称}}` 占位符，运行时由「生成报告」的参数 JSON 或看板参数输入卡片提供值：

| 位置 | 示例 |
| --- | --- |
| 数据源自定义 SQL / 派生 SQL | `WHERE "月份" = {{p:月份}}` |
| 数据源 SQL WHERE 片段 / 行筛选值 | `"数量" >= {{p:min}}` |
| 数据源计算列表达式 | `{{p:前缀}} || "-" || "类别"` |
| 数据库数据源的查询 SQL | `SELECT * FROM t WHERE site = {{p:站点}}` |
| 度量值 / 表格的 SQL 与筛选 | 同表格筛选（沿用原有 `{{p:}}` 支持） |

规则：

- 数字原样替换，其它按**字符串**加引号（`'2026-10'`）；所以**不要再写一层引号**：`= '{{p:月份}}'` 会变成 `= ''2026-10''`。
- 缺参数会直接报错「SQL 中使用的模板参数未提供：xxx」，不会静默返回空数据。
- 数据源读取缓存按「文件 + 配置 + 参数值」区分，换参数不会命中旧缓存。

### 看板里的参数输入

看板设计器左侧新增「参数输入」卡片：

| 配置 | 说明 |
| --- | --- |
| 参数名 | 对应 SQL 里的 `{{p:参数名}}`（同一看板内唯一） |
| 显示标签 | 卡片上显示的字段名 |
| 控件类型 | 文本 / 下拉 / 日期 |
| 下拉选项 | `select` 用，逗号分隔（手填） |
| 默认值 | `dashboard.params` 里没有该键时使用 |

改输入值后看板所有卡片会用新参数重新取数；导出 HTML/PDF 时参数卡片渲染为「标签 + 当前值」的静态文本。

> P1 范围：参数值来自「生成报告」的参数 JSON 或看板参数卡片；下拉选项目前手填，暂不支持"选项来自 SQL"或参数联动。

## 项目管理

左侧「项目管理」按项目组织内容：每个项目下挂 数据源 / 度量值 / 表格 / 模板 / 看板，并显示数量；点某个类型会跳到对应列表页并自动按该项目过滤（地址栏带 `?project=<项目名>`，刷新/分享/后退都保持）。

- 项目是**独立实体**（名称即标识）：可以新建、重命名、写说明；重命名会把该项目下的所有内容一起迁到新名字。
- 删除非默认项目时，里面的内容会**移到「默认项目」**，不会丢数据；「默认项目」本身不能删除。
- 历史数据无需迁移：已有的 `project` 名称会在启动/加载时自动登记成项目（`projects.json` / PostgreSQL 的 `definition` 表 `kind=Project`）。
- 「项目管理」页（左侧「管理」或 `/projects`）可以查看每个项目的内容数量和说明。

## 合并多个 Excel 文件

同一个数据源可以配置**多个结构相同的 xlsx**，读取时按顺序纵向合并成一张表，适合按月、按站点、按批次拆分的明细文件。

配置方式（数据源编辑 → Excel 文件）：

1. 「文件路径」填主文件；「合并文件」里继续添加其它文件（可上传，也可直接填路径）。
2. 「工作表」与「表头行」对**所有文件**生效，因此要求每个文件都有同名工作表。
3. 可选「来源列名」（例如 `来源文件`），填写后合并结果会多一列记录每行的来源文件名。

合并规则：

- 按**列名**对齐，文件之间的列顺序可以不同；列取所有文件的并集，顺序按首次出现的顺序。
- 某个文件缺少某列时，该列在这些行上为空，并给出「缺少列」警告。
- 同一列在不同文件中的类型不一致（例如一处是数字、一处是文本）时，整列降级为文本，并给出警告。
- 行顺序按文件配置顺序；每个文件内部的顺序与单独读取时一致。
- 合并之后才会执行计算列、列选择、行过滤、SQL 片段与自定义 SQL，所以这些加工规则对合并结果统一生效。
- 文件修改后会按修改时间自动重新读取；单个数据源最多 50 个文件。

```jsonc
// datasources.json 中的样子
{
  "filePath": "data/uploads/2026-01.xlsx",
  "extraFiles": ["data/uploads/2026-02.xlsx", "data/uploads/2026-03.xlsx"],
  "sourceFileNameColumn": "来源文件",
  "sheet": "明细",
  "headerRow": 1
}
```

## 报表快照与同比 / 环比

每次成功生成报告，系统会把这次用到的**度量值**和**表格**结果保存成一份快照（按报告期归档）。数据源下周换成新文件后，仍然可以在报告里引用上一期、去年同期的数字。

### 报告期

快照按"报告期"归档，报告期有两种来源：

1. 生成页「报告期与对比」：选择类型（日 / 周 / 月 / 季 / 年 / 自定义区间）和起止日期，自动得到 `2026-W46`、`2026-11` 之类的标签；
2. 模板参数 `period`：如果只填了参数、没选报告期，系统会尝试解析 `2026-W46`、`2026-11`、`2026-11-23`、`2026Q4`、`2026年11月`、`2026-11-18~2026-11-24` 等写法。

对比对象的选择规则：

| 对比 | 规则 |
| --- | --- |
| 环比 | 同一模板下、**结束日期不晚于本期开始**、开始日期最晚的一份快照 |
| 同比 | 开始日期最接近"本期开始 − 1 年"、粒度一致、差值不超过一个周期长度的快照 |
| 同一期重跑 | 起止日期完全相同视为同一期，不会拿自己做对比 |

也可以在下拉框里手动指定「环比对比快照」「同比对比快照」。任务详情会回显实际对比的是哪一期，正文里也会以警告提示，避免误读。

### 模板标签

```
本期：{{m:m_total}}
上期：{{prev:m_total}}（变化 {{prevDiff:m_total|+0;-0}}，{{prevPct:m_total|+0.0%;-0.0%}}）
去年同期：{{yoy:m_total}}（同比 {{yoyPct:m_total|+0.0%;-0.0%}}）
```

| 标签 | 含义 |
| --- | --- |
| `{{prev:ID}}` / `{{yoy:ID}}` | 上一期 / 去年同期的值 |
| `{{prevDiff:ID}}` / `{{yoyDiff:ID}}` | 与上期 / 去年同期的差值 |
| `{{prevPct:ID}}` / `{{yoyPct:ID}}` | 变化率（默认格式 `0.00%`；上期为 0 时留空） |

- 都支持 `|格式` 覆盖，也支持 `{{prev:m:ID}}` 写法。
- 图表系列名同样可用：`{{prev:m_monthly}}` 画上期曲线，`{{yoy:m_monthly}}` 画去年同期曲线；`{{prevDiff:...}}` 画差值（按分类名对齐）。
- 找不到快照时不编造数字：输出为空并给出警告（例如"未找到去年同期快照"）。
- 这些标签目前只在 **DOCX 模板**中生效；HTML / PPTX 模板仍按原有的 `{{metric.*}}` / `{{table.*}}` 渲染。

### 表格对比

表格定义里可以勾选「快照对比」：

| 配置 | 说明 |
| --- | --- |
| 对比方式 | 上一期 / 去年同期 / 两者 |
| 对齐键 | 默认是分组字段（明细表需要自己指定一个键列） |
| 列后缀 | 默认 `_上期`、`_同比`，可修改 |
| 追加仅上期存在的行 | 默认开启，用来展示"已撤销的站点"等 |

生成时会按对齐键把上期表格对齐，追加原始值列：

| 所属站点 | 送检数 | 送检数_上期 | 送检数_同比 |
| --- | --- | --- | --- |
| 城南变 | 32 | 30 | 28 |
| 老站（仅上期有） | | 12 | 10 |

变化量/变化率不需要新语法，用表达式列即可：`[送检数] - [送检数_上期]`、`[送检数] / [送检数_上期] - 1`，格式设为 `0.00%`。

### 存储与配置

- 位置：`data/tenants/{id}/data/snapshots/{模板ID}/`，gzip 压缩，`index.json` 记录期次索引。
- 内容：期间（标签/起止/粒度）、参数、数据源文件路径、用到的指标（标量+序列）、用到的表格（列+行，默认最多 2 万行）。
- 同一期重跑保留多个版本，读取时取最新一版。
- 清理：每模板保留最近 60 期且在 24 个月内的快照。

```jsonc
"Snapshots": {
  "Enabled": true,
  "CaptureAllMetrics": false,   // true = 每次额外保存全部度量值
  "MaxTableRows": 20000,
  "KeepPerTemplate": 60,
  "KeepMonths": 24
}
```

> 快照是**生成那一刻**拍的：先出本期的报告，再替换数据源文件。顺序反了，本期数字就无法再算出来。
> 启用功能之前的历史期没有快照，因此第一年的同比会为空；因为你们保留了旧的 xlsx，可以写一个一次性回填脚本，按历史期把数据源指向旧文件各跑一次来补齐。

## 模板标签

标签可以写在正文、表格单元格、页眉页脚中。Word 常把一段文字拆成多个 run，渲染器会跨 run 识别标签。

### 行内指标

```
{{m:m_total}}
{{m:m_rate}}
{{m:m_rate|0.00%}}
```

- `m:` 后接度量值 ID（也兼容度量值名称）。
- `|` 后是本次使用的格式，省略时使用度量值自身的格式。
- 序列度量（配置了分组字段）不能用于行内标签，请在图表中使用。

带条件的标签（按数值大小加前缀）：

```
{{m:m_change|>0:增加|<0:减少|0.00}}
{{m:m_change|>0:增加|<0:减少|=0:持平|0}}
{{m:m_change|>100:超标|else:正常|#,##0}}
```

- `|` 后面可以写多个片段：`>0:增加`、`>=0:正常`、`<0:减少`、`=0:持平`、`else:其他`，最后一个非条件片段作为格式；
- 按书写顺序匹配，**命中条件时数值取绝对值**（`-8` 输出为「减少8.00」），由前缀表达方向；
- 条件文字里用 `{}` 指定数字的位置，就能做后缀：`>0:{}↑` → 「12↑」、`>0:增加{}个` → 「增加12个」；
- 无条件的固定前后缀用 `pre:文字` / `post:文字`：`{{m:x|post:个}}` → 「12个」，`{{m:x|pre:共|post:个}}` → 「共12个」；
- `prev:` / `yoy:` / `prevDiff:` / `yoyDiff:` / `prevPct:` / `yoyPct:` 同样支持条件片段。

### 条件字体颜色

标签后加 `color:` / `rank:` 片段即可按数值上色，颜色写名称或 `#RRGGBB`：

```
{{t:tbl_week.缺陷数|color:>100=red,<50=green|#,##0}}   超过 100 红，低于 50 绿
{{t:tbl_week.缺陷数|rank:top3=red,bottom3=green}}        本列前 3 名红，后 3 名绿
{{m:m_total|color:>=1000=red}}                          单个度量值同样可用
```

- `color:` 支持 `>` `>=` `<` `<=` `=` `!=`，按书写顺序匹配；
- `rank:` 按**整列**排名（汇总行不参与）：`top3` / `bottom3`，并列共享名次；
- 两种都写时 **rank 优先**，没有名次的值再走阈值；
- 只有数字会被着色，文本和空值保持原样；`rank:` 只对表格列有意义（行内单个值没有序列）；
- 着色只改这一段的字体颜色，同段落其它文字的格式不受影响。

**也可以不写标签**：表格编辑器里每列右侧的调色板按钮可以直接选「前三名标红」「后三名标绿」
「大于 100 标红」等预设，渲染时和标签规则**合并生效**——冲突时以标签为准，不冲突时两者都起作用。
看板的表格卡片同样套用这些列规则（HTML 导出也带颜色）；标签语法只作用于 Word。

### 模板参数

```
{{p:reportNo}}
{{p:period}}
```

生成报告时需要填写对应的参数；值中也可以继续使用 `{{p:...}}`（度量值过滤条件支持参数替换）。

### 内置函数

```
{{now}}
{{now|yyyy年M月d日}}
```

### 表格循环

在表格的一行中放入循环标签，并在同一行的其它单元格放入字段标签：

| 序号 | 设备编号 | 检测日期 | 检测结论 |
| --- | --- | --- | --- |
| `{{#t:ds_devices}}{{t:ds_devices.__index}}` | `{{t:ds_devices.设备编号}}` | `{{t:ds_devices.检测日期}}` | `{{t:ds_devices.检测结论}}` |

- `{{#t:表格ID}}` 标记模板行；整行会按数据行数克隆，模板行本身被移除。**查找顺序是先“表格”后数据源**，同名时优先使用表格。
- `{{t:表格ID.字段名}}` 取当前行字段值；`__index` 为 1 开始的行号。
- 模板行里 `{{#t:...}}` 与 `{{t:...}}` 的前缀可以一个用 ID、一个用名称，两种都能匹配。
- 字段格式可用 `|` 覆盖：`{{t:ds_devices.检测日期|yyyy-MM-dd}}`。
- 表格循环按“行”展开，不支持嵌套循环。
- 生成的每个数据行会设置为“禁止跨页断行”，避免一行被拆到两页。

### 表格（筛选 / 分组）

“表格”是从数据源派生出来的结果集，配置一次就能被多个模板复用。两种模式：

**明细表**：选几列 + 筛选条件 + 排序 + 行数上限，得到子集。

**分组汇总表**：指定分组字段，每行是一个分组值，其余列用聚合或表达式：

| 列名 | 类型 | 配置 |
| --- | --- | --- |
| `送检数` | 聚合 | `count` |
| `合格数` | 聚合 | `count`，列条件 `检测结论 = 合格` |
| `缺陷数` | 聚合 | `sum(缺陷数)` |
| `合格率` | 表达式 | `[合格数] / [送检数]` |

对应标签：

```
{{#t:tbl_station}}{{t:tbl_station.所属站点}}
{{t:tbl_station.送检数}}
{{t:tbl_station.合格率|0.00%}}
```

规则：

- 分组列的列名就是分组字段名（上例中是 `所属站点`）。
- 聚合列可以带一个“列条件”，只统计满足条件的行（`FILTER (WHERE ...)`）——`合格数`、`不合格数` 就是这样算出来的。
- 表达式列按行计算，用 `[列名]` 引用同一行的其它列；只能引用它左边的列。支持 `+ - * / %`，以及：
  - 数学：`abs / round / floor / ceil / sqrt / min / max`
  - 逻辑：`if / ifnull / coalesce / isnull / gt / lt / gte / lte / eq / neq`
  - 文本：`concat / len / trim / lower / upper / left / right / replace / substring / split_part / strpos / starts_with`
  - 日期：`today / now / year / month / day / last_day / date_trunc / date_add / date_sub / date_diff`
  - 日期以 ISO 文本（`2026-03-15`）表示，可直接作为文本列输出；`date_diff` 按整单位计算、`b` 晚于 `a` 时为正。
  - 例：`date_diff([登记日期], today(), "day")`、`substring([工单号], 1, 4)`、`split_part([邮箱], "@", 2)`。
- 典型计算列：**合格率** = `[合格数] / ifnull([总数], 1)`，格式填 `0.00%`（值算成 0–1 的小数，`%` 由格式乘以 100）。
  也可以直接算成百分数：`[合格数] / ifnull([总数], 1) * 100`，格式填 `0.0`。
  分母可能为 0 时一定要用 `ifnull(分母, 1)`，否则会抛「度量值表达式除数为0」。
- 筛选条件、列条件里的值都支持 `{{p:参数名}}`。
- 排序写“列名”（分组字段名也算）；按表达式列排序时会在取数后于内存中排序，再应用行数上限。
- 表格名和 ID 都可以出现在标签里，查找不区分大小写。

#### 显示格式

数字列默认带千分位（`#,##0.##`）。表格页提供两处设置：

- 「数字列默认格式」：作用于所有没单独设置格式的数字列，SQL 模式同样生效；
- 列定义里的「格式」：只作用于该列，优先级更高。

| 需求 | 格式写法 |
| --- | --- |
| 带千分位整数 | `#,##0` |
| 带千分位、最多两位小数（默认） | `#,##0.##` |
| 无千分位整数 | `0` |
| 无千分位、最多两位小数 | `0.##` |
| 百分比 | `0.0%` / `0.00%` |
| 日期 | `yyyy-MM-dd` / `yyyy年M月d日` |

- 标签里仍可用 `|格式` 覆盖列格式：`{{t:tbl_station.进厂煤量|0.00}}`。
- 表达式列（如合格率）单独设格式，不受表级默认影响。
- 同一套格式同时用于 DOCX / HTML / PPTX 和表格预览，避免各处显示不一致。

#### 关联多个来源（JOIN，可视化配置）

表格编辑页的「关联（可选，可加多个）」是一个可视化 builder，不用写 JSON：

| 配置 | 说明 |
| --- | --- |
| 主来源类型 / 主来源 | 可以是**数据源**，也可以是已保存的**表格**（表上建表） |
| 关联来源 | 每行一个：类型（数据源 / 表格）、来源、别名（默认等于来源 ID）、关联方式（内/左/右/全） |
| 关联字段 | 左侧选主来源的字段，右侧选关联来源的字段，等值连接 |

- **关联键不唯一会给出警告**：例如关联来源每个站点有多行，结果行会被放大（预览里会看到「关联键「站点」不唯一（5 个键重复）」）。要避免就先把多的一侧聚合成一行再关联。
- **循环引用会被拒绝**：表格 A 关联表格 B、B 又（间接）关联 A 时，保存直接返回 400。
- 主来源和关联来源的**列**由 `POST /api/sources/columns` 提供，界面上的字段下拉就是用它拉取的（不需要先保存表格）。
- 关联方式：内连接只保留两边都匹配的行；左连接保留主来源全部行；右 / 全连接同理。

等价 JSON（`datasources.json` / `tables.json` 里的样子）：

```jsonc
{
  "sourceKind": "table",          // 或 "datasource"
  "sourceId": "tbl_site",
  "joins": [
    {
      "kind": "table",            // 或 "datasource"
      "sourceId": "tbl_owner",
      "alias": "o",
      "type": "left",
      "on": [{ "left": "tbl_site.所属站点", "right": "o.所属站点" }]
    }
  ]
}
```

旧的“参与关联的表”说明仍然适用：

- 关联条件写 `别名.字段`，例如 `ds_devices.所属站点 = stations.站点`。
- 列、筛选、分组里取值时，字段名不带别名会自动在已关联的表中查找；**多个表都有同名字段时必须写别名**，否则会报“字段在多个数据源中都存在”。
- 关联表里的字段同样可以聚合、分组、做条件统计。
- 排序仍按输出列名；明细表的默认顺序是主表的原始行序。

```
主表 ds_devices（别名 ds_devices）
  LEFT JOIN ds_stations AS s
  ON ds_devices.所属站点 = s.站点
```

#### 读取时的合计行

导出的明细表常常自带一行「合计 / 总计」，读取规则：

- 合计行在**数据下方**：默认在它之前停止读取（不会把合计行当成数据行参与后续统计）。
- 合计行在**数据上方**（常见于从别的系统导出的表格）：会**跳过这一行并继续读取**后面的数据行，预览里给出「第 2 行看起来是合计行，已跳过…」的提示。
  以前这种情况会直接截断成 0 行，现在不会了。
- 整张表**只有一行合计**：会作为数据行保留，并给出提示。
- 想自己控制：数据源编辑页可以填「数据起始行」（跳过表头上方的标题/合计行），或取消「遇到合计/总计行时停止读取」把合计行也当作数据。
- 合计行在数据**中间**时可选「停止读取」（默认）或「跳过该行、继续读取后面的数据」。
- 合计行的识别关键词可以配置：默认 `合计 / 总计 / 小计`，匹配数据区每行前 4 个单元格（等于或以它开头即算，忽略全角/半角空格）；
  填了自定义关键词（如「全公司合计」「全区汇总」）后，默认词表被替换。

#### 汇总行（合计行）

表格编辑页勾选「在表格里加一行汇总」即可：

| 配置 | 说明 |
| --- | --- |
| 位置 | **表末**（默认）或**表首** |
| 标签 | 显示在标签列的文字，如 `合计` / `总计` |
| 标签所在列 | 默认第一列 |
| 加粗 | 默认开；DOCX / HTML / PPTX / Excel 导出里都会加粗 |
| 逐列 | 每列选 `sum` / `count` / `countDistinct` / `avg` / `min` / `max` / **表达式** / 固定文本 / 不汇总 |

要点：

- 汇总行在**排序与行数限制之后**插入，所以它**不占数据行的名额**（`limit=3` 仍是 3 行明细 + 1 行合计），也不受筛选、排序影响。
- **没有单独配置的数字列默认求和**；文本列默认留空，可配 `count`（如「共 N 行」）或固定文本。
- **表达式列不求和**：汇总行会用同一表达式、以其所引用列的合计值重新计算。例如 `合格率 = [合格数] / ifnull([总数], 1)`，
  汇总行显示的是「合格数合计 ÷ 总数合计」，而不是各行比率之和（后者对百分比来说是错的）。表达式引用另一个表达式列也会递归重算。
- 想换别的口径，给该列单独选聚合方式 / 表达式 / 文本；单个表达式算不出来（如除数为 0）时该格留空，并在预览里给出警告。
- 百分比类列用**表达式加权**，不要用平均：`expression: "1 - SUM(\"缺陷数\") / SUM(\"送检数\")"`。表达式直接用 SQL（DuckDB），可以引用结果列做 `SUM / COUNT / AVG` 等。
- 汇总行会出现在所有输出里：Word / HTML / PPTX / 预览 / Excel、CSV 导出。
- 表格没有数据行时不加汇总行（避免出现一个孤零零的「合计 0」）。

```jsonc
"summaryRow": {
  "position": "bottom",          // bottom | top
  "label": "合计",
  "labelColumn": "所属站点",
  "style": "bold",
  "columns": [
    { "name": "合格率", "expression": "1 - SUM(\"缺陷数\") / SUM(\"送检数\")" },
    { "name": "备注",   "text": "—" }
  ]
}
```

> 注意：表格**列**的表达式用的是另一套轻量语法（`[字段名]`，如 `1 - [缺陷数] / [送检数]`）；**汇总行**的表达式是标准 SQL，两者不要混用。

#### SQL 模式

“表格”切换到 SQL 后，直接写一条 SQL 就能得到结果集，列名就是标签字段：

```sql
SELECT 月份,
       COUNT(*)        AS 送检数,
       SUM(缺陷数)      AS 缺陷数
FROM "ds_devices"
GROUP BY 月份
ORDER BY 月份
```

- 上方勾选要加载的数据源，SQL 里用数据源 ID 作为表名（加双引号）。
- 只允许**单条** `SELECT` / `WITH` 语句；分号拼接多条会被拒绝。
- 参数用 `{{p:名称}}`；数字参数原样代入，其它按字符串字面量并转义。
- 返回的列决定标签字段；列格式可以在“预览”后按列名设置，也可以在标签里用 `|格式` 覆盖。
- 排序与行数上限仍然生效（包一层 `SELECT * FROM (...)` 后排序/截断）。
- DuckDB 以 `enable_external_access=false` 运行，SQL 读不到本地文件或网络。

### 原生图表

图表数据来自“序列度量”（度量值配置了分组字段）。

**多系列图表**：把标签写进图表系列名：

```
{{m:m_monthly}}
```

**单系列图表（如饼图）**：可以直接写在图表标题中：

```
{{m:m_results}}
```

生成后会：

- 替换分类缓存和数值缓存；
- 同步替换图表内嵌的 Excel 工作簿数据（右键“编辑数据”仍可看到真实明细）；
- 把系列名替换为度量值的显示名称；
- 如果是标题标签，会从标题中移除标签本身，保留标题其余文字。

数值显示的规则（从高到低）：

1. 标签里写的格式，例如 `{{m:m_rate|0.00%}}`；
2. 度量值自身的“输出格式”；
3. 两者都没有时，保留模板图表原本的数字格式。

选中的格式会写入图表缓存，并同步写到内嵌工作簿的单元格，所以 Word 里的“编辑数据”看到的格式与报告一致。

图表类型、颜色、图例、数据标签等格式保持不变；分类数量变化时，图表会按新数据重绘。

## HTML 与 PPTX 模板

除 Word 外，也支持上传 `.html` / `.htm` 与 `.pptx` 模板（模板类型在上传时按扩展名自动识别）。

### HTML 模板

- 占位符：`{{params.名称}}` 或 `{{名称}}`（模板参数）、`{{metric.<度量ID>}}`、`{{table.<表格ID>}}`。
- `{{metric.*}}` 输出度量值的格式化结果（序列度量输出摘要文本），结果会做 HTML 转义。
- `{{table.*}}` 会生成一个带表头和数据行的 `<table border="1" cellpadding="4">`。
- 模板里的 CSS / 脚本原样保留；输出文件是 `.html`，可直接浏览器打开或归档。
- HTML 模板目前只输出 HTML 格式。

```html
<h1>设备巡检报告</h1>
<p>统计周期：{{params.period}}</p>
<p>送检总数：{{metric.m_total}}</p>
{{table.tbl_station}}
```

### PPTX 模板

- 文本占位：`{{params.名称}}`、`{{metric.<度量ID>}}`（序列度量输出「分类 | 值」摘要，最多 20 项）。
- 表格形状：把某个形状的文本只留 `{{table.<表格ID>}}`，生成时会把这个形状替换成真实表格（最多 50 行）。表头/数据行样式与列宽比例会从名为包含 `table_style` 的示例表格读取。
- 图表：系列名写 `{{metric.<度量ID>}}` 或 `{{m:<度量ID>}}`，会替换图表的分类与数值缓存。
- PPTX 模板目前只输出 PPTX 格式；选择其他格式会收到警告。

## 度量值

### 基础度量

| 聚合 | 说明 |
| --- | --- |
| `sum` | 求和 |
| `count` | 计数（字段可留空表示行数） |
| `countDistinct` | 去重计数 |
| `avg` | 平均值 |
| `min` / `max` | 最小 / 最大 |
| `concat` | 按原行顺序串接 |
| `concatDistinct` | 去重后串接 |
| `first` / `last` | 首条 / 末条 |

配置“分组字段”后，度量值变为序列，可用于图表，例如按“月份”分组得到 `2026-01 … 2026-10`。

过滤条件支持：

```
=  !=  >  >=  <  <=  contains  notContains  startsWith  in  notIn  isNull  notNull
```

`in` / `notIn` 的值用逗号分隔；值中可以使用 `{{p:参数名}}`。

### 派生度量

用 `[度量值ID]` 引用其它度量，支持四则运算、括号和常用函数：

```
[m_pass] / [m_total]
round([m_defects] / [m_total], 2)
```

可用函数：`abs`、`round`、`floor`、`ceil`、`sqrt`、`min`、`max`、`ifnull`。

`round` 支持一位或两位参数：`round([m_rate] * 100, 1)`。

### SQL 度量

度量值同样支持直接写 SQL（“SQL”模式）。返回一列一行 = 标量指标；返回两列 = 序列（第一列分类，第二列数值），可以直接用于原生图表：

```sql
-- 标量
SELECT COUNT(*) FROM "ds_devices" WHERE 检测结论 = '合格'

-- 序列
SELECT 月份, COUNT(*) FROM "ds_devices" GROUP BY 月份 ORDER BY 月份
```

- 勾选要加载的数据源，SQL 用数据源 ID 引用；可以自己写 JOIN。
- 只允许单条 `SELECT` / `WITH`；参数用 `{{p:名称}}`。
- 输出格式仍按度量值的“输出格式”套用，也可以在标签里用 `|格式` 覆盖。
- 序列度量不能用在行内标签里，和普通序列度量一致。

### 输出格式

格式字符串使用常见的 Excel 风格：

```
#,##0
#,##0.00
0.00%
yyyy-MM-dd
```

也支持前后缀，例如 `¥#,##0.00`、`#,##0 台`。

`0` 是必填位数，`#` 是可省略位数，因此 `#,##0.##` 会把 `1` 显示成 `1`、把 `1.5` 显示成 `1.5`，而 `0.00` 会显示成 `1.00`。

## 模板标签速查

| 标签 | 位置 | 作用 |
| --- | --- | --- |
| `{{m:ID}}` | 正文 / 页眉页脚 | 行内指标 |
| `{{m:ID\|格式}}` | 正文 / 页眉页脚 | 行内指标并覆盖格式 |
| `{{p:参数名}}` | 任意位置 | 模板参数 |
| `{{now\|格式}}` | 任意位置 | 当前日期时间 |
| `{{#t:数据源ID}}` | 表格模板行 | 标记循环行（先匹配表格，再匹配数据源） |
| `{{t:数据源ID.字段}}` | 表格模板行 | 取当前行字段 |
| `{{t:数据源ID.__index}}` | 表格模板行 | 当前行序号 |
| `{{m:ID}}` | 图表系列名 / 单系列图表标题 | 绑定序列度量 |

## 项目结构

```
ReportStudio/
  src/ReportStudio.Core/
    Data/           xlsx 读取、数据库读取（Provider + SQL 方言）、DuckDB 内存表、过滤条件、SQL 守卫
    Data/Providers/ 连接器注册表：IDataSourceProvider / IDatabaseProvider / ISqlDialect
    Metrics/        度量值引擎、表达式、格式化
    Tables/         表格（明细 / 分组汇总 / 多表关联 / SQL）构建
    Dashboards/     看板数据计算、独立 HTML / SVG 渲染
    Docx/           模板扫描、标签替换、表格循环、图表更新
    Rendering/      PDF（Word / LibreOffice / Chromium）、HTML / PPTX 模板渲染
    Seed/           示例数据、示例度量值、示例表格
    Tenancy/        租户注册表、平台用户、任务存储、签名下载、报告期、快照
    Models.cs       数据模型
    Json.cs         运行数据存储（ReportStore：定义的内存视图 + 版本化写入）
    DefinitionContract.cs  五类定义的共同接口（ID / 名称 / 项目 / 版本 / 更新时间）
    Storage/        存储后端：JSON 与 PostgreSQL 仓储（租户、账号、五类定义）
  src/ReportStudio.Web/
    Api.cs          数据源 / 度量值 / 表格 / 模板 / 报告 API
    Api.Auth.cs     注册 / 登录 / 登出 / 当前用户 / 切换租户
    Api.Tenant.cs   当前租户信息与成员管理
    Api.Jobs.cs     渲染任务与签名下载
    Api.Dashboards.cs 看板 CRUD、卡片数据计算、图片上传与 HTML / PDF 导出
    Auth.cs         身份中间件、租户解析与建租户请求
    CleanupService  保留策略清理
    Rendering/RenderJobs.cs  队列 worker 与渲染执行
    Program.cs      应用入口与 DI
    wwwroot/        前端构建产物（由 frontend/ 构建）
  frontend/
    src/views/      概览 / 生成 / 数据源 / 度量值 / 表格 / 模板 / 看板 / 租户成员 / 用户管理 / 登录注册
    src/lib/        API 客户端、主题、格式化
    src/stores/     Pinia：认证、界面偏好
    vite.config.ts  构建输出到 ../src/ReportStudio.Web/wwwroot
  tests/ReportStudio.Tests/   xUnit 测试（格式、表达式、xlsx、数据库源、度量值、表格、docx、图表、租户、签名、快照与对比）
  tools/TemplateSeed/  用 Word COM 生成示例模板
  tools/StorageMigrate/ 租户元数据迁移到 PostgreSQL、检查目标库（--check / --exec）
  samples/              示例 xlsx / docx
  data/                 运行时数据（按租户分区）
```

## API

所有接口在 `/api` 下，返回 JSON（文件下载除外）。除健康检查、签名下载、认证和管理接口外，**都需要平台用户 Cookie 或 `Authorization: Bearer <api key>`**。

写接口（数据源 / 度量值 / 表格 / 模板 / 看板）都支持 `version` 乐观锁：请求体里带上读到的 `version`，被别人抢先保存时返回 **409** 与 `currentVersion`，详见「存储后端」。

| 方法与路径 | 作用 |
| --- | --- |
| `POST /api/auth/register` | 注册平台账号（第一个账号为平台管理员；默认每个新账号创建独立租户） |
| `POST /api/auth/login` | 邮箱 + 密码登录，写入 Cookie |
| `POST /api/auth/logout` | 退出登录 |
| `GET /api/auth/me` | 当前用户、当前租户与可访问的租户列表 |
| `POST /api/auth/switch-tenant` | 切换当前租户（重新签发 Cookie） |
| `GET /api/tenant` | 当前租户信息与成员列表 |
| `POST /api/tenant/rename` | 重命名当前租户（所有者） |
| `POST /api/tenant/members` | 按已注册邮箱邀请成员（所有者） |
| `POST /api/tenant/members/{userId}/role` | 修改成员角色（所有者） |
| `DELETE /api/tenant/members/{userId}` | 移除成员（所有者） |
| `GET /api/state` | 当前租户的数据源、度量值、表格、模板、最近报告、项目清单（`projects`）与 PDF 转换器状态（`wordAvailable` / `pdfAvailable`） |
| `GET /api/projects` | 项目清单（含各类内容数量、是否默认项目） |
| `POST /api/projects` | 新建 / 重命名 / 修改项目说明（body：`{"id":…,"name":…,"description":…}`；改名会同步迁移该项目下的内容） |
| `DELETE /api/projects/{id}` | 删除项目，内容自动移到「默认项目」（默认项目本身不能删除） |
| `GET/POST /api/datasources` | 列出 / 新增或更新数据源 |
| `DELETE /api/datasources/{id}` | 删除数据源 |
| `POST /api/datasources/inspect` | 读取工作簿的工作表与命名区域 |
| `POST /api/datasources/db/test` | 测试 MySQL / SQLite 数据库连接 |
| `POST /api/datasources/db/inspect` | 读取数据库表清单与字段 |
| `POST /api/datasources/preview` | 按临时定义预览数据（含列选择 / 过滤 / SQL 加工；可带 `params` 提供 `{{p:}}` 值） |
| `POST /api/datasources/{id}/preview` | 按已保存定义预览数据 |
| `POST /api/datasources/export` | 把数据源导出为 `xlsx` / `csv`（body：`{"definition":…,"format":"xlsx"}`） |
| `POST /api/uploads` | 上传 xlsx / xlsm 或 SQLite 数据库文件 |
| `GET/POST /api/metrics` | 列出 / 新增或更新度量值 |
| `GET /api/metrics/values` | 计算并返回全部度量值的当前结果 |
| `DELETE /api/metrics/{id}` | 删除度量值 |
| `POST /api/metrics/test` | 试算一个未保存的度量值 |
| `GET/POST /api/tables` | 列出 / 新增或更新表格 |
| `DELETE /api/tables/{id}` | 删除表格 |
| `POST /api/tables/test` | 按草稿定义生成表格并预览前 50 行 |
| `POST /api/tables/export` | 把表格导出为 `xlsx` / `csv`（body：`{"table":…,"params":{},"format":"csv"}`） |
| `POST /api/sources/columns` | 查询数据源或表格的列与行数（body：`{"kind":"table","id":"tbl_x"}`），关联配置的字段下拉用它 |
| `POST /api/templates/upload` | 上传 docx / html / pptx 模板（表单可带 `project`、`name`） |
| `POST /api/templates/{id}` | 修改模板名称与所属项目 |
| `POST /api/templates/{id}/scan` | 扫描标签 / 占位符（docx 完整扫描，html/pptx 占位符扫描） |
| `GET /api/templates/{id}/download` | 下载模板原文件 |
| `GET /api/dashboards` | 看板列表（名称、画布数、卡片数） |
| `POST /api/dashboards` | 新增或保存看板（含全部画布与卡片） |
| `GET /api/dashboards/{id}` | 读取看板定义 |
| `DELETE /api/dashboards/{id}` | 删除看板 |
| `GET /api/dashboards/{id}/data` | 计算指定画布的卡片数据（无需保存） |
| `POST /api/dashboards/data` | 按草稿定义计算卡片数据（设计器实时预览） |
| `POST /api/dashboard-images` | 上传看板图片（PNG / JPG / GIF / WEBP，≤ 12 MB） |
| `GET /api/images/{name}` | 读取看板图片 |
| `GET /api/dashboards/{id}/export` | 导出看板：`format=html`（可 `all=1`）或 `format=pdf`（单画布） |
| `POST /api/jobs` | 提交渲染任务（docx / pdf / html / pptx），可带 `period`、`comparePrevId`、`compareYoyId` |
| `GET /api/jobs/{id}` | 查询任务状态、签名下载地址、报告期与实际对比的快照 |
| `GET /api/jobs` | 最近任务 |
| `GET /api/snapshots` | 快照清单（可按 `templateId` 过滤），用于选择对比对象 |
| `GET /api/files/{token}` | 签名下载（无需登录，链接过期即失效） |
| `GET /api/reports` | 最近生成的文件（带签名地址） |
| `GET /api/health` | 健康检查（无需鉴权）：存储后端与各表行数、渲染队列深度（`queued` / `running` / `oldestQueuedSeconds`）、PDF 转换器状态 |
| `GET /api/admin/users` | 平台用户列表（需平台管理员或 `X-Admin-Token`） |
| `POST /api/admin/users/{id}/disable` \| `enable` | 禁用 / 启用账号 |
| `POST /api/admin/users/{id}/reset-password` | 重置密码（可生成临时密码） |
| `GET/POST /api/admin/tenants` | 租户列表 / 创建（`ownerEmail` 可指定一个已注册账号作为所有者） |
| `POST /api/admin/tenants/{id}/rotate-key` | 轮换租户 Key |
| `POST /api/admin/tenants/{id}/disable` \| `enable` | 停用 / 启用租户 |

`POST /api/jobs` 示例：

```json
{
  "templateId": "tpl_inspection",
  "params": {
    "reportNo": "EPRI-2026-001",
    "period": "2026年1月—10月"
  },
  "formats": ["docx", "pdf"],
  "fileName": "设备巡检报告"
}
```

```jsonc
// 202 Accepted
{ "id": "job_9f2c...", "status": "queued", "files": { "docx": null, "pdf": null } }

// GET /api/jobs/{id} 完成后
{
  "id": "job_9f2c...",
  "status": "succeeded",
  "warnings": [],
  "durationMs": 7389,
  "files": {
    "docx": "/api/files/…",
    "pdf": "/api/files/…"
  },
  "urlsExpireInMinutes": 60
}
```

## 看板

看板是自由画布：在画布上放置卡片、拖拽调整位置与大小，支持多画布并通过卡片点击跳转，可导出离线 HTML（`all=1` 导出全部画布）或 PDF。

卡片类型：数字（标量度量值）、图表（序列度量值或表格）、表格、文本、图片、参数输入。

### 图表类型

| 类型 | `chartType` | 数据来源 |
| --- | --- | --- |
| 柱状图 / 横向柱状图 | `bar` / `barh` | 序列度量值（分组字段），或表格的分类列 + 数值列 |
| 折线图 / 面积图 | `line` / `area` | 同上 |
| 饼图 / 环形图 | `pie` / `donut` | 同上 |
| 散点图 / 气泡图 | `scatter` / `bubble` | 表格：X / Y 列（气泡再加"大小"列） |
| 瀑布图 | `waterfall` | 序列度量值 / 表格，每个值作为**增减量**累计 |
| 漏斗图 | `funnel` | 序列度量值 / 表格，宽度按数值占比 |
| 仪表盘 | `gauge` | 序列度量值 / 表格，取**第一个值**，量程自动取整（1/2/5×10ⁿ） |
| 矩形树图 | `treemap` | 序列度量值 / 表格，面积按数值占比 |
| 热力图 | `heatmap` | **表格**：分类列（横轴）+ 行 / 系列列（纵轴）+ 数值列 |

**柱状图 / 折线图 / 饼图**在属性面板里可以切换数据来源：选「度量值」用分组序列，选「表格」则从表格取一列分类、一列数值。不选列时自动取表格的第一个文本列作分类、第一个数值列作数值（分组汇总表的"分组列"也会出现在下拉里）。数值列必须是数字类型，表格没有数值列时会直接报错；最多绘制 200 个点，数值标签默认用该列的格式。

**散点图与气泡图**只能从表格取数：选表格后再选 X、Y（数值）列、标签列；气泡图可再选"气泡大小"列。不选时自动取表格的前两个数值列，气泡取不到第三个数值列就固定半径。最多绘制 600 个点。

**瀑布图**把每个值当成增减量：上升用卡片颜色、下降用红色，虚线连接相邻柱子，悬浮提示给出「增量 → 累计」。**漏斗图**按数值占比收窄，悬浮提示给出百分比。**仪表盘**只画第一个值，表盘上限取「1/2/5×10ⁿ」的整值（至少 100），两侧标注 0 和上限。**矩形树图**按面积占比递归二分排版，块足够大时显示分类与数值。

新增的四种图表在页面和导出的 HTML / PDF 中**由同一套逻辑绘制**，外观一致（不依赖浏览器端图表库，内网离线环境也能正常导出）。

**表格卡片的列宽与冻结列**：表格定义里每列可以填「列宽(px)」，看板表格卡片按它渲染；卡片属性里可以设置「冻结前几列」，
宽表横向滚动时前 N 列保持可见（HTML 导出同样生效）。

**热力图**需要表格里的三列：分类列（横轴）、行 / 系列列（纵轴）和数值列。同一组「行 × 列」的多行会**求和**；没有数据的组合也会画出最浅的格子，便于一眼看出缺口。颜色深浅按数值相对最大值映射（越深越大）。

### 图表联动（交叉筛选）

在预览/设计模式下点击图表的柱子、扇区、漏斗层或热力图格子，会把该分类作为**交叉筛选**应用到同画布的其它卡片：

- 被点击的卡片保持完整数据（选中项一直看得到），其它卡片按该分类收窄；
- 明细表 / 表格驱动的图表：按列名匹配后过滤行，**汇总行会被去掉**（合计不再成立）；
- 分组序列度量：分组字段与所点字段一致时，序列只保留该分类；
- 再次点击同一分类，或点顶部筛选标签的 ×，即取消筛选；
- 请求带上 `crossCardId` / `crossField` / `crossValue`（GET 为 `xfCard` / `xfField` / `xfValue`），后端在求值时应用；
- **数字卡片也能联动**：在卡片属性的「响应联动字段」里选一个列（来自该指标的数据源），
  点击其它图表上该列的分类时，这张数字卡就只统计该分类；不填则始终显示全量。
- **多选**：按住 Ctrl / ⌘ 点击可增减分类（取并集），再普通点击同一项或点 × 清空；
- **跨画布保留**：切换画布后筛选依然生效，来源卡片不在当前画布时标签上会标「来自其它画布」。

### 文本占位符

文本卡片里可以写 `{{key}}`，然后在属性面板里为每个 key 绑定一个**标量**度量值（可单独设置格式、前缀、后缀）：

```
本期共送检 {{total}} 台，合格率 {{rate}}
```

- key 允许字母、数字、下划线、点、短横线（1–40 位），最多 30 个；重复或非法的 key 在保存时被丢弃。
- 度量值取不到时渲染为 `—`，不会让整张卡片报错。

### 外观

每张卡片可调：背景色、**透明背景**（`transparent=true`，透出画布背景，阴影同时关闭）、边框色、圆角、阴影、**内边距**（`padding`，0–64 px）。这些设置同样作用于导出的 HTML / PDF。

## 多租户与部署形态

- **租户**：每个租户有独立的数据目录 `data/tenants/{tenantId}/`、独立的 API Key 和独立的内存 store；租户之间看不到彼此的数据源、模板和报告。
- **账号**：平台用户（邮箱 + 密码，PBKDF2 哈希）默认保存在 `data/system/platform-users.json`（可切换到 PostgreSQL，见「存储后端」）；第一个注册的账号为 `PlatformAdmin`，可管理用户与租户。控制台用账号登录，程序化调用用 API Key。
- **API Key**：`rsk_` 开头，只保存加盐哈希。首次启动会创建 `default` 租户，并把明文 Key 写入 `data/system/bootstrap.api-key`，也打印在控制台。
- **管理接口**：`Auth:AdminToken` 或平台管理员 Cookie 均可调用；未配置令牌时只能用管理员账号访问。创建租户时明文 Key 只返回一次。
- **迁移**：首次以多租户模式启动时，若发现旧的 `data/datasources.json`，会自动创建 `default` 租户并把旧数据、模板、上传和报告复制进去（原文件保留）。
- **异步渲染**：`POST /api/jobs` 入队，后台 worker 渲染，支持 `docx / pdf / html / pptx`；PDF 转换串行执行（Word 或 LibreOffice）。
- **签名下载**：文件的 URL 带 HMAC 签名和过期时间（`Files:UrlTtlMinutes`，默认 60 分钟），不能猜测或长期分享。
- **限流**：每租户每分钟 300 次请求、30 个渲染任务（`Limits:*`）。
- **保留策略**：每小时清理一次超过 `Retention:ReportDays`（30）的报告、`Retention:UploadDays`（7）的上传、`Retention:TempHours`（24）的临时文件与旧任务记录。
- **上传文件不会被误删**：上传的 xlsx / sqlite 是数据源的输入文件，只要还被 `datasources.json` 里的 `filePath`、`extraFiles` 或 SQLite 连接字符串引用，无论多旧都会保留；只清理没有任何数据源引用的孤儿上传。
- **上传校验**：xlsx / xlsm / docx / pptx 校验 zip 文件头，SQLite 校验数据库文件头，避免把任意文件当数据或模板处理。

```jsonc
// appsettings.json
{
  "Auth": { "AdminToken": "" },
  "Signing": { "Secret": "" },          // 留空则在 data/system/signing.key 自动生成
  "Storage": {                          // 存储后端，详见「存储后端」
    "Provider": "json",                 // json | postgres
    "RefreshSeconds": 15,               // 多实例：租户/账号/定义缓存刷新间隔
    "QueuePollMs": 500,                 // 多实例：渲染队列轮询间隔
    "Postgres": { "ConnectionString": "", "AutoMigrate": true }
  },
  "Files": { "UrlTtlMinutes": 60 },
  "Limits": { "RequestsPerMinute": 300, "JobsPerMinute": 30 },
  "Queue": { "Enabled": true, "CheckSeconds": 60, "AlertQueued": 20, "AlertOldestSeconds": 600 },
  "Shutdown": { "JobGraceSeconds": 25 },
  "Retention": { "ReportDays": 30, "UploadDays": 7, "JobDays": 30, "TempHours": 24 }
}
```

## 存储后端（JSON / PostgreSQL）

租户元数据——租户、API Key 哈希、成员关系、平台账号——以及**五类定义**（数据源 / 度量值 / 表格 / 模板 / 看板）有两种后端，由 `Storage:Provider` 选择：

| 后端 | 适用场景 | 数据位置 |
| --- | --- | --- |
| `json`（默认） | 单实例、本地开发 | `data/system/*.json` 与 `data/tenants/{id}/data/*.json`，整文件读写 |
| `postgres` | 多实例 / 生产 | PostgreSQL 行级读写，实例之间实时共享 |

表结构在启动时幂等创建（用 `pg_advisory_xact_lock` 串行化，两个实例同时启动不会打架）：

| 表 | 内容 |
| --- | --- |
| `tenant` | 租户、API Key 哈希 / 盐 / 前缀、创建时间、禁用状态、任务保留数 |
| `tenant_member` | 租户成员与角色（Owner / Member） |
| `platform_user` | 平台账号；PBKDF2 哈希原样保存，与 JSON 后端完全兼容 |
| `definition` | 五类定义：`(tenant_id, kind, id)` 主键，`version` 乐观锁，文档放 `body jsonb`，`project` / `name` 提出来做索引 |
| `render_job` | 渲染任务：`status` / `created_at` / `started_at` / `finished_at` / `claimed_by` 提成列（队列要按状态索引与抢占，`claimed_by` 记录是哪个实例抢到的），整个任务放 `body jsonb` |
| `snapshot` | 报表快照：期次（`period_key` / `period_start` / `period_end` / `granularity`）成列，gzip 后的快照 JSON 放 `payload bytea`（与文件后端的字节完全一致） |

### 多实例渲染队列

`Storage:Provider=postgres` 时队列就是 `render_job` 表，worker 用
`SELECT ... FOR UPDATE SKIP LOCKED` 抢占任务：

```sql
with next as (
    select tenant_id, id from render_job
    where status = 'queued'
    order by created_at
    for update skip locked
    limit 1
)
update render_job as job set status = 'running', started_at = now()
from next where job.tenant_id = next.tenant_id and job.id = next.id
returning job.tenant_id, job.id;
```

- **不会重复渲染**：两个实例同时轮询，只会有一个抢到同一行（另一个直接跳过，去抢下一行）。
- **不会丢任务**：渲染中的实例崩溃时，任务停在 `running`；实例启动时会把超过 30 分钟仍在 `running` 的任务重新排队。
- `status` / 时间戳以列为准，`body` 里的副本只是任务快照——一个实例抢占后，另一个实例立刻读到 `running`。
- 轮询间隔 `Storage:QueuePollMs`（默认 500 ms）；单实例用 `json` 时仍是进程内 Channel，零延迟。
- `claimed_by` 记录抢占的实例（`机器名/进程号`），任务详情里以 `claimedBy` 返回；启动日志也会打印 `Render worker <id> is claiming jobs from the shared queue`。
- `/api/health` 的 `queue` 字段给出 `queued` / `running` / `oldestQueuedSeconds`，并带 `workerId`，可直接接监控。
- **内置队列告警**：`QueueMonitorService` 按 `Queue:CheckSeconds` 检查，超过 `Queue:AlertQueued`（默认 20）或最老任务等待超过 `Queue:AlertOldestSeconds`（默认 600 秒）时打一条 `Warning`，恢复时打一条 `Information`（边沿触发，不会刷屏）。阈值设 0 即关闭。
- **优雅停机**：收到停止信号后不再抢新任务；正在渲染的任务还有 `Shutdown:JobGraceSeconds`（默认 25 秒）完成，超时才取消。被强杀时任务停在 `running`，下次启动会把超过 30 分钟仍在 `running` 的任务重新排队。
- PDF 转换仍在每个进程内串行；多实例时每个进程各有一个转换器。

### 并发写入（乐观锁）

每个定义都带 `version`（新建为 1，每次保存 +1）。管理台的读写流程天然是「读出来 → 改 → 整个对象回传」，所以版本号会自动带上：

```jsonc
// POST /api/metrics 的请求体（version 可以省略）
{ "id": "m_rate", "name": "合格率", "version": 3, ... }

// 200：version 变成 4
// 409：有人在你之前保存过
{ "error": "「m_rate」已被其他人修改（当前版本 4），请刷新后重试。",
  "kind": "Metric", "id": "m_rate", "currentVersion": 4 }
```

- `version` 为 **0 或省略**时保持旧语义（直接覆盖），所以升级前的老前端不会被破坏；管理台如果没把 version 带回来，就等于放弃并发保护。
- 冲突时后端**不写入**，客户端应重新加载该定义后再改。
- 同一份判断在 JSON 后端也生效（版本写在 JSON 对象里），所以两种后端行为一致，切回来不会突然"能覆盖了"。

### 从 JSON 迁移到 PostgreSQL

```powershell
# 建库 + 建表 + 迁移 data/system 下的租户与账号、data/tenants/*/data 下的五类定义、任务历史与快照（幂等，可重复执行）
dotnet run --project tools\StorageMigrate -- --data data `
  --connection "Host=127.0.0.1;Port=5432;Database=report_studio;Username=postgres;Password=***" --create-db

# 只检查连接与各表行数
dotnet run --project tools\StorageMigrate -- --check --connection "..."

# 运维：执行一条 SQL
dotnet run --project tools\StorageMigrate -- --exec "delete from platform_user where email = 'x@y'" --connection "..."
```

迁移后把 `Storage:Provider` 改成 `postgres`，或直接用环境变量：`Storage__Provider=postgres`、`Storage__Postgres__ConnectionString=...`。JSON 文件不会被删除，回退只需把 Provider 改回 `json`。已有的 API Key 保持有效（迁移的是哈希，不是明文密钥）。

> 迁移工具是 upsert：切到 `postgres` 之后**不要再反复执行**，否则会用 JSON 里的旧值覆盖数据库里的新值（包括把 version 打回去）。

#### 切换检查清单

1. **停应用**，把整个 `data/` 备份到仓库外（例：`D:\reportstudio-backups\data-<时间戳>`）。切过去之后 JSON 不再更新，回退只能靠这份备份。
2. 执行上面的迁移命令。确认输出里的行数与 JSON 对得上；`projects.json` 也会一起迁移（`definition.kind = 'Project'`）。
3. 用环境变量切换（推荐，避免把密码写进仓库）：
   ```powershell
   [Environment]::SetEnvironmentVariable('Storage__Provider','postgres','User')
   [Environment]::SetEnvironmentVariable('Storage__Postgres__ConnectionString',
     'Host=localhost;Port=5432;Database=report_studio;Username=postgres;Password=***','User')
   ```
   `setx` / `SetEnvironmentVariable` 只影响**之后启动**的进程，所以需要重启 VS / 终端（已经有环境变量的进程不会更新）。
4. 重启应用，`GET /api/health` 应返回 `storage=postgres`；再核对 `/api/state`（各类定义数量、`projects`）、`/api/dashboards`、数据源预览与切换前一致。
5. 做一次写操作（新建/修改一个定义），确认 `data/tenants/*/data/*.json` 的修改时间**不再变化**——写入已经走数据库。
6. 回退：停应用 → 去掉 `Storage__Provider`（或改回 `json`）→ 恢复备份的 `data/`。切换后的新改动不会自动回写 JSON。

### 文件（Blob）层

模板、报告、看板图片、上传的数据文件统一走 `IBlobStore`（[Blobs.cs](src/ReportStudio.Core/Storage/Blobs.cs)）：

| 区域 | 内容 | 当前实现 |
| --- | --- | --- |
| `Template` | 上传的 docx / html / pptx 模板 | 租户目录 `templates/` |
| `Report` | 生成的 docx / pdf / html / pptx | 租户目录 `reports/` |
| `Image` | 看板卡片图片 | 租户目录 `images/` |
| `Upload` | 上传的 xlsx / sqlite | 租户目录 `uploads/` |
| `Temp` | PDF 转换用的临时 docx 等渲染草稿 | 租户目录 `tmp/`（本机临时目录，不跨节点共享） |

- 读写、列举、删除、存在性、大小/时间都走这个接口；下载（含签名链接）通过 `OpenRead` 流式返回，不再直接拼路径。
- 名字必须是纯文件名（拒绝 `../` 与路径分隔符），租户隔离由租户路径保证。
- `LocalPath()` 留给必须吃真实文件的组件（Word COM、ClosedXML、OpenXml）。**这是换成对象存储前要还的技术债**：这些组件需要改成"租约/临时文件"模式。
- **数据源文件**（`datasources.json` 里的 `filePath` / `extraFiles` / SQLite 连接串）走 `IDataFileStore`：`Exists / LastWriteTime / Size / Lease`。读取（xlsx 解析、SQLite 打开、字段探测）都用 `Lease(reference)` 拿到的路径，读完整释放——本地实现直接给真实路径，换成对象存储后同一接口可以"下载到临时文件、用完删除"，读取代码不用改。
- 清理（`CleanupService` + `RetentionPolicy`）也改成走 blob：`List` → 按时间判断 → `Delete`；被数据源引用的上传文件按名字保护，临时目录单独按目录清理。

### 多实例的边界（重要）

- **已经共享**：租户、API Key、成员关系、平台账号、五类定义、**渲染任务与快照**。实例 A 上注册账号、改数据源、提交任务或生成快照，实例 B 立刻可见（定义/账号缓存按 `Storage:RefreshSeconds` 刷新；任务与快照按需查库）。同一份定义被两个实例同时保存时，后到的那个拿到 409；同一个任务只会被一个实例渲染。
- **尚未共享**：文件本体（`uploads/`、`templates/`、`reports/`、`images/`）。它们已经收敛到 `IBlobStore` + `IDataFileStore`，但实现仍是本地目录——多实例部署要求这些目录位于**共享存储**并挂载到同一个 `DataDir`，否则 A 上传的模板 B 渲染时找不到。
- 因此 `postgres` 后端现在解决的是「**元数据 + 任务 + 快照**在多个节点间一致、任务不会重复也不会丢」；文件层是最后一块（见“后续” stage 4）。
- 测试：设置 `RS_TEST_PG=<连接串>`（建议指向独立库，例如 `report_studio_tests`）时，`dotnet test` 会额外运行 PostgreSQL 仓储、定义、任务、队列与快照测试；不设置时这些用例自动跳过，其余测试不依赖数据库。

## 示例数据

首次启动会生成：

- `samples/巡检明细.xlsx`：186 行巡检记录，8 个字段，2026-01 至 2026-10。
- 12 个示例度量值：总数、合格数、不合格数、复检数、合格率、缺陷总数、平均缺陷数、月度送检量、结论分布、站点分布、月度缺陷数、不合格设备清单。
- 1 个示例表格 `tbl_station`：按站点汇总送检数、合格数、不合格数、缺陷数与合格率，演示列条件与表达式列。
- 1 个 SQL 示例表格 `tbl_monthly_sql`：直接写 SQL 生成月度送检量与缺陷数。
- `samples/巡检报告模板.docx`：封面指标、明细表格、月度柱状图、结论饼图、站点柱状图。

如果修改了示例模板生成逻辑，可以重新生成模板：

```powershell
# 需要安装 Microsoft Word
dotnet run --project tools\TemplateSeed -- "samples\巡检报告模板.docx"
```

生成后删除 `data/templates.json` 与 `data/templates/` 下的旧模板，重启服务即可重新登记示例模板。

## 部署说明

- **PDF 输出**优先使用本机 Microsoft Word（Windows COM）；没有 Word 时自动改用 LibreOffice headless（`soffice --convert-to pdf`，Windows / Linux / macOS 均可用）。两者都没有时才无法生成 PDF，其它功能不受影响。
- Word COM 只能在 Windows 上使用，且需要可交互的桌面会话/用户配置。作为 Windows 服务部署时，必须为服务账号准备 Word 的桌面配置文件，否则 COM 调用可能失败；生产环境建议把 PDF 转换拆到独立的工作站/容器外服务。
- PDF 转换按进程串行执行（Word 或 LibreOffice 二选一），避免多个任务同时驱动同一个转换器；LibreOffice 每次使用独立的临时用户配置，互不干扰。
- **看板 PDF** 由 headless Chromium / Edge / Chrome 生成（保证 SVG 图表与绝对定位布局）；找不到时可用 `Pdf:ChromiumPath` 指定，或先导出 HTML。Windows 一般自带 Edge，Linux 可安装 `chromium`。
- Word 优先级最高；如果 Word 存在但转换失败（COM 忙、权限、文档损坏以外的问题），会自动再用 LibreOffice 兜底一次，两者都失败时才把两个错误一起返回。
- `data` 目录默认为项目根目录下的 `data`（`appsettings.json` 中的 `DataDir` 为相对路径 `../../data`，相对于 Web 项目目录）。部署时建议改为绝对路径或挂载持久化磁盘；**必须备份 `data/system/`（租户表、签名密钥）与各租户目录**。
- 上传限制为 64 MB；如需调整，修改 `Program.cs` 中的 `MultipartBodyLengthLimit` 与 Kestrel 的 `MaxRequestBodySize`。
- 对外部署时请在反向代理层终止 TLS，并设置 `Auth__AdminToken`；管理接口不要直接暴露给终端用户。
- 本机没有 .NET 9 运行时也能运行，是因为 `Directory.Build.props` 中设置了 `RollForward=LatestMajor`。如果部署环境只允许固定运行时，请安装 .NET 9 运行时并移除该设置。

### Linux 部署

后端是跨平台的（`net9.0`）：DOCX / HTML / PPTX 渲染、Excel 与数据库数据源、DuckDB、SQLite、MySQL、快照与对比都能在 Linux 上运行。**PDF 需要 LibreOffice**（或把转换放到 Windows 节点），装好后无需改代码。

```bash
# 1. 构建前端（产物直接写进 wwwroot）
cd frontend && yarn install --frozen-lockfile && yarn build && cd ..

# 2. 发布后端（需要目标机装 .NET 9 运行时；去掉 --self-contained false 可做自包含）
dotnet publish src/ReportStudio.Web -c Release -r linux-x64 --self-contained false -o /opt/reportstudio
```

systemd 示例：

```ini
[Unit]
Description=ReportStudio
After=network.target

[Service]
WorkingDirectory=/opt/reportstudio
ExecStart=/usr/bin/dotnet /opt/reportstudio/ReportStudio.Web.dll
Environment=ASPNETCORE_URLS=http://127.0.0.1:5080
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

注意事项：

- `DataDir` 必须显式设为绝对路径（默认值 `../../data` 是相对项目目录的），并保证运行账号可读写；`data/system/` 里是租户表和签名密钥，必须备份。
- 时区建议设为 `TZ=Asia/Shanghai`，否则报告里的“生成时间”和快照时间会是 UTC。
- 从 Windows 迁移 `data/` 时：数据源文件路径现在同时接受 `\` 和 `/`，新写入的相对路径统一用 `/`；上传的 xlsx 文件本身要一起复制到对应租户的 `data/uploads/` 下。
- 如果前端由 Nginx 直接托管静态文件（而不是把 `/` 也反代给后端），`location /` 必须写 `try_files $uri $uri/ /index.html;`，否则直接访问或刷新 `/login`、`/generate` 等 SPA 路由会返回 Nginx 404。
- 代理 `/api` 时要保留前缀：用 `proxy_pass http://127.0.0.1:5080;`。写成 `proxy_pass http://127.0.0.1:5080/api/;` 会让后端收到 `/api/api/...`，`/api/auth/*` 也会被租户鉴权中间件拦成 401（返回体是「缺少或无效的 API Key」）。
- 仍然**只支持单实例部署**（JSON 文件 + 进程内缓存），多实例需要先改存储。
- **PDF**：报告 PDF 安装 LibreOffice 即可生成：`sudo apt install libreoffice-writer`（Debian/Ubuntu）或 `sudo dnf install libreoffice-writer`（RHEL 系）。看板 PDF 另需 Chromium：`sudo apt install chromium`（或配置 `Pdf__ChromiumPath`）。装好后 `/api/health` 里的 `pdf` / `libreOffice` 会变为 `true`；若 `soffice` 不在 PATH，设置 `Pdf__LibreOfficePath=/usr/lib/libreoffice/program/soffice`。两者都没有时 `pdf` 为 `false`，PDF 任务会提示改用 DOCX。
- 转换器配置（`appsettings.json`，可用环境变量覆盖，例如 `Pdf__LibreOfficePath`）：

  ```jsonc
  "Pdf": {
    "LibreOfficePath": "",   // 留空 = 自动从 PATH / 常见安装目录查找
    "ChromiumPath": "",      // 看板 PDF 用；留空自动查找 Edge / Chrome / Chromium
    "TimeoutSeconds": 120    // 单次转换超时
  }
  ```

## 已知限制

- 表格循环按行展开，暂不支持嵌套循环、跨行合并模板和条件隐藏行。
- 图表只替换数据，不改变图表类型；分类数量大幅变化时，Word 会按新的数据范围重绘。
- 图表内嵌工作簿通过 ClosedXML 更新，极少数复杂工作簿（宏、外部链接、特殊格式）可能只更新缓存值，界面会在警告中提示。
- 模板标签必须写在普通段落或表格单元格中，暂不支持文本框、页眉图片或内容控件内的标签。
- 多级表头把每一列的各层表头文本用“·”拼接；表头行里的合并单元格只保留在左上角那一列，横向合并的上级标题不会自动填到右侧列。
- 数据源每次渲染按文件修改时间缓存，修改 xlsx 后会自动重新读取。
- 数据库数据源会把查询结果读入内存，超大表建议设置“读取行数上限”或在 SQL 中先过滤；连接字符串以明文保存在租户配置中，请使用只读数据库账号。
- **HTML 模板**是占位符级渲染：只替换 `{{params.*}}` / `{{metric.*}}` / `{{table.*}}`，不支持条件、循环和模板继承；`{{params.*}}` 不做 HTML 转义，请从可信来源填写参数。
- **PPTX 模板**目前是 MVP：只输出 PPTX；序列表格最多 50 行，文本摘要最多 20 项；表格样式约定依赖名为 `table_style` 的示例表格。
- 默认 `json` 后端仍是每个租户一份 JSON 文件 + 进程内缓存，**只支持单实例部署**；`Storage:Provider=postgres` 可把租户、账号、五类定义、渲染任务与快照放到共享数据库（任务用 `SKIP LOCKED` 抢占），但模板 / 上传 / 产出文件仍在本地磁盘——多实例需要共享存储，见 stage 4（“后续”）。
- PDF 转换串行执行（Word 或 LibreOffice），吞吐有限；高并发建议使用独立转换节点或 Aspose.Words。

## 后续（服务化路线）

已完成：租户隔离、平台用户登录、API Key、异步渲染任务（docx/pdf/html/pptx）、签名下载、限流、保留清理、上传内容校验、数据库数据源、**可切换存储后端（租户 / 账号 / 五类定义 / 渲染任务 / 快照可落 PostgreSQL；定义带乐观锁，任务用 `SKIP LOCKED` 抢占）**、**文件层收敛到 `IBlobStore`（模板 / 报告 / 图片 / 上传）**；stage 1–4。

建议的下一步：

1. **对象存储**（暂缓，等真实 endpoint）：实现 `S3BlobStore` + `S3DataFileStore`（租约 = 下载到临时文件，签名下载换成预签名 URL）。接口、租约语义、清理与告警都已就位；`IBlobStore.LocalPath()` 仍是 Word COM / ClosedXML / OpenXml 唯一需要的本地能力，接 S3 时把它换成租约路径即可。
2. **身份**：邮件验证、SSO、租户内更细粒度权限（当前为 Owner / Member 两级，注册自动建租户）。
3. **渲染引擎**：已支持 LibreOffice 单机兜底；下一步做转换池 / 水平扩展（可用 `FOR UPDATE SKIP LOCKED` 让多个 worker 抢任务），或接入 Aspose.Words。
4. **计费**：按任务/页数计量、配额与套餐、发票。
5. **数据接入**：对象存储、定时快照、增量同步。
6. **模板治理**：版本历史、发布/回滚、审核流（`definition.version` 已是基础）。
7. **可观测性**：OpenTelemetry trace（请求 → 任务 → 渲染）、失败率与队列深度告警。

## 测试

```powershell
dotnet test
```

测试项目 `tests/ReportStudio.Tests` 使用 xUnit，全部在临时目录中构造数据，不依赖 `data/` 或示例文件，也不依赖 Microsoft Word。

覆盖范围：数值/日期格式化（含 Excel 图表格式代码转换）、派生表达式、标签跨 run 替换、xlsx 读取（多级表头、合并单元格、合计行、类型覆盖）、**多文件合并**（列对齐、缺失列、类型冲突、来源列）、SQLite 数据库数据源、度量值计算（过滤、分组、派生、参数、循环引用、SQL 标量/序列）、表格构建（明细筛选、排序、行数上限、分组聚合、列条件、表达式列、多表关联、SQL 表及校验）、SQL 守卫与参数替换、docx 渲染（行内标签、表格展开、表格定义渲染、警告）、原生图表数据与格式更新、HTML 模板渲染（参数/度量/表格/转义）、PPTX 渲染（文本占位、表格形状、图表序列）、**看板**（卡片数据计算、格式覆盖、HTML/SVG 导出），以及租户隔离（密钥、迁移、路径越界）与签名下载（过期、篡改）、保留清理（孤儿上传被删除，被数据源引用的上传保留）、**存储与文件层**（JSON 版本化写入与 409 冲突；PostgreSQL 租户 / 账号 / 定义 / 任务 / 快照仓储、队列抢占与陈旧任务回收；`IBlobStore` 的写读/列举/删除与文件名校验、`IDataFileStore` 的租约语义（含"下载到临时文件"模拟后端）、队列告警阈值规则；设置 `RS_TEST_PG` 时运行 PostgreSQL 部分）。

## 开发命令

```powershell
# 构建
dotnet build

# 测试
dotnet test

# 运行 Web
dotnet run --project src\ReportStudio.Web

# 生成示例模板（需要 Word）
dotnet run --project tools\TemplateSeed -- "samples\巡检报告模板.docx"

# 租户元数据迁移到 PostgreSQL（详见「存储后端」）
dotnet run --project tools\StorageMigrate -- --data data --connection "Host=127.0.0.1;Port=5432;Database=report_studio;Username=postgres;Password=***" --create-db

# 前端开发（Vite，默认代理到 http://localhost:5188）
cd frontend
yarn install --frozen-lockfile   # 或 npm install
yarn dev                         # 或 npm run dev

# 构建前端并输出到 src\ReportStudio.Web\wwwroot（会清空旧产物）
yarn build                       # 或 npm run build
```

> `wwwroot` 是随仓库提交的构建产物，后端直接托管它（`UseStaticFiles`）。改过 `frontend/` 之后必须重新构建并把 `wwwroot` 一起提交，只提交 `.vue`/`.ts` 源码不会改变运行时界面。运行 `yarn build` 前请确认没有第二个人正在改前端，因为它会先清空整个输出目录。

前端工具链的两个坑：

- 如果 `yarn dev` / `yarn build` 报 `Cannot find module ...\node_modules\vite\bin\vite.js`（或 `vue-tsc\bin\vue-tsc.js`），说明 `node_modules` 是从别处拷来的、丢了各依赖包的 `bin/` 目录。`yarn install --frozen-lockfile` 会认为"已是最新"而不修复，执行 **`yarn install --force`** 即可（本仓库已用该命令修复过一次）。
- `vite` 默认绑定 `localhost`（本机解析为 IPv6 `::1`），用 <http://localhost:5173> 访问；想用 `127.0.0.1` 访问需加参数：`yarn dev --host 127.0.0.1`。
