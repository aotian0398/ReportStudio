using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using ClosedXML.Excel;
using ReportStudio.Models;
using ReportStudio.Storage;

namespace ReportStudio.Data;

public sealed class XlsxService
{
    private readonly IDataFileStore _files;
    private readonly ReportStore? _store;
    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new();
    private readonly ConcurrentDictionary<string, TableData> _databaseCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _loadedFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly DatabaseSourceReader _database;
    private readonly ColumnarExtractStore _extracts;
    private readonly PreviewOptions _previewOptions;

    private sealed record CacheEntry(string Signature, TableData Table, DateTime At);

    // Cross-request cache of file-based reads. The key already carries every read-affecting setting
    // plus the parameters, and the signature carries file mtime/size, so a stale file is always
    // re-read. Kept small: a dashboard refresh usually reuses the same handful of tables.
    private static readonly ConcurrentDictionary<string, CacheEntry> SharedCache = new(StringComparer.Ordinal);
    private const int SharedCacheLimit = 64;

    /// <summary>Files read by this (scoped) instance, recorded in snapshots for provenance.</summary>
    public IReadOnlyCollection<string> LoadedFiles => _loadedFiles.Keys.ToList();

    private readonly Security.RowSecurityContext? _security;

    public XlsxService(IDataFileStore files, ReportStore? store = null,
        Security.RowSecurityContext? security = null, AppPaths? paths = null,
        ExtractStoreOptions? extractOptions = null, PreviewOptions? previewOptions = null)
    {
        _files = files;
        _store = store;
        _security = security;
        _previewOptions = previewOptions ?? new PreviewOptions();
        _database = new DatabaseSourceReader(files, store, _previewOptions.CommandTimeoutSeconds);
        var extractDir = paths?.ExtractsDir;
        if (string.IsNullOrWhiteSpace(extractDir) && !string.IsNullOrWhiteSpace(files.CacheScope))
            extractDir = Path.Combine(files.CacheScope!, "data", "extracts");
        _extracts = new ColumnarExtractStore(extractDir, extractOptions?.MaxBytesPerTenant ?? 0,
            extractOptions?.TtlMinutes ?? 0);
    }

    public long ExtractCacheBytes => _extracts.TotalBytes();
    public long ExtractCacheMaxBytes => _extracts.MaxBytes;

    /// <summary>Whether persistent Parquet extracts can be written in this deployment.</summary>
    public bool ColumnarExtractsEnabled => _extracts.Enabled;

    /// <summary>Row-security role of the current caller (null for API keys / scheduled renders).</summary>
    private string? Role => _security?.Role;

    /// <summary>Row-security clauses that apply to the current caller for a datasource.</summary>
    public IReadOnlyList<string> RowSecurityClauses(DataSourceDefinition source) =>
        Security.RowSecurity.Clauses(source, Role);

    /// <summary>Runs an aggregate query on a database datasource (metric push-down path).</summary>
    public TableData QueryDatabase(DataSourceDefinition source, string sql) => _database.Query(source, sql);

    /// <summary>Runs a database query and returns a columnar batch result.</summary>
    public ColumnarTable QueryDatabaseColumnar(DataSourceDefinition source, string sql,
        IReadOnlyList<ColumnInfo>? schema = null, int batchSize = 65_536) =>
        _database.QueryColumnar(source, sql, schema, batchSize);

    /// <summary>
    /// Reads a datasource into columnar batches. For plain database sources with fully pushed
    /// filters this streams directly from the source; everything else is bridged through the
    /// legacy TableData path until those producers also become columnar.
    /// </summary>
    public ColumnarTable ReadColumnar(DataSourceDefinition ds, IReadOnlyDictionary<string, string>? parameters = null)
    {
        ds = _store?.ResolveDataSource(ds) ?? ds;
        var effective = _store?.EffectiveParameters(ds.Project, parameters) ?? parameters;
        if (ds.IsDatabase && CanDirectPushdownSource(ds))
        {
            var types = _store?.ParameterTypes(ds.Project);
            var optional = _store?.OptionalParameterNames(ds.Project);
            if (DatabaseSourceReader.CanPushDownAllFilters(ds, effective, types, optional))
            {
                var rowSecurity = Security.RowSecurity.Clauses(ds, Role);
                var sql = DatabaseSourceReader.BuildReadSql(ds, effective, types, optional, rowSecurity);
                return _database.QueryColumnar(ds, sql);
            }
        }
        return ColumnarTable.FromTableData(Read(ds, parameters));
    }

