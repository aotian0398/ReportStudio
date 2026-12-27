using System.Data.Common;
using System.Diagnostics;
using System.Net.Http;
using System.Net.Sockets;
using ReportStudio.Localization;

namespace ReportStudio;

/// <summary>
/// Turns a caught exception into an API error message. Messages of the engines and validators are
/// written for the user and pass through; messages that come from a database driver, the file
/// system or another service can carry server names, paths, SQL text or credentials, so they are
/// replaced with a generic message plus a trace id and logged in full.
/// </summary>
public static class ApiError
{
    private static ILogger? _logger;

    /// <summary>Wires the logger used for the full exception detail (called once at startup).</summary>
    public static void Configure(ILogger logger) => _logger = logger;

    public static string Safe(Exception ex)
    {
        if (!IsInfrastructure(ex)) return ex.Message;

        _logger?.LogWarning(ex, "Infrastructure error surfaced through an API error message");
        var message = Loc.T("数据源或外部服务出错，详情请查看服务端日志。");
        var traceId = Activity.Current?.Id;
        return string.IsNullOrEmpty(traceId) ? message : $"{message}（{traceId}）";
    }

    /// <summary>True when the exception — or anything it wraps — came from outside the application.</summary>
    private static bool IsInfrastructure(Exception? ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                // A missing datasource file is a user-facing validation error, not a leak.
                case FileNotFoundException:
                case DirectoryNotFoundException:
                    continue;
                case DbException:
                case IOException:
                case SocketException:
                case TimeoutException:
                case UnauthorizedAccessException:
                case HttpRequestException:
                    return true;
                default:
                    if (current.GetType().Name.Contains("DuckDB", StringComparison.Ordinal)) return true;
                    continue;
            }
        }

        return false;
    }
}
