using ReportStudio.Storage.Persistence;
using ReportStudio.Tenancy;
using ReportStudio.Agent;

namespace ReportStudio.Storage;

/// <summary>
/// Creates the three per-tenant stores. The backend decides where each one persists:
/// JSON files under <c>data/tenants/{id}/data</c> (default) or PostgreSQL rows.
/// Blobs (templates, uploads, reports, images) always stay on disk.
/// </summary>
public interface ITenantStorage
{
    ReportStore CreateStore(string tenantId);
    JobStore CreateJobs(string tenantId);
    SnapshotStore CreateSnapshots(string tenantId);
    MetricSnapshotStore CreateMetricSnapshots(string tenantId);

    /// <summary>Templates / reports / images / uploads. Always local files for now.</summary>
    IBlobStore CreateBlobs(string tenantId);

    /// <summary>Reads datasource input files (uploads, samples, database files).</summary>
    IDataFileStore CreateDataFiles(string tenantId);

    /// <summary>Per-account AI assistant conversation history for one tenant.</summary>
    IAgentConversationStore CreateAgentConversations(string tenantId);

    /// <summary>Workspace-configured AI skills (business terminology) for one tenant.</summary>
    IAgentSkillStore CreateAgentSkills(string tenantId);
}

/// <summary>Definitions, job history and snapshots as JSON files (single-instance default).</summary>
public sealed class JsonTenantStorage : ITenantStorage
{
    private readonly string _dataRoot;

    public JsonTenantStorage(string dataRoot) => _dataRoot = Path.GetFullPath(dataRoot);

    public ReportStore CreateStore(string tenantId) => new(AppPaths.ForTenant(_dataRoot, tenantId));

    public JobStore CreateJobs(string tenantId) => new(AppPaths.ForTenant(_dataRoot, tenantId).DataDir);

    public SnapshotStore CreateSnapshots(string tenantId) => new(AppPaths.ForTenant(_dataRoot, tenantId).DataDir);

    public MetricSnapshotStore CreateMetricSnapshots(string tenantId) =>
        new(AppPaths.ForTenant(_dataRoot, tenantId).DataDir);

    public IBlobStore CreateBlobs(string tenantId) => new FileBlobStore(AppPaths.ForTenant(_dataRoot, tenantId));

    public IDataFileStore CreateDataFiles(string tenantId) =>
        new LocalDataFileStore(AppPaths.ForTenant(_dataRoot, tenantId));

    public IAgentConversationStore CreateAgentConversations(string tenantId) =>
        new JsonAgentConversationStore(
            Path.Combine(AppPaths.ForTenant(_dataRoot, tenantId).DataDir, "agent", "history"));

    public IAgentSkillStore CreateAgentSkills(string tenantId) =>
        new JsonAgentSkillStore(Path.Combine(AppPaths.ForTenant(_dataRoot, tenantId).DataDir, "agent"));
}
