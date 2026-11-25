using ReportStudio.Storage.Persistence;

namespace ReportStudio;

/// <summary>
/// Maps a stale-definition write to HTTP 409. The client can then reload the definition and
/// retry instead of silently overwriting the edit it never saw.
/// </summary>
public static class DefinitionConflictFilter
{
    public static TBuilder WithDefinitionConflicts<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.AddEndpointFilter(async (invocation, next) =>
        {
            try
            {
                return await next(invocation);
            }
            catch (DefinitionConflictException ex)
            {
                return Results.Json(new
                {
                    error = ex.Message,
                    kind = ex.Kind.ToString(),
                    id = ex.Id,
                    currentVersion = ex.CurrentVersion
                }, statusCode: StatusCodes.Status409Conflict);
            }
        });
        return builder;
    }
}