    /// <summary>
    /// Returns (creating on first use) a persistent Parquet extract for a database datasource.
    /// Rows are streamed from the source database into a temporary DuckDB database and written
    /// with ZSTD compression; nothing is materialised as C# rows. Returns null when the source
    /// needs post-read processing or the extract directory is unavailable, so callers can fall
    /// back to the regular read path.
    /// </summary>
    public ColumnarExtractInfo? EnsureDatabaseExtract(DataSourceDefinition source,
        IReadOnlyDictionary<string, string>? parameters = null, bool forceRefresh = false)
    {
        if (!_extracts.Enabled || !CanMaterializeDatabaseSource(source)) return null;
        source = _store?.ResolveDataSource(source) ?? source;
        var key = DatabaseExtractKey(source, parameters, out var effective, out var types, out var optional,
            out var rowSecurity);
        if (key is null) return null;
        var incrementalColumn = (source.IncrementalColumn ?? "").Trim();
        if (incrementalColumn.Length > 0)
        {
            if (!CanIncrementalExtract(source)) return null;
            if (forceRefresh) _extracts.Remove(key);
            return _extracts.GetOrCreateIncremental(key, incrementalColumn, (watermark, existingColumns, tempPath) =>
            {
                string? extraCondition = null;
                if (!string.IsNullOrWhiteSpace(watermark))
                {
                    var existingColumn = existingColumns?.FirstOrDefault(column =>
                        string.Equals(column.Name, incrementalColumn, StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidOperationException(
                            $"增量抽取缓存缺少增量列「{incrementalColumn}」；请刷新抽取缓存。");
                    extraCondition = DatabaseSourceReader.BuildIncrementalCondition(source, existingColumn.Name,
                        existingColumn.Type, watermark);
                }
                var (columns, rowCount) = _database.ExtractToParquet(source, tempPath, effective, types, optional,
                    rowSecurity, _extracts.TempDirectory, extraCondition);
                var incrementalInfo = columns.FirstOrDefault(column =>
                    string.Equals(column.Name, incrementalColumn, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException(
                        $"增量列「{incrementalColumn}」不在数据源「{source.Name}」的查询结果中。");
                string? maxValue = null;
                if (rowCount > 0)
                {
                    using var db = new DuckDbSession(allowExternalAccess: true,
                        tempDirectory: _extracts.TempDirectory);
                    var view = db.EnsureParquetView("__incremental_part", tempPath);
                    var rawMax = db.Scalar(
                        $"SELECT MAX({DuckDbSession.Q(incrementalInfo.Name)}) FROM {DuckDbSession.Q(view)}");
                    maxValue = DatabaseSourceReader.FormatIncrementalWatermark(rawMax);
                }
                return (columns, rowCount, maxValue);
            }, source.Id, source.Name, source.Project);
        }
        return _extracts.GetOrCreate(key, tempPath =>
            _database.ExtractToParquet(source, tempPath, effective, types, optional, rowSecurity,
                _extracts.TempDirectory), source.Id, source.Name, source.Project, forceRefresh);
    }

    /// <summary>Returns the existing extract when present and still within its TTL.</summary>
    public ColumnarExtractInfo? TryGetFreshDatabaseExtract(DataSourceDefinition source,
        IReadOnlyDictionary<string, string>? parameters = null)
    {
        if (!_extracts.Enabled || !CanMaterializeDatabaseSource(source)) return null;
        source = _store?.ResolveDataSource(source) ?? source;
        var key = DatabaseExtractKey(source, parameters, out _, out _, out _, out _);
        if (key is null) return null;
        var info = _extracts.TryGet(key);
        return _extracts.IsFresh(info) ? info : null;
    }

    /// <summary>
    /// Recreates the cached extract immediately. Non-incremental extracts are rebuilt to a temp
    /// file and swapped atomically, so readers never see a missing cache window.
    /// </summary>
    public ColumnarExtractInfo? RefreshDatabaseExtract(DataSourceDefinition source,
        IReadOnlyDictionary<string, string>? parameters = null)
    {
        if (!_extracts.Enabled || !CanMaterializeDatabaseSource(source)) return null;
        source = _store?.ResolveDataSource(source) ?? source;
        var key = DatabaseExtractKey(source, parameters, out _, out _, out _, out _);
        if (key is null) return null;
        var incrementalColumn = (source.IncrementalColumn ?? "").Trim();
        if (incrementalColumn.Length > 0 && CanIncrementalExtract(source)) _extracts.Remove(key);
        return EnsureDatabaseExtract(source, parameters, forceRefresh: true);
    }

    private string? DatabaseExtractKey(DataSourceDefinition source,
        IReadOnlyDictionary<string, string>? parameters,
        out IReadOnlyDictionary<string, string>? effective,
        out IReadOnlyDictionary<string, string>? types,
        out IReadOnlySet<string>? optional,
        out List<string> rowSecurity)
    {
        effective = _store?.EffectiveParameters(source.Project, parameters) ?? parameters;
        types = _store?.ParameterTypes(source.Project);
        optional = _store?.OptionalParameterNames(source.Project);
        rowSecurity = Security.RowSecurity.Clauses(source, Role);
        if (!DatabaseSourceReader.CanPushDownAllFilters(source, effective, types, optional)) return null;

        // Parameters only need to be part of the key when the extraction-time SQL itself depends on
        // them (query SQL, pushed-down visual filters, row security). Post-read transforms such as
        // RowFilterSql / computed columns / CustomSql are replayed in the DuckDB view per request,
        // so several parameter values can share one Parquet extract instead of one copy each.
        var dependsOnParameters =
            SqlText.References(source.DbSql).Count > 0 ||
            (source.Filters ?? new List<FilterDefinition>())
                .Any(filter => filter is not null && SqlText.References(filter.Value).Count > 0) ||
            (source.RowSecurity ?? new List<RowSecurityRule>())
                .Any(rule => rule is not null && SqlText.References(rule.Clause).Count > 0);

        List<string[]>? paramList = null;
        List<string[]>? typeList = null;
        List<string>? optionalList = null;
        if (dependsOnParameters)
        {
            paramList = (effective ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase))
                .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .Select(pair => new[] { pair.Key, pair.Value }).ToList();
            typeList = (types ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase))
                .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .Select(pair => new[] { pair.Key, pair.Value }).ToList();
            optionalList = (optional ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase))
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();
        }
        // Only fields that change the source-side extraction SQL / connection belong in the key.
        // Metadata such as Name, Description, Folder, Project, Version, UpdatedAt, SelectedColumns,
        // ComputedColumns, RowFilterSql and CustomSql is replayed on the trusted DuckDB view (or
        // does not affect extracted rows), so editing it must not rebuild the Parquet cache.
        // Column types are kept because filter pushdown uses the column snapshot to build WHERE.
        var filterColumns = (source.Columns ?? new List<DataSourceColumn>())
            .Where(column => column is not null && !string.IsNullOrWhiteSpace(column.Name))
            .OrderBy(column => column.Name, StringComparer.OrdinalIgnoreCase)
            .Select(column => new { name = column.Name.Trim(), type = column.Type })
            .ToList();
        var payload = JsonSerializer.Serialize(new
        {
            v = 3,
            source.Id,
            source.Type,
            source.ConnectionId,
            source.ConnectionString,
            source.FilePath,
            source.Table,
            source.DbSql,
            source.MaxRows,
            source.GroupBy,
            source.Aggregates,
            source.Filters,
            source.IncrementalColumn,
            columns = filterColumns,
            dependsOnParameters,
            parameters = paramList,
            types = typeList,
            optional = optionalList,
            rowSecurity
        });
        return ColumnarExtractStore.HashKey(payload);
    }

    /// <summary>Database source can be streamed into a Parquet extract (post-read transforms are replayed on the trusted DuckDB view).</summary>
    public static bool CanMaterializeDatabaseSource(DataSourceDefinition source) => source.IsDatabase;

    /// <summary>
    /// Incremental extracts are append-only partitions filtered by <see cref="DataSourceDefinition.IncrementalColumn"/>.
    /// Pre-aggregated sources cannot be appended incrementally because the filter must run on raw rows.
    /// </summary>
    public static bool CanIncrementalExtract(DataSourceDefinition source) =>
        CanMaterializeDatabaseSource(source)
        && !string.IsNullOrWhiteSpace(source.IncrementalColumn)
        && (source.GroupBy ?? new List<string>()).Count == 0
        && (source.Aggregates ?? new List<PreAggregateColumn>()).Count == 0;

    /// <summary>Only a source without any post-read transform can be queried directly by the table engine.</summary>
    public static bool CanDirectPushdownSource(DataSourceDefinition source) =>
        CanMaterializeDatabaseSource(source)
        && string.IsNullOrWhiteSpace(source.CustomSql)
        && string.IsNullOrWhiteSpace(source.RowFilterSql)
        && (source.ComputedColumns ?? new List<ComputedColumn>())
            .All(column => string.IsNullOrWhiteSpace(column.Expression))
        && (source.SelectedColumns ?? new List<string>()).Count == 0;

    /// <summary>
    /// Creates the trusted DuckDB view for a Parquet extract and replays the datasource's
    /// post-read transforms (computed columns, selected columns, RowFilterSql) in the same
    /// order as <see cref="ReadDatabase"/>. The raw Parquet file remains unchanged and reusable.
    /// </summary>
    public (string ViewName, TableData Schema) BuildExtractSourceView(DuckDbSession db, DataSourceDefinition source,
        ColumnarExtractInfo extract, IReadOnlyDictionary<string, string>? parameters = null)
    {
        var effective = _store?.EffectiveParameters(source.Project, parameters) ?? parameters;
        var types = _store?.ParameterTypes(source.Project);
        var optional = _store?.OptionalParameterNames(source.Project);
        var rawView = db.EnsureParquetView("__raw_" + source.Id, extract.FilePath);
        var computed = (source.ComputedColumns ?? new List<ComputedColumn>())
            .Where(column => column is not null &&
                             (!string.IsNullOrWhiteSpace(column.Name) || !string.IsNullOrWhiteSpace(column.Expression)))
            .ToList();
        var selected = (source.SelectedColumns ?? new List<string>())
            .Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim()).ToList();
        var hasComputed = computed.Count > 0;
        var hasSelected = selected.Count > 0;
        var hasRowFilter = !string.IsNullOrWhiteSpace(source.RowFilterSql);
        var hasCustomSql = !string.IsNullOrWhiteSpace(source.CustomSql);
        if (!hasComputed && !hasSelected && !hasRowFilter && !hasCustomSql)
            return (rawView, new TableData { Name = source.Name, Columns = CloneColumns(extract.Columns) });

        var counter = 0;
        string NextView() => "__rs_src_" + (++counter);
        var current = rawView;
        var formats = extract.Columns.ToDictionary(column => column.Name ?? "", column => column.Format,
            StringComparer.OrdinalIgnoreCase);

        if (hasComputed)
        {
            var select = new List<string> { DuckDbSession.Q(DuckDbSession.RowColumn) };
            select.AddRange(extract.Columns.Select(column => DuckDbSession.Q(column.Name)));
            var seen = new HashSet<string>(extract.Columns.Select(column => column.Name ?? ""), StringComparer.OrdinalIgnoreCase);
            foreach (var column in computed)
            {
                var name = (column.Name ?? "").Trim();
                if (name.Length == 0)
                    throw new InvalidOperationException($"数据源「{source.Name}」有计算列缺少列名。");
                if (!seen.Add(name))
                    throw new InvalidOperationException($"数据源「{source.Name}」的计算列「{name}」重复或与已有列重名。");
                var expression = SqlGuard.ValidateExpression(
                    SqlText.Substitute(column.Expression, effective, types), $"计算列「{name}」");
                select.Add($"{expression} AS {DuckDbSession.Q(name)}");
                formats[name] = string.IsNullOrWhiteSpace(column.Format) ? null : column.Format!.Trim();
            }
            var next = NextView();
            db.ExecuteScript($"CREATE VIEW {DuckDbSession.Q(next)} AS SELECT {string.Join(", ", select)} FROM {DuckDbSession.Q(current)}");
            current = next;
        }

        if (hasSelected)
        {
            var (available, _) = db.Table($"SELECT * FROM {DuckDbSession.Q(current)} LIMIT 0");
            var availableNames = available.Select(column => column.Name).ToList();
            var picked = new List<string>();
            foreach (var wanted in selected)
            {
                var match = availableNames.FirstOrDefault(name =>
                    string.Equals(name, wanted, StringComparison.OrdinalIgnoreCase));
                if (match is not null) picked.Add(match);
            }
            if (picked.Count == 0)
                throw new InvalidOperationException("所选列在数据源中均不存在。");
            var select = new List<string>(
                picked.Where(name => !string.Equals(name, DuckDbSession.RowColumn, StringComparison.OrdinalIgnoreCase))
                    .Select(DuckDbSession.Q));
            if (availableNames.Any(name => string.Equals(name, DuckDbSession.RowColumn, StringComparison.OrdinalIgnoreCase)))
                select.Add(DuckDbSession.Q(DuckDbSession.RowColumn));
            var next = NextView();
            db.ExecuteScript($"CREATE VIEW {DuckDbSession.Q(next)} AS SELECT {string.Join(", ", select)} FROM {DuckDbSession.Q(current)}");
            current = next;
        }

        if (hasRowFilter)
        {
            var where = SqlText.WhereFragment(source.RowFilterSql!, effective, types, optional);
            if (!string.IsNullOrWhiteSpace(where))
            {
                var next = NextView();
                db.ExecuteScript($"CREATE VIEW {DuckDbSession.Q(next)} AS SELECT * FROM {DuckDbSession.Q(current)} WHERE {where}");
                current = next;
            }
        }

        if (!string.IsNullOrWhiteSpace(source.CustomSql))
        {
            // CustomSql may contain arbitrary trusted-DuckDB SQL (including file functions). Copy
            // the post-processed source into a local table, then permanently disable external
            // access for this session before running the user script.
            var local = NextView();
            db.ExecuteScript($"CREATE TABLE {DuckDbSession.Q(local)} AS SELECT * FROM {DuckDbSession.Q(current)}");
            db.ExecuteScript($"CREATE OR REPLACE VIEW \"__raw\" AS SELECT * FROM {DuckDbSession.Q(local)}");
            db.DisableExternalAccess();
            var script = SqlText.Substitute(source.CustomSql!, effective, types);
            var statements = SqlGuard.ValidateScript(script, $"数据源「{source.Name}」");
            for (var i = 0; i < statements.Count - 1; i++)
                db.ExecuteScript(statements[i]);
            var firstView = NextView();
            db.ExecuteScript($"CREATE VIEW {DuckDbSession.Q(firstView)} AS {statements[^1]}");
            var (customColumns, _) = db.Table($"SELECT * FROM {DuckDbSession.Q(firstView)} LIMIT 0");
            var hasRow = customColumns.Any(column =>
                string.Equals(column.Name, DuckDbSession.RowColumn, StringComparison.OrdinalIgnoreCase));
            if (hasRow)
            {
                current = firstView;
            }
            else
            {
                var wrapped = NextView();
                db.ExecuteScript(
                    $"CREATE VIEW {DuckDbSession.Q(wrapped)} AS SELECT *, ROW_NUMBER() OVER () AS {DuckDbSession.Q(DuckDbSession.RowColumn)} FROM {DuckDbSession.Q(firstView)}");
                current = wrapped;
            }
        }

        var (schemaColumns, _) = db.Table($"SELECT * FROM {DuckDbSession.Q(current)} LIMIT 0");
        var schema = new TableData { Name = source.Name };
        foreach (var column in schemaColumns)
        {
            if (string.Equals(column.Name, DuckDbSession.RowColumn, StringComparison.OrdinalIgnoreCase)) continue;
            schema.Columns.Add(new ColumnInfo
            {
                Name = column.Name,
                Type = column.Type,
                Format = formats.GetValueOrDefault(column.Name)
            });
        }
        return (current, schema);
    }

