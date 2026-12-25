# ReportStudio 企业版（enterprise 分支）部署说明

仓库用两个分支区分发行形态：

| 分支 | 定位 | 特点 |
| --- | --- | --- |
| `personal`（与 `main` 同基线） | 个人版 / 单实例 | 现有版本，默认 JSON 存储，本地文件，部署最简单 |
| `enterprise` | 企业版 / 多实例 | PostgreSQL 元数据 + 共享文件目录 + 共享 DataProtection 密钥 + 按用户限流 + 后台单例选主 + 重请求并发隔离 |

个人版与 `enterprise` 共享同一套报表引擎与功能代码；企业分支只增加部署架构相关的开关与行为。

## 企业版新增能力

### 1. 多实例与共享存储

- 元数据、账号、租户、定义、任务、快照、AI 历史使用 PostgreSQL（`Storage:Provider=postgres`）。
- 所有文件（上传、模板、报告、看板图片、Parquet 抽取、临时文件、DataProtection 密钥）都在 `DataDir` 下：

  ```text
  <DataDir>/system/...
  <DataDir>/tenants/<tenantId>/data/...
  ```

- 多实例部署时，把**同一个共享目录**挂载到所有实例的同一路径，并设置相同的 `DataDir`（例如 NFS / SMB / Azure Files / Amazon EFS）。
- 共享目录需支持原子 rename / 文件锁语义；不要在不同节点使用各自本地磁盘。
- 目前共享存储通过共享文件系统实现；对象存储（S3 / OSS / Azure Blob）`IBlobStore` / `IDataFileStore` 适配器仍是后续增强项，不能直接用本地 `DataDir` 代替。

示例环境变量：

```powershell
$env:Storage__Provider = 'postgres'
$env:Storage__Postgres__ConnectionString = 'Host=pg-host;Port=5432;Database=reportstudio;Username=reportstudio;Password=***'
$env:DataDir = '/mnt/reportstudio-shared'   # 所有节点必须指向同一共享挂载
$env:Storage__RefreshSeconds = '5'
```

说明：

- 定义写入有版本冲突检查；定义刷新为进程内缓存，默认每 15 秒从 PostgreSQL 重新加载（可用 `Storage:RefreshSeconds` 调整）。
- 跨实例修改可能在 0–15 秒内出现短暂的缓存延迟；写冲突返回 409，不会静默覆盖。
- 共享目录下 `system/dataprotection-keys` 用于 Cookie 密钥环，`enterprise` 分支已自动配置；升级后已有本地 Cookie 需要重新登录一次。
- 默认密钥环以 XML 文件保存且未配置额外加密器；生产环境必须限制共享目录权限/使用加密卷，或按 ASP.NET Core Data Protection 文档配置证书/外部密钥库加密。

### 2. 后台任务选主

- `LeaderElection` 使用 PostgreSQL 会话级 advisory lock（`pg_try_advisory_lock`），同一时刻只有一个实例获得租户级单例任务租约：
  - 定时任务（`ScheduleWorker`）
  - 告警（`AlertWorker`）
  - 清理（`CleanupService`）
  - 抽取预热（`ExtractPrewarmService`）
  - 队列监控（`QueueMonitorService`）
- 持有租约节点进程退出、连接断开或主库故障时，连接释放锁，其他节点几秒内接管。
- 以下后台任务**每个节点都会运行**：
  - `StorageRefreshService`（刷新本地缓存的租户/账号/定义）
  - `RenderWorker`（从 PostgreSQL 队列抢占任务；使用 `FOR UPDATE SKIP LOCKED`，任务只执行一次）
- JSON 单机模式下 `LeaderElection` 永远为真。

### 3. 按用户限流

`Limits` 节在 `enterprise` 分支中的默认口径：

| 配置 | 默认 | 维度 |
| --- | --- | --- |
| `Limits:RequestsPerMinute` | `300` | API 全局：每个登录用户（租户 + 用户 ID）；API Key 调用按租户共享桶 |
| `Limits:JobsPerMinute` | `30` | 每用户（API Key 按租户） |
| `Limits:AgentPerMinute` | `10` | 每用户（API Key 按租户） |

这避免了个人版“同一租户所有人共享 300 次/分钟”在集团多人场景下很快触发 429 的问题。生产环境建议同时在反向代理/API 网关按 IP/用户做外层限流。

### 4. 重任务隔离

- `Limits:HeavyConcurrentRequests`（默认 `4`，`0` 禁用）：限制每个实例上同时执行的重请求数量；
- `Limits:HeavyQueueSeconds`（默认 `15`）：重请求等待空位的秒数，超时返回 `429`；
- 受控路径：
  - 数据源预览 / 导出 / 数据库检测 / 连接测试
  - 表格测试 / 导出
  - 表格布局预览 / 导出
  - 看板数据与看板导出
  - AI 对话 `/api/agent/chat`
- 渲染生成任务继续通过独立任务队列与 `RenderWorker` 隔离；生产建议把 Worker / 调度节点与 API 节点分开，并让 Worker 节点不接收用户 HTTP 流量（或只挂内部健康检查）。
- 每个实例独立计数；多实例集群的总并发上限约为 `实例数 × Limits:HeavyConcurrentRequests`，进一步的总量控制由网关/负载均衡限流承担。

## 推荐部署拓扑

```text
LB / WAF / API Gateway（HTTPS、外层限流）
        │
   ┌────┴────────────┐
   │                 │
API 节点 A        API 节点 B ... N   （无状态；挂共享 DataDir）
   │                 │
   └────────┬────────┘
            │
    PostgreSQL（HA、备份）
            │
共享 DataDir：NFS / Azure Files / EFS / SMB
   上传 / 模板 / 报告 / 图片 / Parquet 抽取 / DataProtection keys

Worker 节点（可独立扩缩容，挂同一共享 DataDir）
   RenderWorker + ScheduleWorker/AlertWorker/Cleanup/ExtractPrewarm
   （LeaderElection 保证单例；RenderWorker 可多节点并发消费）
```

生产建议：

- API 与 Render/Worker 节点分担 CPU；PDF（LibreOffice/Chromium）与 DuckDB 重查询不要抢占 API 线程池
- `DuckDb:MemoryLimitMb`、`DuckDb:TempDirectory`（放在足够容量的本地临时盘或共享盘的节点本地临时目录）、`Extracts:MaxBytesPerTenant` 按容量配置
- PostgreSQL 应用库开启连接池/必要时 PgBouncer；源数据库（PostgreSQL/MySQL）使用只读副本
- 为 `DataDir` 共享存储监控延迟、容量与锁竞争；Parquet 抽取仍为节点共享目录，多节点并发生成同 key 的抽取可能重复计算，后续可加入分布式锁/对象存储

## 尚未包含在企业分支第一阶段的能力

- S3 / OSS / Azure Blob 对象存储适配器（目前共享文件系统方案）
- 全局（跨节点）重任务队列/分布式并发配额
- SSO（OIDC / SAML / LDAP）、MFA、细粒度资源 ACL、完整审计中心
- 分布式缓存/去重限流（当前限流与重任务并发统计为每进程内存）
- 高可用 PostgreSQL 编排、备份与灾备（由部署平台提供）
- 亿级明细拉取；请继续在源库/数仓侧聚合，ReportStudio 消费结果或 Parquet 抽取

## 个人版

个人版使用 `personal` 或 `main` 分支；默认 `Storage:Provider=json`，本地文件与单实例即可运行，不包含企业版的多实例限流/选主/重任务并发门控（这些配置在个人版仍按旧行为运行）。
