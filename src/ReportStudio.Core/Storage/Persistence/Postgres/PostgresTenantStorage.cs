using ReportStudio.Storage;
using ReportStudio.Storage.Persistence;
using ReportStudio.Tenancy;
using ReportStudio.Agent;

namespace ReportStudio.Storage.Persistence.Postgres;

/// <summary>
/// PostgreSQL-backed tenant stores. Definitions, job history and snapshots live in the
/// database (shared by every instance); templates, uploads, reports and images stay under
/// <c>data/tenants/{id}/</c>, which must be shared storage for a real multi-instance setup.
/// </summary>
public sealed class PostgresTenantStorage : ITenantStorage
{
    private readonly PostgresDatabase _db;
    private readonly string _dataRoot;

    public PostgresTenantStorage(PostgresDatabase db, string dataRoot)
    {
        _db = db;
        _dataRoot = Path.GetFullPath(dataRoot);
    }

    public ReportStore CreateStore(string tenantId) =>
        new(AppPaths.ForTenant(_dataRoot, tenantId), new PostgresDefinitionRepository(_db, tenantId));

    public JobStore CreateJobs(string tenantId) => new(new PostgresJobRepository(_db, tenantId));

    public SnapshotStore CreateSnapshots(string tenantId) => new(new PostgresSnapshotRepository(_db, tenantId));

    public MetricSnapshotStore CreateMetricSnapshots(string tenantId) =>
        new(new PostgresMetricSnapshotRepository(_db, tenantId));

    public IBlobStore CreateBlobs(string tenantId) => new FileBlobStore(AppPaths.ForTenant(_dataRoot, tenantId));

    public IDataFileStore CreateDataFiles(string tenantId) =>
        new LocalDataFileStore(AppPaths.ForTenant(_dataRoot, tenantId));

    public IAgentConversationStore CreateAgentConversations(string tenantId) =>
        new PostgresAgentConversationStore(_db, tenantId);

    public IAgentSkillStore CreateAgentSkills(string tenantId) =>
        new PostgresAgentSkillStore(_db, tenantId);
}
