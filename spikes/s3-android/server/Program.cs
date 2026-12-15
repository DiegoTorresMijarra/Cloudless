// Spike S3 (issue 0005): tus test server. Mimics ADR-0012: tus on /files with staging on local disk, SHA-256 recomputed on
// completion (460 hash_mismatch and the upload is deleted when it differs), and a /verify endpoint that compares the stored
// files with a MANIFEST.sha256. Spike code: no authentication, meant for a trusted LAN only.
using System.Net;
using System.Security.Cryptography;
using System.Text;
using S3.TusServer;
using tusdotnet;
using tusdotnet.Interfaces;
using tusdotnet.Models;
using tusdotnet.Models.Configuration;
using tusdotnet.Models.Expiration;
using tusdotnet.Stores;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = null);
var app = builder.Build();
const string RejectKey = "s3.reject";

var data = Environment.GetEnvironmentVariable("SPIKE_DATA") ?? "/data";
var stagingDir = Path.Combine(data, "staging");
var storeDir = Path.Combine(data, "store");
Directory.CreateDirectory(stagingDir);
Directory.CreateDirectory(storeDir);
var stats = new Stats();
var tusStore = new TusDiskStore(stagingDir);

app.Use(async (ctx, next) =>
{
    if (HttpMethods.IsPatch(ctx.Request.Method))
    {
        Interlocked.Increment(ref stats.PatchRequests);
        ctx.Request.Body = new CountingStream(ctx.Request.Body, n => Interlocked.Add(ref stats.BytesReceived, n));
    }
    await next();
    // tusdotnet has no way to fail the final PATCH from OnFileComplete; the handler leaves the verdict here and, since the
    // response has not started, the status is rewritten (460 hash_mismatch as in ingest.md section 7.1).
    if (ctx.Items.TryGetValue(RejectKey, out var verdict) && !ctx.Response.HasStarted)
    {
        var (status, code) = ((HttpStatusCode, string))verdict!;
        ctx.Response.StatusCode = (int)status;
        ctx.Response.Headers["Upload-Error"] = code;
        await ctx.Response.WriteAsJsonAsync(new { error = code });
    }
});

app.MapGet("/health", () => "ok");
app.MapGet("/stats", () => stats.Snapshot());
app.MapPost("/reset", () =>
{
    foreach (var d in new[] { stagingDir, storeDir })
    {
        foreach (var f in Directory.EnumerateFileSystemEntries(d)) { if (Directory.Exists(f)) Directory.Delete(f, true); else File.Delete(f); }
    }
    stats.Reset();
    return Results.NoContent();
});

// POST /verify: body = MANIFEST.sha256 text ("<hash>  ./relative/path"); empty body uses SPIKE_MANIFEST. Hashes the stored files again.
app.MapPost("/verify", async (HttpRequest request) =>
{
    string manifest;
    using (var reader = new StreamReader(request.Body)) manifest = await reader.ReadToEndAsync();
    if (string.IsNullOrWhiteSpace(manifest))
    {
        var path = Environment.GetEnvironmentVariable("SPIKE_MANIFEST");
        if (path is null || !File.Exists(path)) return Results.BadRequest(new { error = "manifest_required" });
        manifest = await File.ReadAllTextAsync(path);
    }
    var expected = new Dictionary<string, string>(StringComparer.Ordinal);
    foreach (var line in manifest.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    {
        var i = line.IndexOf(' ');
        var rel = line[(i + 1)..].TrimStart(' ', '*');
        expected[rel.StartsWith("./") ? rel[2..] : rel] = line[..i].ToLowerInvariant();
    }
    int ok = 0, different = 0, missing = 0;
    var differentPaths = new List<string>();
    foreach (var (rel, hash) in expected)
    {
        var file = Path.Combine(storeDir, rel);
        if (!File.Exists(file)) { missing++; continue; }
        await using var fs = File.OpenRead(file);
        if (Convert.ToHexStringLower(await SHA256.HashDataAsync(fs)) == hash) ok++;
        else { different++; if (differentPaths.Count < 20) differentPaths.Add(rel); }
    }
    var extra = Directory.EnumerateFiles(storeDir, "*", SearchOption.AllDirectories)
        .Count(f => !expected.ContainsKey(Path.GetRelativePath(storeDir, f).Replace('\\', '/')));
    return Results.Ok(new { expected = expected.Count, ok, different, missing, extra, differentPaths });
});

app.UseTus(_ => Task.FromResult<DefaultTusConfiguration>(new DefaultTusConfiguration
{
    UrlPath = "/files",
    Store = tusStore,
    Expiration = new AbsoluteExpiration(TimeSpan.FromHours(24)),
    Events = new Events
    {
        OnFileCompleteAsync = async ctx =>
        {
            var file = await ctx.GetFileAsync();
            var metadata = await file.GetMetadataAsync(ctx.CancellationToken);
            var expectedHash = metadata.TryGetValue("sha256", out var h) ? h.GetString(Encoding.UTF8).ToLowerInvariant() : null;
            var relPath = metadata.TryGetValue("relpath", out var r) ? r.GetString(Encoding.UTF8) : ctx.FileId;

            var clock = System.Diagnostics.Stopwatch.StartNew();
            string actualHash;
            await using (var content = await file.GetContentAsync(ctx.CancellationToken))
                actualHash = Convert.ToHexStringLower(await SHA256.HashDataAsync(content, ctx.CancellationToken));
            Interlocked.Add(ref stats.HashMilliseconds, clock.ElapsedMilliseconds);

            if (expectedHash is not null && expectedHash != actualHash)
            {
                Interlocked.Increment(ref stats.Rejected);
                await ((ITusTerminationStore)tusStore).DeleteFileAsync(ctx.FileId, ctx.CancellationToken);
                Reject(ctx.HttpContext, (HttpStatusCode)460, "hash_mismatch");
                return;
            }

            var target = Path.GetFullPath(Path.Combine(storeDir, relPath.TrimStart('/', '.')));
            if (!target.StartsWith(storeDir + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                await ((ITusTerminationStore)tusStore).DeleteFileAsync(ctx.FileId, ctx.CancellationToken);
                Reject(ctx.HttpContext, HttpStatusCode.BadRequest, "invalid_relpath");
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(Path.Combine(stagingDir, ctx.FileId), target, overwrite: true);
            await ((ITusTerminationStore)tusStore).DeleteFileAsync(ctx.FileId, ctx.CancellationToken); // sidecar files
            Interlocked.Increment(ref stats.Completed);
        },
    },
}));

app.Run();

static void Reject(HttpContext ctx, HttpStatusCode status, string code) => ctx.Items[RejectKey] = (status, code);
