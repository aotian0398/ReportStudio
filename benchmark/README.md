# ReportStudio Benchmark

`tools/Benchmark` 是一个可重复运行的合成数据 benchmark：生成单文件 SQLite 订单表，验证 SQL 数据源下推、参数化指标聚合、报告设计器、复杂表格布局解析以及 HTML / Excel / Word 导出。

## 运行

在仓库根目录执行（Release，默认 200,000 行、3 次测量、1 次预热）：

```bash
dotnet run --project tools/Benchmark/ReportStudio.Benchmark.csproj -c Release -- \
  --rows 200000 --iterations 3 --warmup 1
```

常用选项：

| 参数 | 说明 |
| --- | --- |
| `--rows N` | 合成数据行数，默认 200000（100–5000000） |
| `--iterations N` | 每个场景测量次数（默认 3） |
| `--warmup N` | 预热次数（默认 1，避免首次 JIT / 驱动加载影响） |
| `--out DIR` | 输出目录，默认 `benchmark/out` |
| `--rebuild` | 强制重新生成 SQLite 数据文件 |
| `--generate-only` | 只生成测试数据，不跑 benchmark |

输出：

- `benchmark/out/sales_<rows>.sqlite`：可复用的合成数据文件（已在 `.gitignore` 中忽略）
- `benchmark/out/benchmark-<rows>.md` / `.json`：本机环境信息、结果表、下推 SQL 示例与正确性校验

默认数据文件会按行数复用；用 `--rebuild` 强制重建。建议使用同一台机器比较场景之间的相对差异。

## 合成数据

表 `sales_bench`（默认 200,000 行、约 34 MB SQLite）：

| 列 | 类型 | 说明 |
| --- | --- | --- |
| `id` | INTEGER | 主键 |
| `order_date` | TEXT | 2024-01-01 起 730 天内的日期 |
| `company` | TEXT | 24 家公司循环分布 |
| `region` | TEXT | 8 个大区 |
| `category` | TEXT | 10 个业务类别 |
| `product` | TEXT | 80 个产品 |
| `channel` | TEXT | 4 个渠道 |
| `status` | TEXT | 已完成 / 处理中 / 已取消 |
| `quantity` | REAL | 1–50 |
| `amount` / `cost` | REAL | 金额 / 成本 |
| `note` | TEXT | 备注 |

生成时使用固定随机种子 `20260101`，并在 `(company, order_date)`、`(region, category)`、`status` 上建立 SQLite 索引。数据只用于性能测试，不代表真实业务口径。

## 场景

| 编号 | 场景 | 验证点 |
| --- | --- | --- |
| ① | 全量读取数据源 | 无筛选的数据库全量读取基线 |
| ② | 行筛选下推 | `company = {{p:company}}` + `amount >= {{p:minAmount}}` 参数化 `WHERE` |
| ③ | 预聚合下推 | 数据库执行 `GROUP BY company, region, category`，只返回 1,920 行汇总 |
| ④ | 指标聚合下推 | 带参数筛选的 sum 指标由 SQLite 直接聚合 |
| ⑤ | 指标回退路径 | 全量读取后在 DuckDB 中过滤 + 聚合，与 ④ 对账 |
| ⑥ | 分组指标下推 | 按区域分组序列直接由 SQLite 聚合 |
| ⑦ | 报告设计器求值 + HTML | 指标卡 / 柱状图 / 参数指标卡求值并渲染离线 HTML |
| ⑧ | 中式复杂布局解析 | 多级表头合并、明细纵向合并、分组小计、合计、表尾 |
| ⑨ | 布局 HTML 渲染 | 渲染后的布局表格输出 |
| ⑩ | 布局导出 XLSX | 合并单元格、列宽、行高、样式 |
| ⑪ | 布局导出 DOCX | 合并表头、纵向合并、分组小计、合计、表尾 |

每个场景在计时前执行预热；计时时先触发 GC，再记录 `Stopwatch` 时间，输出中位数 / 最小 / 平均 / 最大。结果文件同时包含实际生成的下推 SQL 示例，便于检查参数是否已替换（不应残留 `{{p:...}}`）。

## 示例结果

[`RESULTS.md`](RESULTS.md) 是一次 200,000 行数据的样例运行（与机器 / CPU / 磁盘相关）。在该样例中：

- 参数化指标聚合下推相对全量回退约快一个数量级；
- 带参数行筛选只读取约 7,625 / 200,000 行；
- 1,920 行数据的复杂布局解析、HTML 渲染和 Excel / Word 导出均在毫秒到百毫秒级。

> 注意：这是单进程、本地 SQLite 的微基准，不是生产 SLA，也不等价于 MySQL / PostgreSQL 的网络和并发表现。它用于验证查询下推是否生效、参数是否正确替换，以及报告布局 / 导出链路的相对开销。
