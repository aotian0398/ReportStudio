using ReportStudio.Features;

namespace ReportStudio;

public sealed class FeatureToggleRequest
{
    public bool Enabled { get; set; }
}

/// <summary>
/// Feature flag surface for the SPA. Any authenticated tenant member may read the evaluated
/// flags; only the admin API (<c>/api/admin/features</c>) may toggle overrides.
/// </summary>
public static class FeatureApi
{
    public static void MapFeatureApi(this WebApplication app)
    {
        var api = app.MapGroup("/api/features");

        api.MapGet("", (FeatureFlagService features) =>
        {
            var list = features.List();
            return Results.Ok(new
            {
                flags = list.ToDictionary(item => item.Key, item => item.Enabled, StringComparer.OrdinalIgnoreCase),
                definitions = list
            });
        });
    }
}
