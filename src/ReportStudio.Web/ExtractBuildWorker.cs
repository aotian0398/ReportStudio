using System.Collections.Concurrent;
using System.Threading.Channels;
using ReportStudio.Data;
using ReportStudio.Security;
using ReportStudio.Tenancy;

namespace ReportStudio;

/// <summary>One on-demand Parquet extract build request queued from a preview miss.</summary>
public sealed record ExtractBuildRequest(
    string DedupeKey,
    string TenantId,
    string SourceId,
    Dictionary<string, string>? Parameters,
    string? Role,
    bool Force);

/// <summary>
/// Bounded, deduplicated queue of on-demand extract builds. A large table preview must not
/// block the HTTP request; the build runs in the background and later previews hit the cache.
/// </summary>
public sealed class ExtractBuildQueue
{
    private readonly Channel<ExtractBuildRequest> _channel = Channel.CreateBounded<ExtractBuildRequest>(
        new BoundedChannelOptions(512)
        {
            SingleReader = true,
            SingleWriter = false
        });
    private readonly ConcurrentDictionary<string, byte> _pending = new(StringComparer.OrdinalIgnoreCase);

    public int PendingCount => _pending.Count;

    public bool TryEnqueue(string tenantId, string sourceId, IReadOnlyDictionary<string, string>? parameters,
        string? role, bool force)
    {
        if (string.IsNullOrWhiteSpace(tenantId) || string.IsNullOrWhiteSpace(sourceId)) return false;
        var normalized = parameters is null || parameters.Count == 0
            ? ""
            : string.Join(";", parameters.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .Select(pair => pair.Key + "=" + pair.Value));
        var dedupeKey = $"{tenantId}|{sourceId}|{role ?? ""}|{(force ? "1" : "0")}|{normalized}";
        if (!_pending.TryAdd(dedupeKey, 0)) return false;
        var request = new ExtractBuildRequest(
            dedupeKey,
            tenantId,
            sourceId,
            parameters is null
                ? null
                : new Dictionary<string, string>(parameters, StringComparer.OrdinalIgnoreCase),
            role,
            force);
        if (_channel.Writer.TryWrite(request)) return true;
        _pending.TryRemove(dedupeKey, out _);
        return false;
    }

    public ValueTask<ExtractBuildRequest> ReadAsync(CancellationToken cancellationToken) =>
        _channel.Reader.ReadAsync(cancellationToken);

    public void Complete(ExtractBuildRequest request) => _pending.TryRemove(request.DedupeKey, out _);
}

/// <summary>Runs queued extract builds outside the request pipeline (one at a time per process).</summary>
public sealed class ExtractBuildWorker : BackgroundService
{
    private readonly ExtractBuildQueue _queue;
    private readonly TenantRegistry _registry;
    private readonly ExtractStoreOptions _extractOptions;
    private readonly PreviewOptions _previewOptions;
    private readonly ILogger<ExtractBuildWorker> _logger;

    public ExtractBuildWorker(ExtractBuildQueue queue, TenantRegistry registry,
        ExtractStoreOptions extractOptions, PreviewOptions previewOptions, ILogger<ExtractBuildWorker> logger)
    {
        _queue = queue;
        _registry = registry;
        _extractOptions = extractOptions;
        _previewOptions = previewOptions;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            ExtractBuildRequest request;
            try
            {
                request = await _queue.ReadAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            try
            {
                await BuildAsync(request, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Background extract build failed for tenant {TenantId}, source {SourceId}",
                    request.TenantId, request.SourceId);
            }
            finally
            {
                _queue.Complete(request);
            }
        }
    }

    private Task BuildAsync(ExtractBuildRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var tenant = _registry.Find(request.TenantId);
        if (tenant is null || tenant.Disabled) return Task.CompletedTask;
        var store = _registry.StoreFor(tenant.Id);
        var source = store.DataSources.FirstOrDefault(item =>
            string.Equals(item.Id, request.SourceId, StringComparison.OrdinalIgnoreCase));
        if (source is null || !XlsxService.CanMaterializeDatabaseSource(source)) return Task.CompletedTask;

        var files = _registry.DataFilesFor(tenant.Id);
        var paths = _registry.PathsFor(tenant.Id);
        var security = new RowSecurityContext { Role = request.Role };
        var xlsx = new XlsxService(files, store, security, paths, _extractOptions, _previewOptions);
        var info = xlsx.EnsureDatabaseExtract(source, request.Parameters, request.Force);
        if (info is not null)
        {
            _logger.LogDebug("Background extract ready for tenant {TenantId}, source {SourceId}: {Rows} rows, key {Key}",
                tenant.Id, source.Id, info.RowCount, info.Key);
        }
        return Task.CompletedTask;
    }
}
