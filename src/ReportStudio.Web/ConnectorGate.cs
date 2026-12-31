using ReportStudio.Data.Providers;
using ReportStudio.Features;
using ReportStudio.Models;

namespace ReportStudio;

/// <summary>Gates the enterprise connector pack behind the <c>connectors.enterprise</c> feature flag.</summary>
internal static class ConnectorGate
{
    public const string FeatureKey = "connectors.enterprise";

    public static string? Error(string? type, FeatureFlagService features)
    {
        if (!DataSourceProviders.IsEnterprise(type)) return null;
        if (features.IsEnabled(FeatureKey)) return null;
        return $"数据库连接器未开启：{DataSourceProviders.Normalize(type)}";
    }

    public static IResult? Guard(string? type, FeatureFlagService features)
    {
        var error = Error(type, features);
        return error is null ? null : Results.BadRequest(new { error });
    }

    public static IResult? Guard(DataSourceDefinition? definition, FeatureFlagService features) =>
        definition is null ? null : Guard(definition.Type, features);
}
