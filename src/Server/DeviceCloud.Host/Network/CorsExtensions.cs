using Microsoft.Net.Http.Headers;

namespace DeviceCloud.Host.Network;

/// <summary>
/// Configuration key <c>Network:Cors:AppOrigins</c> (identity.md 14.2, issue 0223): the origins of the Android app, whose
/// WebView calls the server cross-origin. Absent means <see cref="DefaultOrigin"/>; an empty list disables CORS.
/// </summary>
public static class AppCorsSettings
{
    public const string Key = "Network:Cors:AppOrigins";

    public const string DefaultOrigin = "https://localhost";

    /// <summary>The origins as a browser sends them in <c>Origin</c>. Fails fast on a value that is not one.</summary>
    public static IReadOnlyList<string> Read(IConfiguration configuration)
    {
        var section = configuration.GetSection(Key);
        var items = section.GetChildren().Select(c => c.Value ?? "").ToList();
        if (items.Count == 0)
        {
            // An empty JSON array or an empty environment variable leave the key without value; an absent one leaves no key.
            if (!configuration.AsEnumerable().Any(kv => string.Equals(kv.Key, Key, StringComparison.OrdinalIgnoreCase)))
                return [DefaultOrigin];
            if (string.IsNullOrEmpty(section.Value))
                return [];
            items.Add(section.Value);
        }
        return [.. items.Select(Normalize).Distinct()];
    }

    private static string Normalize(string text)
    {
        var separator = text.IndexOf("://", StringComparison.Ordinal);
        if (separator < 0
            || text.AsSpan(separator + 3).IndexOfAny("/?#@*\\ ") >= 0
            || !Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new InvalidOperationException(
                $"{Key} contains '{text}', which is not an origin: write scheme://host[:port] with http or https, " +
                $"without path (no trailing slash either), query or wildcard, for example {DefaultOrigin}.");
        var host = uri.HostNameType == UriHostNameType.IPv6 ? uri.Host : uri.IdnHost;
        return (uri.IsDefaultPort ? $"{uri.Scheme}://{host}" : $"{uri.Scheme}://{host}:{uri.Port}").ToLowerInvariant();
    }
}

public static class CorsExtensions
{
    private static readonly string[] Methods = ["GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS"];

    private static readonly string[] RequestHeaders =
        ["Authorization", "Content-Type", "If-Match", "If-None-Match", "Range", "Tus-Resumable", "Upload-Length", "Upload-Offset", "Upload-Metadata", "Upload-Defer-Length"];

    private static readonly string[] ExposedHeaders =
        ["ETag", "Location", "Retry-After", "Content-Range", "Accept-Ranges", "Content-Length", "Upload-Offset", "Upload-Length", "Upload-Expires",
         "Tus-Resumable", "Tus-Version", "Tus-Extension", "Tus-Max-Size", "DeviceCloud-Upload-Result",
         // Why a tus upload was rejected, and the server clock the link code countdown is measured with.
         "Upload-Error", "Date"];

    /// <summary>
    /// CORS without credentials for the app origins, only on the routes that admit Bearer or no authentication: never on the
    /// ones with a cookie (<c>/connect/authorize</c>, <c>/api/auth/login</c>, <c>/api/auth/consent</c>). It goes before the
    /// authentication and the rate limiter, so a preflight answers 204 without either and the errors are readable.
    /// </summary>
    public static WebApplication UseDeviceCloudCors(this WebApplication app)
    {
        var origins = AppCorsSettings.Read(app.Configuration).ToArray();
        if (origins.Length == 0)
            return app;

        app.UseWhen(IsAppRoute, branch => branch.UseAppCors(origins, Methods));
        // Content tickets are only read cross-origin.
        app.UseWhen(IsContentRead, branch => branch.UseAppCors(origins, [HttpMethods.Get, HttpMethods.Head]));
        return app;
    }

    private static void UseAppCors(this IApplicationBuilder branch, string[] origins, string[] methods)
    {
        // The answer depends on Origin even when it gets no CORS header, and the framework only says so with several origins.
        branch.Use((context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                var response = context.Response.Headers;
                if (!response.GetCommaSeparatedValues(HeaderNames.Vary).Contains(HeaderNames.Origin, StringComparer.OrdinalIgnoreCase))
                    response.Append(HeaderNames.Vary, HeaderNames.Origin);
                return Task.CompletedTask;
            });
            return next(context);
        });
        branch.UseCors(policy => policy
            .WithOrigins(origins)
            .WithMethods(methods)
            .WithHeaders(RequestHeaders)
            .WithExposedHeaders(ExposedHeaders)
            .SetPreflightMaxAge(TimeSpan.FromMinutes(10)));
        branch.Use((context, next) => AnswerFailuresAsync(context, next, origins));
    }

    /// <summary>
    /// Kestrel does not run <c>OnStarting</c> when the application throws, so its 500 would have no CORS header and the app
    /// would take it for a network failure and retry. For an app origin the failure is answered here, inside CORS. Other
    /// requests behave as without this middleware.
    /// </summary>
    private static async Task AnswerFailuresAsync(HttpContext context, RequestDelegate next, string[] origins)
    {
        var origin = context.Request.Headers.Origin.ToString();
        if (!origins.Contains(origin, StringComparer.OrdinalIgnoreCase))
        {
            await next(context);
            return;
        }

        try
        {
            await next(context);
        }
        catch (Exception e) when (!context.Response.HasStarted
            && !(e is OperationCanceledException && context.RequestAborted.IsCancellationRequested))
        {
            // BadHttpRequestException carries the status Kestrel would answer with (413, 400...).
            var status = e is BadHttpRequestException bad ? bad.StatusCode : StatusCodes.Status500InternalServerError;
            if (status >= StatusCodes.Status500InternalServerError)
            {
                // The route pattern, not the path: a path can carry a content ticket.
                context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(CorsExtensions).FullName!)
                    .LogError(e, "Unhandled exception in {Method} {Route}", context.Request.Method,
                        (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText);
            }
            context.Response.Clear();
            await Results.Problem(statusCode: status).ExecuteAsync(context);
        }
    }

    private static bool IsAppRoute(HttpContext context)
    {
        var path = context.Request.Path;
        if (path.StartsWithSegments("/api"))
            return !path.StartsWithSegments("/api/auth/login") && !path.StartsWithSegments("/api/auth/consent")
                && !path.StartsWithSegments("/api/content");
        return path.StartsWithSegments("/connect/token") || path.StartsWithSegments("/connect/revoke")
            || path.StartsWithSegments("/connect/userinfo") || path.StartsWithSegments("/.well-known")
            || path.StartsWithSegments("/uploads");
    }

    private static bool IsContentRead(HttpContext context)
    {
        var request = context.Request;
        if (!request.Path.StartsWithSegments("/api/content"))
            return false;
        var method = HttpMethods.IsOptions(request.Method)
            ? request.Headers.AccessControlRequestMethod.ToString()
            : request.Method;
        return HttpMethods.IsGet(method) || HttpMethods.IsHead(method);
    }
}
