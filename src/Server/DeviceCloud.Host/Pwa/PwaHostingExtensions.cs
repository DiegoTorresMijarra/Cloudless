using Microsoft.Extensions.FileProviders;

namespace DeviceCloud.Host.Pwa;

/// <summary>
/// Serves the output of <c>ng build</c> (<c>dist/devicecloud-pwa/browser</c>) on the same origin as the API (issue 0035, Q30),
/// with the fallback of the SPA to <c>index.html</c> and the CSP of pwa.md section 12.
/// <list type="bullet">
/// <item>Without <c>Pwa:RootPath</c> nothing is served (development and the integration tests that do not build the PWA).
/// The image sets it to <c>/app/pwa</c>.</item>
/// <item>With <c>Pwa:RootPath</c> but no <c>index.html</c> in it the Host does not start: a broken image or a wrong path is
/// never hidden behind 404s.</item>
/// <item>Only GET and HEAD that no endpoint matched and that are not under a reserved prefix reach the PWA. The reserved
/// prefixes (<c>/api</c>, <c>/connect</c>, <c>/uploads</c>, <c>/.well-known</c>, <c>/health</c>, <c>/metrics</c>) never fall back
/// to the SPA and keep the headers of the server.</item>
/// <item>The files of the service worker are never cached and answer 404 when missing (no fallback).</item>
/// </list>
/// </summary>
public static class PwaHostingExtensions
{
    public const string RootPathKey = "Pwa:RootPath";

    /// <summary>pwa.md section 12, with the user decision of 2026-12-01 (base-uri 'self', Trusted Types policy devicecloud-sw).</summary>
    public const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' blob: data:; media-src 'self'; " +
        "connect-src 'self'; font-src 'self'; object-src 'none'; frame-src 'self'; base-uri 'self'; form-action 'self'; " +
        "frame-ancestors 'none'; require-trusted-types-for 'script'; trusted-types angular angular#bundler devicecloud-sw";

    private const string IndexFile = "index.html";

    private static readonly PathString[] ReservedPrefixes =
        ["/api", "/connect", "/uploads", "/mcp", "/.well-known", "/health", "/metrics"];

    private static readonly HashSet<string> ServiceWorkerFiles = new(StringComparer.Ordinal)
        { "/ngsw.json", "/ngsw-worker.js", "/safety-worker.js", "/worker-basic.min.js" };

    public static WebApplication UseDeviceCloudPwa(this WebApplication app)
    {
        var rootPath = app.Configuration[RootPathKey];
        if (string.IsNullOrWhiteSpace(rootPath))
            return app;

        var fullPath = Path.GetFullPath(rootPath);
        if (!File.Exists(Path.Combine(fullPath, IndexFile)))
            throw new InvalidOperationException(
                $"{RootPathKey} is '{rootPath}', but there is no {IndexFile} in it. Point it to the output of ng build " +
                "(dist/devicecloud-pwa/browser) or remove the setting to run the server without the PWA.");

        var files = new PhysicalFileProvider(fullPath);
        app.MapWhen(IsPwaRequest, branch =>
        {
            branch.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = files,
                OnPrepareResponse = context => AddPwaHeaders(context.Context),
            });
            branch.Run(context => FallbackAsync(context, files));
        });
        app.Logger.LogInformation("Serving the PWA from {PwaRootPath}.", fullPath);
        return app;
    }

    private static bool IsPwaRequest(HttpContext context) =>
        (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method))
        && context.GetEndpoint() is null
        && !ReservedPrefixes.Any(prefix => context.Request.Path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase));

    private static void AddPwaHeaders(HttpContext context)
    {
        var headers = context.Response.Headers;
        headers.ContentSecurityPolicy = ContentSecurityPolicy;
        headers.XContentTypeOptions = "nosniff";
        var path = context.Request.Path.Value ?? "";
        if (ServiceWorkerFiles.Contains(path) || path is "/" or "/" + IndexFile)
            headers.CacheControl = "no-cache";
    }

    /// <summary>Any other GET/HEAD is a route of the SPA: <c>index.html</c> with 200, except the files of the service worker.</summary>
    private static async Task FallbackAsync(HttpContext context, IFileProvider files)
    {
        if (ServiceWorkerFiles.Contains(context.Request.Path.Value ?? ""))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var index = files.GetFileInfo(IndexFile);
        if (!index.Exists)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.ContentLength = index.Length;
        AddPwaHeaders(context);
        context.Response.Headers.CacheControl = "no-cache";
        if (HttpMethods.IsHead(context.Request.Method))
            return;
        await context.Response.SendFileAsync(index, context.RequestAborted);
    }
}