    private static List<ColumnInfo> CloneColumns(IEnumerable<ColumnInfo> columns) =>
        columns.Select(column => new ColumnInfo
        {
            Name = column.Name, Type = column.Type, Format = column.Format
        }).ToList();

    public WorkbookInfo Inspect(string reference)
    {
        using var lease = _files.Lease(reference);
        using var wb = Open(lease.Path);
        return new WorkbookInfo
        {
            Sheets = wb.Worksheets.Select(w => w.Name).ToList(),
            NamedRanges = wb.NamedRanges.Select(n => n.Name).ToList()
        };
    }

    /// <summary>
    /// Reads a datasource. A derived source (type = derived) reads its dependencies first —
    /// recursively, so a chain refreshes bottom-up — then runs its SQL over them.
    /// </summary>
    public TableData Read(DataSourceDefinition ds, IReadOnlyDictionary<string, string>? parameters = null)
    {
        ds = _store?.ResolveDataSource(ds) ?? ds;
        var effective = _store?.EffectiveParameters(ds.Project, parameters) ?? parameters;
        return ReadInternal(ds, new HashSet<string>(StringComparer.OrdinalIgnoreCase), effective);
    }

    private TableData ReadInternal(DataSourceDefinition ds, HashSet<string> path,
        IReadOnlyDictionary<string, string>? parameters)
    {
        if (ds.IsDerived) return ReadDerived(ds, path, parameters);
        if (ds.IsInline) return ReadInline(ds, parameters);
        if (ds.IsDatabase) return ReadDatabase(ds, parameters);
        return ReadFile(ds, parameters);
    }

    private static void TrimSharedCache()
    {
        if (SharedCache.Count <= SharedCacheLimit) return;

        var stale = SharedCache.Where(pair => DateTime.UtcNow - pair.Value.At > TimeSpan.FromMinutes(15))
            .Select(pair => pair.Key).ToList();
        foreach (var key in stale) SharedCache.TryRemove(key, out _);

        while (SharedCache.Count > SharedCacheLimit)
        {
            var oldest = SharedCache.OrderBy(pair => pair.Value.At).First().Key;
            SharedCache.TryRemove(oldest, out _);
        }
    }

