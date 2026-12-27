namespace ReportStudio;

/// <summary>
/// Baseline HTTP hardening for every response: content-type sniffing, framing and referrer
/// policy, a Content-Security-Policy (report-only unless <c>Security:EnforceContentSecurityPolicy</c>
/// is on) and a same-origin check for cookie-authenticated state-changing requests.
/// </summary>
public sealed class SecurityMiddleware
{
    private const string DefaultContentSecurityPolicy =
        "default-src 'self'; img-src 'self' data: blob:; style-src 'self' 'unsafe-inline'; " +
        "script-src 'self'; font-src 'self' data:; connect-src 'self'; object-src 'none'; " +
        "frame-ancestors 'self'; base-uri 'self'; form-action 'self'";

    private readonly RequestDelegate _next;
    private readonly string _contentSecurityPolicy;
    private readonly bool _enforceCsp;
    private readonly bool _verifyOrigin;

    public SecurityMiddleware(RequestDelegate next, IConfiguration config)
    {
        _next = next;
        _contentSecurityPolicy = string.IsNullOrWhiteSpace(config["Security:ContentSecurityPolicy"])
            ? DefaultContentSecurityPolicy
            : config["Security:ContentSecurityPolicy"]!;
        _enforceCsp = config.GetValue("Security:EnforceContentSecurityPolicy", false);
        _verifyOrigin = config.GetValue("Security:VerifyOrigin", true);
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var headers = context.Response.Headers;
        headers["X-Content-Type-Options"] = "nosniff";
        headers["X-Frame-Options"] = "SAMEORIGIN";
        headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
        headers["X-Permitted-Cross-Domain-Policies"] = "none";
        headers[_enforceCsp ? "Content-Security-Policy" : "Content-Security-Policy-Report-Only"] =
            _contentSecurityPolicy;

        if (_verifyOrigin && !IsSafeMethod(context.Request.Method) &&
            context.Request.Path.StartsWithSegments("/api") &&
            context.User?.Identity?.IsAuthenticated == true &&
            !HasApiKey(context.Request) &&
            !IsSameOrigin(context.Request))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { error = "跨站请求被拒绝：Origin 与当前站点不一致。" });
            return;
        }

        await _next(context);
    }

    private static bool IsSafeMethod(string method) =>
        HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method);

    /// <summary>API keys are not ambient credentials, so they are not subject to the origin check.</summary>
    private static bool HasApiKey(HttpRequest request) =>
        request.Headers.ContainsKey("X-Api-Key") ||
        request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Compares the browser-supplied <c>Origin</c> with the host the request was addressed to. Only the
    /// host is compared so a reverse proxy that terminates TLS does not turn same-origin posts into
    /// rejections; a cross-site attacker cannot forge <c>Host</c> or <c>X-Forwarded-Host</c>.
    /// </summary>
    private static bool IsSameOrigin(HttpRequest request)
    {
        var origin = request.Headers.Origin.ToString();
        if (string.IsNullOrWhiteSpace(origin)) return true; // not a browser cross-site post
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false;

        var hosts = new List<string> { request.Host.Host };
        var forwarded = request.Headers["X-Forwarded-Host"].ToString();
        if (!string.IsNullOrWhiteSpace(forwarded))
            hosts.AddRange(forwarded.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(value => value.Split(':')[0]));

        return hosts.Any(host => string.Equals(host, uri.Host, StringComparison.OrdinalIgnoreCase));
    }
}
