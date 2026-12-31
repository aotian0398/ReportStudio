using ReportStudio.Storage;

namespace ReportStudio.Features;

/// <summary>
/// Lifecycle metadata declared in code for one feature flag. Flags are born in code with an
/// owner, a creation date, an expiry date and a cleanup note; expired flags fail the lifecycle
/// check until the flag and its branches are removed. <c>docs/features.json</c> mirrors this
/// list and a test keeps the two in sync.
/// </summary>
public sealed class FeatureFlagDefinition
{
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public bool DefaultEnabled { get; init; }
    public string Owner { get; init; } = "";
    public DateTime CreatedAt { get; init; }
    public DateTime? ExpiresAt { get; init; }
    public string Cleanup { get; init; } = "";
}

/// <summary>A flag definition joined with its current state and override metadata.</summary>
public sealed class FeatureFlagState
{
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public bool Enabled { get; init; }
    public bool DefaultEnabled { get; init; }
    public bool Expired { get; init; }
    public string Owner { get; init; } = "";
    public DateTime CreatedAt { get; init; }
    public DateTime? ExpiresAt { get; init; }
    public string Cleanup { get; init; } = "";
    public DateTime? UpdatedAt { get; init; }
    public string? UpdatedBy { get; init; }
}

/// <summary>A persisted toggle for one flag.</summary>
public sealed class FeatureFlagOverride
{
    public bool Enabled { get; set; }
    public DateTime UpdatedAt { get; set; }
    public string? UpdatedBy { get; set; }
}