    /// <summary>Key fragment so the datasource cache cannot leak values between parameter sets.</summary>
    private static string ParameterKey(IReadOnlyDictionary<string, string>? parameters) =>
        parameters is null || parameters.Count == 0
            ? ""
            : string.Join(";", parameters.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => $"{pair.Key}={pair.Value}"));

    private TableData ReadFile(DataSourceDefinition ds, IReadOnlyDictionary<string, string>? parameters)
    {
        var references = ds.ExcelFiles;
        if (references.Count == 0)
            throw new InvalidOperationException($"数据源「{ds.Name}」没有配置文件。");

        foreach (var reference in references)
        {
            if (!_files.Exists(reference)) throw new FileNotFoundException($"数据源文件不存在：{reference}", reference);
            _loadedFiles.TryAdd(reference.Trim(), 0);
        }

        var signature = string.Join(";", references.Select(reference =>
            $"{reference}|{_files.LastWriteTime(reference)?.Ticks ?? 0}|{_files.Size(reference) ?? 0}"));

        var selKey = ds.SelectedColumns != null && ds.SelectedColumns.Count > 0 ? string.Join(",", ds.SelectedColumns) : "";
        var filtKey = ds.Filters != null && ds.Filters.Count > 0
            ? string.Join(";", ds.Filters.Select(f => $"{f.Field}|{f.Operator}|{f.Value}"))
            : "";
        var sqlKey2 = ds.RowFilterSql ?? "";
        var customKey = ds.CustomSql ?? "";
        var computedKey = string.Join(";", (ds.ComputedColumns ?? new List<ComputedColumn>())
            .Where(c => !string.IsNullOrWhiteSpace(c.Name))
            .Select(c => $"{c.Name}={c.Expression}|{c.Format}"));
        var key = $"{string.Join(";", references)}|{ds.Sheet}|{ds.HeaderRow}|{ds.HeaderRowCount}|{ds.Range}|{ds.DataStartRow}|{ds.ForwardFillMerged}|{ds.SkipHiddenRows}|{ds.StopAtTotalRow}|{string.Join(",", ds.TypeOverrides.OrderBy(x => x.Key).Select(x => $"{x.Key}={x.Value}"))}|SRC:{ds.SourceFileNameColumn}|SEL:{selKey}|F:{filtKey}|SQL:{sqlKey2}|CSQL:{customKey}|CC:{computedKey}|TRK:{string.Join(",", (ds.TotalRowKeywords ?? new List<string>()).OrderBy(x => x, StringComparer.Ordinal))}|TRA:{ds.TotalRowAction}|R:{Role ?? ""}|P:{ParameterKey(parameters)}";
        // SharedCache is process-wide, so the key must include the store's data-root identity.
        // Otherwise two tenants (or parallel test fixtures) with the same relative path, size and
        // mtime can share a table from the wrong data root.
        var cacheScope = _files.CacheScope;
        var sharedKey = cacheScope is null ? null : $"{cacheScope}|{key}";

        if (_cache.TryGetValue(key, out var cached) && cached.Signature == signature)
            return cached.Table;

        if (sharedKey is not null && SharedCache.TryGetValue(sharedKey, out var shared) && shared.Signature == signature)
        {
            _cache[key] = shared;
            return shared.Table;
        }

        using var leases = new LeaseScope();
        var files = references
            .Select(reference => leases.Add(_files.Lease(reference)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var types = _store?.ParameterTypes(ds.Project);
        var optional = _store?.OptionalParameterNames(ds.Project);
        var table = files.Count == 1 ? ReadCore(files[0], ds) : ReadMerged(files, ds);
        table = ApplyComputedColumns(table, ds, parameters, types);
        table = ApplyPostProcessing(table, ds, parameters, types, optional, Role);
        if (!string.IsNullOrWhiteSpace(ds.CustomSql))
        {
            table = ApplyCustomSqlOnRaw(table, SqlText.Substitute(ds.CustomSql!, parameters, types), ds.Name);
        }
        var entry = new CacheEntry(signature, table, DateTime.UtcNow);
        _cache[key] = entry;
        if (sharedKey is not null)
        {
            SharedCache[sharedKey] = entry;
            TrimSharedCache();
        }
        return table;
    }

    /// <summary>
    /// A hand-written table: either rows typed in the UI (converted per column type) or a
    /// standalone SQL script with no dependency tables. Never cached — the definition itself is
    /// the data, so it is cheap to rebuild.
    /// </summary>
    private TableData ReadInline(DataSourceDefinition ds, IReadOnlyDictionary<string, string>? parameters)
    {
        var types = _store?.ParameterTypes(ds.Project);
        if (!string.IsNullOrWhiteSpace(ds.CustomSql))
        {
            using var db = new DuckDbSession();
            var scripted = RunScript(db, SqlText.Substitute(ds.CustomSql!, parameters, types), ds.Name, warnings: null);
            var optionalForScript = _store?.OptionalParameterNames(ds.Project);
            return ApplyPostProcessing(ApplyComputedColumns(scripted, ds, parameters, types), ds, parameters, types,
                optionalForScript, Role);
        }

        var table = new TableData { Name = ds.Name };
        var columns = (ds.InlineColumns ?? new List<InlineColumn>())
            .Where(column => !string.IsNullOrWhiteSpace(column.Name))
            .ToList();
        if (columns.Count == 0)
            throw new InvalidOperationException($"手填表格「{ds.Name}」没有配置列。");

        foreach (var column in columns)
            table.Columns.Add(new ColumnInfo { Name = column.Name.Trim(), Type = InlineColumn.NormalizeType(column.Type) });

        var warnings = new List<string>();
        var rows = ds.InlineRows ?? new List<List<string?>>();
        for (var r = 0; r < rows.Count; r++)
        {
            var source = rows[r] ?? new List<string?>();
            if (source.All(string.IsNullOrWhiteSpace)) continue;

            var values = new object?[columns.Count];
            for (var c = 0; c < columns.Count; c++)
            {
                var raw = c < source.Count ? source[c] : null;
                values[c] = ParseInlineValue(raw, table.Columns[c].Type, r + 1,
                    table.Columns[c].Name, warnings);
            }
            table.Rows.Add(values);
        }

        // Cap the noise: repeated bad cells would otherwise flood the preview.
        if (warnings.Count > 20)
        {
            var extra = warnings.Count - 20;
            warnings = warnings.Take(20).ToList();
            warnings.Add($"还有 {extra} 个单元格的值无法解析，已置空。");
        }
        table.Warnings.AddRange(warnings);

        var optional = _store?.OptionalParameterNames(ds.Project);
        return ApplyPostProcessing(ApplyComputedColumns(table, ds, parameters, types), ds, parameters, types, optional, Role);
    }


    private static object? ParseInlineValue(string? raw, string type, int row, string column, List<string> warnings)
    {
        var text = (raw ?? "").Trim();
        if (text.Length == 0) return null;

        switch (type)
        {
            case "Number":
                if (double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands,
                        CultureInfo.InvariantCulture, out var number))
                    return number;
                warnings.Add($"第 {row} 行「{column}」不是有效数字：{text}（已置空）");
                return null;

            case "Date":
                if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                    return date;
                warnings.Add($"第 {row} 行「{column}」不是有效日期：{text}（已置空）");
                return null;

            case "Time":
                if (TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var time)) return time;
                warnings.Add($"第 {row} 行「{column}」不是有效时间：{text}（已置空）");
                return null;

            case "Timestamp":
                if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var stamp))
                    return stamp;
                warnings.Add($"第 {row} 行「{column}」不是有效时间戳：{text}（已置空）");
                return null;

            case "Bool":
                switch (text.ToLowerInvariant())
                {
                    case "true" or "1" or "y" or "yes" or "是": return true;
                    case "false" or "0" or "n" or "no" or "否": return false;
                }
                warnings.Add($"第 {row} 行「{column}」不是有效布尔值：{text}（已置空）");
                return null;

            default:
                return text;
        }
    }

    /// <summary>
    /// Runs <see cref="DataSourceDefinition.CustomSql"/> over the configured dependencies.
    /// Each dependency is read through <see cref="ReadInternal"/> first (so an edited xlsx or a
    /// changed upstream derived source is picked up), and the result is never cached: the SQL is
    /// cheap, and caching it would hide upstream changes.
    /// </summary>
    private TableData ReadDerived(DataSourceDefinition ds, HashSet<string> path,
        IReadOnlyDictionary<string, string>? parameters)
    {
        var key = string.IsNullOrWhiteSpace(ds.Id) ? ds.Name : ds.Id.Trim();
        if (!path.Add(key))
            throw new InvalidOperationException($"数据源「{ds.Name}」存在循环依赖：{string.Join(" → ", path)} → {key}");

        try
        {
            if (_store is null)
                throw new InvalidOperationException($"数据源「{ds.Name}」是派生数据源，但当前上下文无法解析依赖数据源。");

            var sources = (ds.SourceIds ?? new List<string>())
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (sources.Count == 0)
                throw new InvalidOperationException($"派生数据源「{ds.Name}」需要至少选择一个依赖数据源。");
            if (string.IsNullOrWhiteSpace(ds.CustomSql))
                throw new InvalidOperationException($"派生数据源「{ds.Name}」需要填写 SQL。");

            using var db = new DuckDbSession();
            foreach (var sourceId in sources)
            {
                var source = _store.DataSources.FirstOrDefault(d =>
                                 string.Equals(d.Id, sourceId, StringComparison.OrdinalIgnoreCase))
                             ?? throw new InvalidOperationException($"派生数据源「{ds.Name}」依赖的数据源不存在：{sourceId}");

                // Dependencies refresh first; a derived dependency recurses with the same path set.
                var table = ReadInternal(source, path, parameters);
                db.EnsureTable(source.Id, table);
                _loadedFiles.TryAdd($"derived:{source.Id}", 0);
            }

            var types = _store.ParameterTypes(ds.Project);
            var script = SqlText.Substitute(ds.CustomSql!, parameters, types);
            var derived = RunScript(db, script, ds.Name, warnings: null);

            // Dependencies above are already filtered with the caller's role. A rule attached to the
            // derived source itself (and the deny-by-default rule for tenant-defined roles) is applied
            // to its result as well.
            var clauses = Security.RowSecurity.Clauses(ds, Role);
            if (clauses.Count > 0)
                derived = ApplyRowFilterSql(derived, "(" + string.Join(") AND (", clauses) + ")");

            return ApplyComputedColumns(derived, ds, parameters, types);
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"派生数据源「{ds.Name}」的 SQL 执行失败：{ex.Message}", ex);
        }
        finally
        {
            path.Remove(key);
        }
    }

    /// <summary>Keeps the leases alive for the whole read; a remote store deletes its temp copy on dispose.</summary>
    private sealed class LeaseScope : IDisposable
    {
        private readonly List<IDataFileLease> _leases = new();

        public string Add(IDataFileLease lease)
        {
            _leases.Add(lease);
            return lease.Path;
        }

        public void Dispose()
        {
            foreach (var lease in _leases) lease.Dispose();
            _leases.Clear();
        }
    }

    // ---------------------------------------------------------------- merged sources

    /// <summary>
    /// Reads every file, aligns rows by column name (union of columns, first-seen order)
    /// and concatenates them. Files are merged in the order they are configured.
    /// </summary>
    private static TableData ReadMerged(IReadOnlyList<string> files, DataSourceDefinition ds)
    {
        var parts = files.Select(file => (File: file, Table: ReadPart(file, ds))).ToList();
        var result = new TableData { Name = ds.Name };
        var indexByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var types = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var (_, table) in parts)
        {
            foreach (var column in table.Columns)
            {
                if (!indexByName.ContainsKey(column.Name))
                {
                    indexByName[column.Name] = result.Columns.Count;
                    result.Columns.Add(new ColumnInfo { Name = column.Name, Type = column.Type });
                    types[column.Name] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                }
                types[column.Name].Add(column.Type);
            }
        }

        // Same column name with different types: fall back to text so nothing is silently dropped.
        foreach (var column in result.Columns)
        {
            var set = types[column.Name];
            if (set.Count <= 1) continue;
            column.Type = "Text";
            result.Warnings.Add($"列「{column.Name}」在不同文件中的类型不一致（{string.Join(" / ", set)}），已按文本合并。");
        }

        // Schema drift: warn per file, values stay null for the missing columns.
        var expected = result.Columns.Select(c => c.Name).ToList();
        foreach (var (file, table) in parts)
        {
            var present = new HashSet<string>(table.Columns.Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
            var missing = expected.Where(name => !present.Contains(name)).ToList();
            if (missing.Count > 0)
                result.Warnings.Add($"文件「{Path.GetFileName(file)}」缺少列：{string.Join("、", missing)}（按空值处理）。");
        }

        var sourceColumnIndex = -1;
        if (!string.IsNullOrWhiteSpace(ds.SourceFileNameColumn))
        {
            var name = ds.SourceFileNameColumn.Trim();
            if (indexByName.ContainsKey(name))
                throw new InvalidOperationException($"来源列名「{name}」与数据源中的列重名，请换一个名称。");
            sourceColumnIndex = result.Columns.Count;
            indexByName[name] = sourceColumnIndex;
            result.Columns.Add(new ColumnInfo { Name = name, Type = "Text" });
        }

        foreach (var (file, table) in parts)
        {
            var fileName = Path.GetFileName(file);
            foreach (var row in table.Rows)
            {
                var merged = new object?[result.Columns.Count];
                for (var i = 0; i < table.Columns.Count; i++)
                {
                    var target = indexByName[table.Columns[i].Name];
                    merged[target] = ConvertForMerge(row[i], table.Columns[i].Type, result.Columns[target].Type);
                }
                if (sourceColumnIndex >= 0) merged[sourceColumnIndex] = fileName;
                result.Rows.Add(merged);
            }
            result.Warnings.AddRange(table.Warnings.Select(w => $"[{fileName}] {w}"));
        }

        if (parts.Sum(p => p.Table.Rows.Count) == 0)
            result.Warnings.Add($"数据源「{ds.Name}」合并后没有数据行。");
        return result;
    }

    /// <summary>Reads one file of a merged source, naming the file when it fails.</summary>
    private static TableData ReadPart(string file, DataSourceDefinition ds)
    {
        try
        {
            return ReadCore(file, ds);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"读取合并文件「{Path.GetFileName(file)}」失败：{ex.Message}", ex);
        }
    }

    private static object? ConvertForMerge(object? value, string from, string to)
    {
        if (value is null) return null;
        if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase)) return value;

        try
        {
            return to switch
            {
                "Number" => Convert.ToDouble(value, CultureInfo.InvariantCulture),
                "Date" => value is DateTime date ? date : Convert.ToDateTime(value, CultureInfo.InvariantCulture),
                "Bool" => Convert.ToBoolean(value, CultureInfo.InvariantCulture),
                _ => value is DateTime dt
                    ? (dt.TimeOfDay == TimeSpan.Zero
                        ? dt.ToString("yyyy-MM-dd")
                        : dt.ToString("yyyy-MM-dd HH:mm:ss"))
                    : Convert.ToString(value, CultureInfo.InvariantCulture)
            };
        }
        catch
        {
            return to == "Text" ? Convert.ToString(value, CultureInfo.InvariantCulture) : null;
        }
    }

    private TableData ReadDatabase(DataSourceDefinition ds, IReadOnlyDictionary<string, string>? parameters)
    {
        ds = _store?.ResolveDataSource(ds) ?? ds;
        // XlsxService is scoped to one request/render, so this cache only avoids
        // querying the same database source once per report job.
        // The role is part of the key: a member's row-security filtered dataset must never be
        // served to an owner (or to a system render) from the shared cache.
        var key = "db|" + JsonSerializer.Serialize(ds) + "|R:" + (Role ?? "") + "|P:" + ParameterKey(parameters);
        if (_databaseCache.TryGetValue(key, out var cached)) return cached;

        _loadedFiles.TryAdd($"{ds.Type}:{ds.Name}", 0);
        var types = _store?.ParameterTypes(ds.Project);
        var optional = _store?.OptionalParameterNames(ds.Project);
        // Push the row-security clauses down as well, so a filtered tenant never ships the other
        // rows out of the database in the first place.
        var table = _database.Read(ds, parameters, types, optional, Security.RowSecurity.Clauses(ds, Role));
        table = ApplyComputedColumns(table, ds, parameters, types);
        table = ApplyPostProcessing(table, ds, parameters, types, optional, Role);

        // Pre-aggregation collapses the detail rows, so say so: a count metric would otherwise
        // silently return the number of groups instead of the number of rows.
        if ((ds.GroupBy ?? new List<string>()).Count > 0 && (ds.Aggregates ?? new List<PreAggregateColumn>()).Count > 0)
            table.Warnings.Add(
                $"该数据源已在数据库侧预聚合：按 {string.Join("、", ds.GroupBy)} 分组，返回 {table.Rows.Count} 行汇总数据。" +
                "下游度量值请用 sum 汇总这些列，不要用 count。");
        if (!string.IsNullOrWhiteSpace(ds.CustomSql))
        {
            table = ApplyCustomSqlOnRaw(table, SqlText.Substitute(ds.CustomSql!, parameters, types), ds.Name);
        }
        _databaseCache[key] = table;
        return table;
    }

    private static XLWorkbook Open(string path)
    {
        var bytes = File.ReadAllBytes(path);
        return new XLWorkbook(new MemoryStream(bytes));
    }

    private static TableData ReadCore(string path, DataSourceDefinition ds)
    {
        using var wb = Open(path);
        if (wb.Worksheets.Count == 0) throw new InvalidOperationException("工作簿没有工作表。");

        var ws = string.IsNullOrWhiteSpace(ds.Sheet)
            ? wb.Worksheets.First()
            : wb.Worksheet(ds.Sheet);

        var table = new TableData { Name = ds.Name };
        IXLRange range;
        if (!string.IsNullOrWhiteSpace(ds.Range))
        {
            range = ws.Range(ds.Range!);
        }
        else
        {
            var used = ws.RangeUsed();
            if (used is null) throw new InvalidOperationException($"工作表「{ws.Name}」没有数据。");
            range = used;
        }

        var firstRow = range.RangeAddress.FirstAddress.RowNumber;
        var lastRow = range.RangeAddress.LastAddress.RowNumber;
        var firstCol = range.RangeAddress.FirstAddress.ColumnNumber;
        var lastCol = range.RangeAddress.LastAddress.ColumnNumber;
        var headerRow = Math.Max(firstRow, ds.HeaderRow);
        var headerCount = Math.Clamp(ds.HeaderRowCount, 1, 10);
        var dataStart = Math.Max(headerRow + headerCount, ds.DataStartRow ?? 0);

        if (dataStart > lastRow)
            throw new InvalidOperationException($"表头行 {headerRow} 之后没有数据行。");

        // ---- headers (supports multi-row headers, flattened) ----
        var headers = new List<string>();
        for (var col = firstCol; col <= lastCol; col++)
        {
            var parts = new List<string>();
            for (var r = headerRow; r < headerRow + headerCount; r++)
            {
                var text = CellText(ws.Cell(r, col));
                if (!string.IsNullOrWhiteSpace(text) && !parts.Contains(text)) parts.Add(text.Trim());
            }
            var name = string.Join("·", parts);
            if (string.IsNullOrWhiteSpace(name)) name = $"列{col - firstCol + 1}";
            headers.Add(name);
        }
        headers = MakeUnique(headers);

        foreach (var h in headers) table.Columns.Add(new ColumnInfo { Name = h });

        // ---- merged cells: fill top-left value across the merge ----
        var mergedFills = new Dictionary<(int, int), object?>();
        if (ds.ForwardFillMerged)
        {
            foreach (var merged in ws.MergedRanges)
            {
                var ma = merged.RangeAddress;
                if (ma.FirstAddress.RowNumber > lastRow || ma.LastAddress.RowNumber < dataStart) continue;
                if (ma.FirstAddress.ColumnNumber > lastCol || ma.LastAddress.ColumnNumber < firstCol) continue;
                var value = CellValue(merged.FirstCell());
                for (var r = Math.Max(ma.FirstAddress.RowNumber, dataStart); r <= Math.Min(ma.LastAddress.RowNumber, lastRow); r++)
                    for (var c = Math.Max(ma.FirstAddress.ColumnNumber, firstCol); c <= Math.Min(ma.LastAddress.ColumnNumber, lastCol); c++)
                        mergedFills[(r, c)] = value;
            }
            if (mergedFills.Count > 0) table.Warnings.Add("检测到合并单元格，已按左上角值向下填充。");
        }

        // ---- rows ----
        var stoppedAtTotal = false;
        var skippedTopTotals = new List<(int Row, object?[] Raw)>();
        var skippedMiddleTotals = new List<int>();
        for (var r = dataStart; r <= lastRow; r++)
        {
            if (ds.SkipHiddenRows && ws.Row(r).IsHidden) continue;
            if (ds.SkipHiddenRows)
            {
                var hidden = true;
                for (var c = firstCol; c <= lastCol; c++)
                    if (!ws.Column(c).IsHidden) { hidden = false; break; }
                if (hidden) continue;
            }

            var raw = new object?[headers.Count];
            var isEmpty = true;
            for (var c = firstCol; c <= lastCol; c++)
            {
                object? val = mergedFills.TryGetValue((r, c), out var fill) ? fill : CellValue(ws.Cell(r, c));
                if (val is string s && string.IsNullOrWhiteSpace(s)) val = null;
                raw[c - firstCol] = val;
                if (val is not null) isEmpty = false;
            }
            if (isEmpty) continue;

            if (ds.StopAtTotalRow && LooksLikeTotal(raw, ds.TotalRowKeywords))
            {
                // Some exported sheets put the totals row *above* the detail rows. Stopping here
                // would silently produce an empty dataset, so skip it and keep reading.
                if (table.Rows.Count == 0)
                {
                    skippedTopTotals.Add((r, raw));
                    continue;
                }

                // A totals row between data rows: stop (historical default) or skip it and keep going.
                if (string.Equals(ds.TotalRowAction, "skip", StringComparison.OrdinalIgnoreCase))
                {
                    skippedMiddleTotals.Add(r);
                    continue;
                }

                stoppedAtTotal = true;
                break;
            }
            table.Rows.Add(raw);
        }
        if (skippedTopTotals.Count > 0)
        {
            if (table.Rows.Count == 0)
            {
                table.Rows.Add(skippedTopTotals[0].Raw);
                table.Warnings.Add(
                    $"第 {skippedTopTotals[0].Row} 行是合计行，表中没有其它数据行，已作为数据行保留。");
            }
            else
            {
                table.Warnings.Add(
                    $"第 {string.Join("、", skippedTopTotals.Select(item => item.Row))} 行看起来是合计行，已跳过并继续读取后面的数据行。");
            }
        }
        if (stoppedAtTotal) table.Warnings.Add($"第 {dataStart} 行起的数据中检测到合计行，已在其之前停止读取。");
        if (skippedMiddleTotals.Count > 0)
            table.Warnings.Add(
                $"第 {string.Join("、", skippedMiddleTotals)} 行看起来是合计行，已跳过并继续读取后面的数据行。");

        // ---- type inference ----
        for (var i = 0; i < headers.Count; i++)
        {
            var overrideType = ds.TypeOverrides.TryGetValue(headers[i], out var configured) &&
                               !string.IsNullOrWhiteSpace(configured)
                ? InlineColumn.NormalizeType(configured)
                : null;
            var inferred = overrideType ?? InferType(table.Rows.Select(x => x[i]).ToList());
            table.Columns[i].Type = inferred;
            if (inferred is "Number" or "Date" or "Bool" or "Time" or "Timestamp")
            {
                foreach (var row in table.Rows)
                    row[i] = Coerce(row[i], inferred);
            }
            else
            {
                foreach (var row in table.Rows)
                    if (row[i] is not null) row[i] = Convert.ToString(row[i], CultureInfo.InvariantCulture);
            }
        }

        if (table.Rows.Count == 0) table.Warnings.Add("数据集没有有效数据行。");
        return table;
    }

    /// <summary>Column metadata without transferring data rows (schema-only).</summary>
    public List<ColumnInfo> ReadSchema(DataSourceDefinition ds, IReadOnlyDictionary<string, string>? parameters = null)
    {
        ds = _store?.ResolveDataSource(ds) ?? ds;
        if (ds.IsDatabase)
        {
            var effective = _store?.EffectiveParameters(ds.Project, parameters) ?? parameters;
            var types = _store?.ParameterTypes(ds.Project);
            var optional = _store?.OptionalParameterNames(ds.Project);
            return _database.ReadSchema(ds, effective, types, optional, Security.RowSecurity.Clauses(ds, Role));
        }
        return Read(ds, parameters).Columns.ToList();
    }

    public PreviewInfo Preview(DataSourceDefinition ds, int limit = 30,
        IReadOnlyDictionary<string, string>? parameters = null) =>
        PreviewAsync(ds, limit, parameters, CancellationToken.None).GetAwaiter().GetResult();

    /// <summary>
    /// Reads a datasource preview. A database source is queried with a pushed-down row limit
    /// (no full-table materialisation); post-read transforms run over a capped scan only.
    /// </summary>
    public async Task<PreviewInfo> PreviewAsync(DataSourceDefinition ds, int limit = 30,
        IReadOnlyDictionary<string, string>? parameters = null,
        CancellationToken cancellationToken = default)
    {
        ds = _store?.ResolveDataSource(ds) ?? ds;
        limit = Math.Clamp(limit, 1, 200);
        if (!ds.IsDatabase)
        {
            var table = Read(ds, parameters);
            var truncated = table.Rows.Count > limit;
            return new PreviewInfo
            {
                Columns = table.Columns,
                Rows = table.Rows.Take(limit).Select(r => r.Select(ToJsonValue).ToArray()).ToList(),
                TotalRows = table.Rows.Count,
                Truncated = truncated,
                Warnings = table.Warnings
            };
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (_previewOptions.TimeoutSeconds > 0)
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(_previewOptions.TimeoutSeconds));
        try
        {
            return await PreviewDatabaseAsync(ds, limit, parameters, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"预览超时（超过 {_previewOptions.TimeoutSeconds} 秒）。请添加筛选条件或为数据源设置行数上限后重试。");
        }
    }

    private async Task<PreviewInfo> PreviewDatabaseAsync(DataSourceDefinition ds, int limit,
        IReadOnlyDictionary<string, string>? parameters, CancellationToken cancellationToken)
    {
        var key = DatabaseExtractKey(ds, parameters, out var effective, out var types, out var optional,
            out var rowSecurity);
        var extractEligible = _extracts.Enabled && key is not null;
        var extractStale = false;
        if (extractEligible)
        {
            var cached = _extracts.TryGet(key!);
            if (cached is not null)
            {
                if (_extracts.IsFresh(cached))
                    return ReadExtractPreview(ds, cached, limit, effective);
                extractStale = true;
            }
        }

        var hasCustom = !string.IsNullOrWhiteSpace(ds.CustomSql);
        var hasRowFilter = !string.IsNullOrWhiteSpace(ds.RowFilterSql);
        var hasComputed = (ds.ComputedColumns ?? new List<ComputedColumn>())
            .Any(column => column is not null &&
                           (!string.IsNullOrWhiteSpace(column.Name) || !string.IsNullOrWhiteSpace(column.Expression)));
        var filtersPushable = DatabaseSourceReader.CanPushDownAllFilters(ds, effective, types, optional);
        // Only a source whose filters / RLS / pre-aggregation are all pushed down and which has no
        // post-read row transforms can be limited at the source before reading.
        var direct = !hasCustom && !hasRowFilter && !hasComputed && filtersPushable;
        var maxScan = Math.Max(limit, _previewOptions.MaxScanRows);
        var minExtractRows = Math.Max(0, _previewOptions.AutoBuildExtractMinRows);
        // Direct previews normally push down LIMIT = page size. To decide whether a background
        // extract is worthwhile, read up to the configured row threshold (bounded) once on a
        // cache miss; when auto-build is off keep the original fast LIMIT. The preview response
        // still returns only `limit` rows.
        var probeForExtract = direct && extractEligible && _previewOptions.AutoBuildExtract && minExtractRows > 0;
        var scan = direct
            ? (probeForExtract ? Math.Max(limit, minExtractRows) : limit)
            : maxScan;

        var (table, scanTruncated) = await _database.ReadLimitedAsync(
            ds, effective, types, optional, rowSecurity, scan, cancellationToken).ConfigureAwait(false);
        // Threshold applies to the extracted (source-side) row count, before post-read transforms.
        var rawRowCount = table.Rows.Count;
        var extractLargeEnough = extractEligible &&
            (minExtractRows <= 0 || scanTruncated || rawRowCount >= minExtractRows);

        var warnings = new List<string>(table.Warnings);
        if (!direct)
        {
            table = ApplyComputedColumns(table, ds, effective, types);
            table = ApplyPostProcessing(table, ds, effective, types, optional, Role);
            if (hasCustom)
                table = ApplyCustomSqlOnRaw(table, SqlText.Substitute(ds.CustomSql!, effective, types), ds.Name);
            if (scanTruncated)
                warnings.Add(
                    $"数据量较大：预览仅扫描了前 {scan:N0} 行源数据，结果可能不完整；请添加筛选条件或为数据源设置行数上限。");
        }
        else
        {
            table = ApplySelectedColumns(table, ds);
        }

        var truncated = scanTruncated || table.Rows.Count > limit;
        var rows = table.Rows.Take(limit).Select(r => r.Select(ToJsonValue).ToArray()).ToList();
        return new PreviewInfo
        {
            Columns = table.Columns,
            Rows = rows,
            // The total is only unknown when we stopped before the end of the result.
            TotalRows = truncated && (direct || scanTruncated) ? null : table.Rows.Count,
            Truncated = truncated,
            Warnings = warnings,
            ExtractEligible = extractEligible,
            ExtractStale = extractStale,
            ExtractLargeEnough = extractLargeEnough
        };
    }

    /// <summary>
    /// Serves a preview from the persistent DuckDB/Parquet extract: the view replays computed
    /// columns, column selection, RowFilterSql and CustomSql for the current parameters, then
    /// DuckDB returns only the requested page of rows.
    /// </summary>
    private PreviewInfo ReadExtractPreview(DataSourceDefinition ds, ColumnarExtractInfo info, int limit,
        IReadOnlyDictionary<string, string>? parameters)
    {
        using var db = new DuckDbSession(allowExternalAccess: true, tempDirectory: _extracts.TempDirectory);
        var (view, _) = BuildExtractSourceView(db, ds, info, parameters);
        var (columns, rows) = db.Table($"SELECT * FROM {DuckDbSession.Q(view)} LIMIT {limit + 1}");
        var truncated = rows.Count > limit;
        var warnings = new List<string>();
        if (rows.Count == 0)
            warnings.Add($"数据源「{ds.Name}」的查询没有返回数据。");
        return new PreviewInfo
        {
            Columns = columns.Select(column => new ColumnInfo { Name = column.Name, Type = column.Type }).ToList(),
            Rows = rows.Take(limit).Select(row => row.Select(ToJsonValue).ToArray()).ToList(),
            TotalRows = truncated ? null : rows.Count,
            Truncated = truncated,
            Warnings = warnings,
            FromCache = true,
            CacheAt = ColumnarExtractStore.LastUpdated(info),
            ExtractEligible = true,
            ExtractLargeEnough = true
        };
    }

    public static object? ToJsonValue(object? v) => v switch
    {
        DateTime d => d.TimeOfDay == TimeSpan.Zero
            ? d.ToString("yyyy-MM-dd")
            : d.ToString("yyyy-MM-dd HH:mm:ss"),
        TimeSpan t => t.ToString(@"hh\:mm\:ss"),
        double d => Math.Round(d, 6),
        _ => v
    };

    private static string CellText(IXLCell cell)
    {
        try { return cell.GetFormattedString(); }
        catch { return cell.Value.ToString(); }
    }

    private static object? CellValue(IXLCell cell)
    {
        try
        {
            if (cell.DataType == XLDataType.Blank) return null;
            if (cell.DataType == XLDataType.DateTime) return cell.GetDateTime();
            if (cell.DataType == XLDataType.Number) return cell.GetDouble();
            if (cell.DataType == XLDataType.Boolean) return cell.GetBoolean();
            return cell.GetFormattedString().Trim();
        }
        catch
        {
            return null;
        }
    }

    private static List<string> MakeUnique(List<string> names)
    {
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>(names.Count);
        foreach (var raw in names)
        {
            var name = raw;
            if (seen.TryGetValue(name, out var n))
            {
                n++;
                seen[name] = n;
                name = $"{raw}_{n}";
            }
            else seen[name] = 1;
            result.Add(name);
        }
        return result;
    }

    private static readonly string[] DefaultTotalKeywords = { "合计", "总计", "小计" };

    /// <summary>
    /// A row is a totals row when one of its first four cells equals (or starts with) one of the
    /// configured keywords. Datasources can replace the built-in 合计 / 总计 / 小计 list.
    /// </summary>
    private static bool LooksLikeTotal(object?[] row, List<string>? configured)
    {
        var keywords = (configured ?? new List<string>())
            .Select(RemoveSpaces)
            .Where(keyword => keyword.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(20)
            .ToList();
        if (keywords.Count == 0) keywords = DefaultTotalKeywords.ToList();

        foreach (var v in row.Take(4))
        {
            if (v is not string s) continue;
            var text = RemoveSpaces(s);
            if (text.Length == 0) continue;
            if (keywords.Any(keyword => text.Equals(keyword, StringComparison.OrdinalIgnoreCase) ||
                                        text.StartsWith(keyword, StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        return false;
    }

    private static string RemoveSpaces(string? value) =>
        (value ?? "").Replace(" ", "").Replace("\u3000", "").Trim();

    private static string InferType(List<object?> values)
    {
        var nonNull = values.Where(v => v is not null).ToList();
        if (nonNull.Count == 0) return "Text";
        if (nonNull.All(v => v is DateTime)) return "Date";
        if (nonNull.All(v => v is bool)) return "Bool";
        var numeric = nonNull.Count(v => v is double or int or long or decimal);
        if (numeric >= nonNull.Count * 0.9 && numeric > 0) return "Number";
        return "Text";
    }

    private static object? Coerce(object? value, string type)
    {
        if (value is null) return null;
        if (type == "Number")
        {
            if (value is double d) return d;
            if (value is DateTime) return null;
            if (double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture)?.Replace(",", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out var p)) return p;
            return null;
        }
        if (type == "Date")
        {
            if (value is DateTime dt) return dt;
            if (double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out var serial))
                return DateTime.FromOADate(serial);
            if (DateTime.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out var parsed)) return parsed;
            return null;
        }
        if (type == "Time")
        {
            if (value is TimeSpan span) return span;
            if (value is DateTime moment) return moment.TimeOfDay;
            var text = Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim() ?? "";
            if (TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var parsedTime)) return parsedTime;
            if (double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var fraction) && fraction < 1)
                return TimeSpan.FromDays(fraction);
            return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedMoment)
                ? parsedMoment.TimeOfDay
                : null;
        }
        if (type == "Timestamp")
        {
            if (value is DateTime stamp) return stamp;
            var text = Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim() ?? "";
            if (double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var serial))
                return DateTime.FromOADate(serial);
            return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedStamp)
                ? parsedStamp
                : null;
        }
        if (type == "Bool")
        {
            if (value is bool flag) return flag;
            return Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim().ToLowerInvariant() switch
            {
                "true" or "1" or "y" or "yes" or "是" => true,
                "false" or "0" or "n" or "no" or "否" => false,
                _ => null
            };
        }
        return value;
    }

    /// <summary>
    /// Adds the configured computed columns right after loading — before column selection,
    /// filters and SQL, so all of them can reference the new columns. The expressions run in
    /// DuckDB, so date / string / numeric functions are available.
    /// </summary>
    private static TableData ApplyComputedColumns(TableData table, DataSourceDefinition ds,
        IReadOnlyDictionary<string, string>? parameters = null,
        IReadOnlyDictionary<string, string>? types = null)
    {
        var configured = (ds.ComputedColumns ?? new List<ComputedColumn>())
            .Where(c => !string.IsNullOrWhiteSpace(c.Name) || !string.IsNullOrWhiteSpace(c.Expression))
            .ToList();
        if (configured.Count == 0) return table;

        var computed = new List<ComputedColumn>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in configured)
        {
            var name = (column.Name ?? "").Trim();
            if (name.Length == 0)
                throw new InvalidOperationException($"数据源「{ds.Name}」有计算列缺少列名。");
            if (name.Length > 60)
                throw new InvalidOperationException($"数据源「{ds.Name}」的计算列名太长：{name}");
            if (!seen.Add(name))
                throw new InvalidOperationException($"数据源「{ds.Name}」的计算列「{name}」重复。");
            if (table.Columns.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"数据源「{ds.Name}」的计算列「{name}」与已有列重名。");

            var expression = SqlGuard.ValidateExpression(
                SqlText.Substitute(column.Expression, parameters, types), $"计算列「{name}」");
            computed.Add(new ComputedColumn
            {
                Name = name,
                Expression = expression,
                Format = string.IsNullOrWhiteSpace(column.Format) ? null : column.Format!.Trim()
            });
        }

        try
        {
            using var db = new DuckDbSession();
            db.EnsureTable("__cols", table);
            var projection = string.Join(", ", computed.Select(c =>
                $"{c.Expression} AS {DuckDbSession.Q(c.Name)}"));
            var (columns, rows) = db.Table($"SELECT *, {projection} FROM \"__cols\"");

            var result = new TableData { Name = table.Name };
            result.Warnings.AddRange(table.Warnings);
            result.Columns.AddRange(columns.Select(c => new ColumnInfo { Name = c.Name, Type = c.Type }));
            result.Rows.AddRange(rows);

            foreach (var column in computed)
            {
                var index = result.Columns.FindIndex(c =>
                    string.Equals(c.Name, column.Name, StringComparison.OrdinalIgnoreCase));
                if (index >= 0 && column.Format is not null) result.Columns[index].Format = column.Format;
            }
            return DropInternalRow(result);
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"数据源「{ds.Name}」的计算列执行失败：{ex.Message}", ex);
        }
    }

    private static TableData ApplySelectedColumns(TableData table, DataSourceDefinition ds)
    {
        if (ds.SelectedColumns is not { Count: > 0 }) return table;
        var selected = ds.SelectedColumns
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .ToList();
        var keepIdx = new List<int>();
        foreach (var name in selected)
        {
            var idx = table.Columns.FindIndex(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) keepIdx.Add(idx);
            else table.Warnings.Add($"列选择中未找到列：{name}");
        }
        if (keepIdx.Count == 0)
            throw new InvalidOperationException("所选列在数据源中均不存在。");
        var newCols = keepIdx.Select(i => table.Columns[i]).ToList();
        var newRows = table.Rows.Select(r =>
        {
            var nr = new object?[keepIdx.Count];
            for (var k = 0; k < keepIdx.Count; k++) nr[k] = keepIdx[k] < r.Length ? r[keepIdx[k]] : null;
            return nr;
        }).ToList();
        return new TableData { Name = table.Name, Columns = newCols, Rows = newRows, Warnings = table.Warnings };
    }

    private static TableData ApplyPostProcessing(TableData table, DataSourceDefinition ds,
        IReadOnlyDictionary<string, string>? parameters = null,
        IReadOnlyDictionary<string, string>? types = null,
        IReadOnlySet<string>? optional = null,
        string? role = null)
    {
        // 0) Row-level security — before column selection, because a clause may reference a column
        // that the reader is not showing.
        var clauses = Security.RowSecurity.Clauses(ds, role);
        if (clauses.Count > 0)
        {
            table = ApplyRowFilterSql(table, "(" + string.Join(") AND (", clauses) + ")");
        }

        // 1) Column selection
        table = ApplySelectedColumns(table, ds);

        // 2) In-memory filters — a filter that only uses an optional parameter left empty is skipped,
        // so "全部" means no filter instead of comparing against ''.
        if (ds.Filters != null && ds.Filters.Count > 0)
        {
            var candidates = new HashSet<string>(optional ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            if (types is not null)
                foreach (var pair in types)
                    if (string.Equals((pair.Value ?? "").Trim(), "enum", StringComparison.OrdinalIgnoreCase))
                        candidates.Add(pair.Key);
            var withoutValue = candidates
                .Where(name => SqlText.IsUnsetOrAll(name, parameters, types, optional))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var active = withoutValue.Count == 0
                ? ds.Filters
                : ds.Filters.Where(filter =>
                    !SqlText.References(filter.Value).Any(name => withoutValue.Contains(name))).ToList();

            if (active.Count > 0)
                table.Rows = table.Rows.Where(row => RowMatchesFilters(table, row, active, parameters)).ToList();
        }

        // 3) RowFilterSql via temp DuckDB
        if (!string.IsNullOrWhiteSpace(ds.RowFilterSql))
        {
            // An optional-only fragment can collapse to nothing → no filtering at all.
            var where = SqlText.WhereFragment(ds.RowFilterSql!, parameters, types, optional);
            if (!string.IsNullOrWhiteSpace(where)) table = ApplyRowFilterSql(table, where);
        }

        return table;
    }

    private static bool RowMatchesFilters(TableData table, object?[] row, List<FilterDefinition> filters,
        IReadOnlyDictionary<string, string>? parameters = null)
    {
        foreach (var f in filters)
        {
            if (string.IsNullOrWhiteSpace(f.Field)) continue;
            var idx = table.IndexOf(f.Field);
            if (idx < 0) continue;
            var val = idx < row.Length ? row[idx] : null;
            var op = (f.Operator ?? "=").Trim().ToLowerInvariant();
            var raw = SqlText.Expand(f.Value, parameters).Trim();
            if (!MatchOne(val, table.Columns[idx].Type, op, raw)) return false;
        }
        return true;
    }

    private static bool MatchOne(object? val, string type, string op, string raw)
    {
        if (op == "isnull") return val is null;
        if (op == "notnull") return val is not null;
        // Never compare DateTime values via the current culture ("2025/11/18 0:00:00") — the
        // filter value is almost always an ISO date, so compare ISO text or real dates.
        var s = val switch
        {
            DateTime d => d.TimeOfDay == TimeSpan.Zero
                ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                : d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            TimeSpan t => t.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture),
            _ => val?.ToString() ?? ""
        };
        if (op == "contains") return s.IndexOf(raw, StringComparison.OrdinalIgnoreCase) >= 0;
        if (op == "notcontains") return s.IndexOf(raw, StringComparison.OrdinalIgnoreCase) < 0;
        if (op == "startswith") return s.StartsWith(raw, StringComparison.OrdinalIgnoreCase);
        if (op is "in" or "notin")
        {
            var parts = raw.Split(new[] { ',', '，', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var hit = parts.Any(p => MatchesOne(p, val, s));
            return op == "in" ? hit : !hit;
        }
        // comparisons
        if (type == "Number" && val is double vd && double.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var nd))
        {
            return op switch
            {
                "=" => Math.Abs(vd - nd) < 1e-9,
                "!=" => Math.Abs(vd - nd) >= 1e-9,
                ">" => vd > nd,
                ">=" => vd >= nd,
                "<" => vd < nd,
                "<=" => vd <= nd,
                _ => false
            };
        }
        // dates and timestamps: compare the date part when the filter value is a plain date
        if (val is DateTime dateValue && ParseLooseDate(raw) is { } target)
        {
            var dateOnly = !raw.Contains(':');
            var left = dateOnly ? dateValue.Date : dateValue;
            var right = dateOnly ? target.Date : target;
            var dateCmp = left.CompareTo(right);
            return op switch
            {
                "=" => dateCmp == 0,
                "!=" => dateCmp != 0,
                ">" => dateCmp > 0,
                ">=" => dateCmp >= 0,
                "<" => dateCmp < 0,
                "<=" => dateCmp <= 0,
                _ => false
            };
        }

        // Text columns holding dates: compare the parsed dates so "2025/11/18" matches "2025-11-18".
        if (LooksLikeDate(s) && LooksLikeDate(raw) && ParseLooseDate(s) is { } leftText && ParseLooseDate(raw) is { } rightText)
        {
            var textDateCmp = (raw.Contains(':') ? leftText : leftText.Date)
                .CompareTo(raw.Contains(':') ? rightText : rightText.Date);
            return op switch
            {
                "=" => textDateCmp == 0,
                "!=" => textDateCmp != 0,
                ">" => textDateCmp > 0,
                ">=" => textDateCmp >= 0,
                "<" => textDateCmp < 0,
                "<=" => textDateCmp <= 0,
                _ => false
            };
        }

        // default string compare
        var cmp = string.Compare(s, raw, StringComparison.OrdinalIgnoreCase);
        return op switch
        {
            "=" => cmp == 0,
            "!=" => cmp != 0,
            ">" => cmp > 0,
            ">=" => cmp >= 0,
            "<" => cmp < 0,
            "<=" => cmp <= 0,
            _ => false
        };
    }

    /// <summary>One value of an IN list matches — text, number or (date-only) date.</summary>
    private static bool MatchesOne(string part, object? value, string text)
    {
        if (string.Equals(text, part, StringComparison.OrdinalIgnoreCase)) return true;
        if (double.TryParse(part, out var number) && value is double current && Math.Abs(current - number) < 1e-9)
            return true;
        if (value is DateTime date && ParseLooseDate(part) is { } target)
            return (part.Contains(':') ? date : date.Date) == (part.Contains(':') ? target : target.Date);
        return false;
    }

    private static readonly string[] DateFormats =
    {
        "yyyy-MM-dd", "yyyy-M-d", "yyyy/MM/dd", "yyyy/M/d",
        "yyyy-MM-dd HH:mm:ss", "yyyy-M-d H:m:s", "yyyy-MM-dd HH:mm", "yyyy-M-d H:m",
        "yyyy/MM/dd HH:mm:ss", "yyyy/M/d H:m:s", "yyyy/MM/dd HH:mm", "yyyy/M/d H:m",
        "yyyyMMdd"
    };

    private static bool LooksLikeDate(string? text)
    {
        var value = (text ?? "").Trim();
        if (value.Length < 8) return false;
        if (!value.Contains('-') && !value.Contains('/')) return false;
        return value.Count(char.IsDigit) >= 6;
    }

    /// <summary>Parses date / timestamp text in the formats users type into filters.</summary>
    private static DateTime? ParseLooseDate(string? raw)
    {
        var text = (raw ?? "").Trim();
        if (text.Length == 0) return null;
        if (DateTime.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact))
            return exact;
        return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var loose)
            ? loose
            : null;
    }

    private static TableData ApplyRowFilterSql(TableData table, string sqlWhere)
    {
        try
        {
            using var db = new DuckDbSession();
            db.EnsureTable("__src", table);
            var (cols, rows) = db.Table($"SELECT * FROM \"__src\" WHERE {sqlWhere}");
            var newCols = cols.Select(c => new ColumnInfo { Name = c.Name, Type = c.Type }).ToList();
            var newRows = rows.ToList();
            return DropInternalRow(new TableData { Name = table.Name, Columns = newCols, Rows = newRows, Warnings = table.Warnings });
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"SQL筛选执行失败：{ex.Message}", ex);
        }
    }

    private static TableData ApplyCustomSqlOnRaw(TableData raw, string customSql, string name)
    {
        try
        {
            using var db = new DuckDbSession();
            db.EnsureTable("__raw", raw);
            return RunScript(db, customSql, name, raw.Warnings);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"自定义SQL执行失败：{ex.Message}", ex);
        }
    }

    /// <summary>
    /// Runs a datasource SQL script: every statement except the last executes as a command
    /// (typically <c>CREATE TEMP TABLE ... AS SELECT ...</c>), the last one must return rows.
    /// </summary>
    private static TableData RunScript(DuckDbSession db, string sql, string name, IReadOnlyList<string>? warnings)
    {
        var statements = SqlGuard.ValidateScript(sql, $"数据源「{name}」");
        for (var i = 0; i < statements.Count - 1; i++)
            db.ExecuteScript(statements[i]);

        var (columns, rows) = db.Table(statements[^1]);
        var table = new TableData { Name = name };
        if (warnings is not null) table.Warnings.AddRange(warnings);
        table.Columns.AddRange(columns.Select(c => new ColumnInfo { Name = c.Name, Type = c.Type }));
        table.Rows.AddRange(rows);
        return DropInternalRow(table);
    }

    /// <summary>
    /// <c>SELECT *</c> over the temporary DuckDB table also returns the internal
    /// source-order column. Strip it so it never reaches previews, metrics, tables
    /// or another <see cref="DuckDbSession.EnsureTable"/> call (which would add a
    /// second column with the same name).
    /// </summary>
    private static TableData DropInternalRow(TableData table)
    {
        var keep = new List<int>();
        for (var i = 0; i < table.Columns.Count; i++)
        {
            if (!string.Equals(table.Columns[i].Name, DuckDbSession.RowColumn, StringComparison.OrdinalIgnoreCase))
                keep.Add(i);
        }
        if (keep.Count == table.Columns.Count) return table;

        var columns = keep.Select(i => new ColumnInfo
        {
            Name = table.Columns[i].Name,
            Type = table.Columns[i].Type,
            Format = table.Columns[i].Format
        }).ToList();
        var rows = table.Rows.Select(row =>
        {
            var cells = new object?[keep.Count];
            for (var k = 0; k < keep.Count; k++)
                cells[k] = keep[k] < row.Length ? row[keep[k]] : null;
            return cells;
        }).ToList();
        return new TableData { Name = table.Name, Columns = columns, Rows = rows, Warnings = table.Warnings };
    }
}
