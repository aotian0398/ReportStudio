using ReportStudio.Storage;
using ReportStudio.Tenancy;

namespace ReportStudio;

/// <summary>
/// Scoped per request (or per background job): binds the ambient tenant and exposes
/// its paths, store, job history and snapshots to the rest of the pipeline.
/// </summary>
public sealed class TenantContext
{
    private readonly TenantRegistry _registry;
    private AppPaths? _paths;
    private ReportStore? _store;
    private JobStore? _jobs;
    private SnapshotStore? _snapshots;
    private MetricSnapshotStore? _metricSnapshots;
    private IBlobStore? _blobs;

    public TenantContext(TenantRegistry registry) => _registry = registry;

    public Tenant? Tenant { get; private set; }

    public AppPaths Paths => _paths ?? throw new InvalidOperationException("租户上下文尚未绑定。");

    public ReportStore Store => _store ?? throw new InvalidOperationException("租户上下文尚未绑定。");

    public JobStore Jobs => _jobs ?? throw new InvalidOperationException("租户上下文尚未绑定。");

    public SnapshotStore Snapshots => _snapshots ?? throw new InvalidOperationException("租户上下文尚未绑定。");

    public MetricSnapshotStore MetricSnapshots => _metricSnapshots ?? throw new InvalidOperationException("租户上下文尚未绑定。");

    public IBlobStore Blobs => _blobs ?? throw new InvalidOperationException("租户上下文尚未绑定。");

    public void Bind(Tenant tenant)
    {
        Tenant = tenant;
        _paths = _registry.PathsFor(tenant.Id);
        _store = _registry.StoreFor(tenant.Id);
        _jobs = _registry.JobsFor(tenant.Id);
        _snapshots = _registry.SnapshotsFor(tenant.Id);
        _metricSnapshots = _registry.MetricSnapshotsFor(tenant.Id);
        _blobs = _registry.BlobsFor(tenant.Id);
    }
}