/// <summary>Built-in feature flag catalog (source of truth for defaults and lifecycle metadata).</summary>
public static class FeatureCatalog
{
    private static readonly DateTime Created = new(2026, 12, 27, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime DefaultExpiry = new(2027, 12, 31, 0, 0, 0, DateTimeKind.Utc);
    private const string PlatformOwner = "platform";

    public static IReadOnlyList<FeatureFlagDefinition> All { get; } = new List<FeatureFlagDefinition>
    {
        new()
        {
            Key = "ui.datasource-batch-match",
            Name = "数据源文件夹批量匹配",
            Description = "数据源列表中的「文件夹批量匹配」入口。",
            DefaultEnabled = true,
            Owner = PlatformOwner,
            CreatedAt = Created,
            ExpiresAt = DefaultExpiry,
            Cleanup = "移除开关及数据源页按钮上的判断"
        },
        new()
        {
            Key = "ui.project-grants",
            Name = "成员项目权限",
            Description = "成员的项目 / 文件夹级授权管理界面。",
            DefaultEnabled = true,
            Owner = PlatformOwner,
            CreatedAt = Created,
            ExpiresAt = DefaultExpiry,
            Cleanup = "移除开关及成员管理页的授权区域"
        },
        new()
        {
            Key = "charts.registry",
            Name = "图表注册表",
            Description = "图表类型注册表、能力声明与配置兼容层。",
            DefaultEnabled = true,
            Owner = PlatformOwner,
            CreatedAt = Created,
            ExpiresAt = DefaultExpiry,
            Cleanup = "移除开关，保留注册表"
        },
        new()
        {
            Key = "notify.webhooks",
            Name = "通知 Webhook",
            Description = "钉钉 / 飞书 / 通用 Webhook 通知渠道。",
            DefaultEnabled = false,
            Owner = PlatformOwner,
            CreatedAt = Created,
            ExpiresAt = DefaultExpiry,
            Cleanup = "移除开关，保留通知渠道"
        },
        new()
        {
            Key = "embed.share",
            Name = "嵌入与分享",
            Description = "匿名分享链接与嵌入令牌。",
            DefaultEnabled = false,
            Owner = PlatformOwner,
            CreatedAt = Created,
            ExpiresAt = DefaultExpiry,
            Cleanup = "移除开关，保留嵌入令牌接口"
        },
        new()
        {
            Key = "connectors.enterprise",
            Name = "政企数据库连接器",
            Description = "达梦 / 人大金仓 / OceanBase 等企业数据库连接器。",
            DefaultEnabled = false,
            Owner = PlatformOwner,
            CreatedAt = Created,
            ExpiresAt = DefaultExpiry,
            Cleanup = "移除开关，保留连接器"
        },
        new()
        {
            Key = "cli.content-as-code",
            Name = "Content-as-Code CLI",
            Description = "validate / lint / deploy 命令行工具。",
            DefaultEnabled = false,
            Owner = PlatformOwner,
            CreatedAt = Created,
            ExpiresAt = DefaultExpiry,
            Cleanup = "移除开关，保留 CLI"
        }
    };

    public static FeatureFlagDefinition? Find(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        return All.FirstOrDefault(flag => string.Equals(flag.Key, key.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Lifecycle rules: every flag needs a key, name, owner, creation date and cleanup note; an
    /// expiry must be after creation; and a flag past its expiry has to be cleaned up and removed.
    /// </summary>
    public static IReadOnlyList<string> Validate(DateTime now)
    {
        var problems = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var flag in All)
        {
            if (string.IsNullOrWhiteSpace(flag.Key)) problems.Add("flag key is empty");
            else if (!seen.Add(flag.Key)) problems.Add($"duplicate flag key: {flag.Key}");
            if (string.IsNullOrWhiteSpace(flag.Name)) problems.Add($"{flag.Key}: name is empty");
            if (string.IsNullOrWhiteSpace(flag.Owner)) problems.Add($"{flag.Key}: owner is empty");
            if (flag.CreatedAt == default) problems.Add($"{flag.Key}: createdAt is missing");
            if (string.IsNullOrWhiteSpace(flag.Cleanup)) problems.Add($"{flag.Key}: cleanup note is empty");
            if (flag.ExpiresAt is { } expiry)
            {
                if (expiry <= flag.CreatedAt) problems.Add($"{flag.Key}: expiresAt must be after createdAt");
                if (expiry <= now) problems.Add($"{flag.Key}: expired at {expiry:yyyy-MM-dd}; clean it up and remove the flag");
            }
        }
        return problems;
    }
}

/// <summary>Storage for feature flag overrides (JSON file by default, PostgreSQL for multi-instance).</summary>
public interface IFeatureFlagRepository
{
    IReadOnlyDictionary<string, FeatureFlagOverride> Load();
    void Save(string key, bool enabled, DateTime updatedAt, string? updatedBy);
}

public sealed class JsonFeatureFlagRepository : IFeatureFlagRepository
{
    private sealed class Document
    {
        public Dictionary<string, FeatureFlagOverride> Overrides { get; set; } = new();
    }

    private readonly string _file;

    public JsonFeatureFlagRepository(string file) => _file = file;

    public string FilePath => _file;

    public IReadOnlyDictionary<string, FeatureFlagOverride> Load()
    {
        var document = Json.Read<Document>(_file);
        var result = new Dictionary<string, FeatureFlagOverride>(StringComparer.OrdinalIgnoreCase);
        if (document?.Overrides is null) return result;
        foreach (var pair in document.Overrides) result[pair.Key] = pair.Value;
        return result;
    }

    public void Save(string key, bool enabled, DateTime updatedAt, string? updatedBy)
    {
        var overrides = new Dictionary<string, FeatureFlagOverride>(Load(), StringComparer.OrdinalIgnoreCase)
        {
            [key] = new FeatureFlagOverride { Enabled = enabled, UpdatedAt = updatedAt, UpdatedBy = updatedBy }
        };
        Json.Write(_file, new Document { Overrides = overrides });
    }
}

/// <summary>
/// Evaluates feature flags: catalog defaults merged with optional deployment configuration
/// (<c>Features</c> section in appsettings.json / configuration) and persisted runtime overrides.
/// Precedence: runtime override (admin API) &gt; configuration value &gt; catalog default.
/// Registered as a singleton; <see cref="Reload"/> re-reads overrides from storage.
/// </summary>
public sealed class FeatureFlagService
{
    private readonly IFeatureFlagRepository _repository;
    private readonly TimeProvider _clock;
    private readonly IReadOnlyDictionary<string, bool> _configuredDefaults;
    private readonly object _gate = new();
    private readonly Dictionary<string, FeatureFlagOverride> _overrides = new(StringComparer.OrdinalIgnoreCase);

    public FeatureFlagService(IFeatureFlagRepository repository, TimeProvider? clock = null,
        IReadOnlyDictionary<string, bool>? configuredDefaults = null)
    {
        _repository = repository;
        _clock = clock ?? TimeProvider.System;
        _configuredDefaults = configuredDefaults is null
            ? new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, bool>(configuredDefaults, StringComparer.OrdinalIgnoreCase);
        Reload();
    }

    public void Reload()
    {
        var stored = _repository.Load();
        lock (_gate)
        {
            _overrides.Clear();
            foreach (var pair in stored)
            {
                if (FeatureCatalog.Find(pair.Key) is null) continue;
                _overrides[pair.Key] = pair.Value;
            }
        }
    }

    public IReadOnlyList<FeatureFlagState> List()
    {
        lock (_gate) return FeatureCatalog.All.Select(ToState).ToList();
    }

    public FeatureFlagState? Get(string? key)
    {
        var definition = FeatureCatalog.Find(key);
        if (definition is null) return null;
        lock (_gate) return ToState(definition);
    }

    public bool IsEnabled(string key)
    {
        var definition = FeatureCatalog.Find(key);
        if (definition is null) return false;
        lock (_gate)
        {
            if (_overrides.TryGetValue(definition.Key, out var stored) && stored is not null)
                return stored.Enabled;
            return DefaultFor(definition);
        }
    }

    /// <summary>Effective default: the <c>Features</c> configuration value when present, else the catalog default.</summary>
    private bool DefaultFor(FeatureFlagDefinition definition) =>
        _configuredDefaults.TryGetValue(definition.Key, out var configured) ? configured : definition.DefaultEnabled;

    /// <summary>Persists an override for a known flag; returns the new state, or null for an unknown key.</summary>
    public FeatureFlagState? SetEnabled(string? key, bool enabled, string? actor)
    {
        var definition = FeatureCatalog.Find(key);
        if (definition is null) return null;
        var now = _clock.GetUtcNow().UtcDateTime;
        var actorName = string.IsNullOrWhiteSpace(actor) ? null : actor.Trim();
        lock (_gate)
        {
            _repository.Save(definition.Key, enabled, now, actorName);
            _overrides[definition.Key] = new FeatureFlagOverride
            {
                Enabled = enabled,
                UpdatedAt = now,
                UpdatedBy = actorName
            };
            return ToState(definition);
        }
    }

    private FeatureFlagState ToState(FeatureFlagDefinition definition)
    {
        _overrides.TryGetValue(definition.Key, out var stored);
        var now = _clock.GetUtcNow().UtcDateTime;
        var defaultEnabled = DefaultFor(definition);
        return new FeatureFlagState
        {
            Key = definition.Key,
            Name = definition.Name,
            Description = definition.Description,
            Enabled = stored?.Enabled ?? defaultEnabled,
            DefaultEnabled = defaultEnabled,
            Expired = definition.ExpiresAt is { } expiry && expiry <= now,
            Owner = definition.Owner,
            CreatedAt = definition.CreatedAt,
            ExpiresAt = definition.ExpiresAt,
            Cleanup = definition.Cleanup,
            UpdatedAt = stored?.UpdatedAt,
            UpdatedBy = stored?.UpdatedBy
        };
    }
}
