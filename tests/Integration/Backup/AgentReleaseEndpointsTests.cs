using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using DeviceCloud.Identity.Application.Ports;
using DeviceCloud.Identity.Domain;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using LogCapture = DeviceCloud.Integration.Tests.Identity.CapturingLoggerProvider;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Backup;

/// <summary>Issue 0181 (backup.md 15.3), integration: the catalogue of the agent packages over a temporary directory, through HTTP.</summary>
[Trait("Category", "Integration")]
public sealed class AgentReleaseEndpointsTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>
{
    private const string Msi = "devicecloud-agent-1.5.0-win-x64.msi";
    private const string Deb = "devicecloud-agent_1.5.0_amd64.deb";
    private const string Rpm = "devicecloud-agent-1.5.0.x86_64.rpm";
    private const string Apk = "devicecloud-android-1.1.0.apk";
    private const string Certificate = "AB:CD:EF:01";
    private const string Catalog = "/api/agent-releases";
    private const string Packages = "/api/agent-releases/packages/";

    private sealed class World : IAsyncDisposable
    {
        public required OidcTestHost Host { get; init; }
        public required LogCapture Logs { get; init; }
        public required DirectoryInfo Directory { get; init; }
        public required Dictionary<string, byte[]> Files { get; init; }
        public required Guid Lucia { get; init; }
        public required string Pwa { get; init; }
        public required string Device { get; init; }
        public required Guid DeviceId { get; init; }

        public async Task<HttpResponseMessage> GetAsync(string url, string? bearer, string? range = null)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (bearer is not null) request.Headers.Authorization = new("Bearer", bearer);
            if (range is not null) request.Headers.TryAddWithoutValidation("Range", range);
            return await Host.SecureClient().SendAsync(request);
        }

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await Host.DropDatabaseAsync();
            NpgsqlConnection.ClearAllPools();
            Directory.Delete(recursive: true);
        }
    }

    private static string Hash(byte[] content) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(content));

    private static byte[] Bytes(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    /// <summary>Writes the three packages of 1.5.0 with their signatures; <paramref name="damage"/> alters the directory afterwards.</summary>
    private async Task<World> StartAsync(bool manifest = true, Action<string>? damage = null, int downloadsPerMinute = 100,
        bool apk = false, bool apkComplete = true)
    {
        var directory = System.IO.Directory.CreateTempSubdirectory("agent-packages-");
        var files = new Dictionary<string, byte[]>
        {
            [Msi] = Bytes(5000, 1), [Deb] = Bytes(3000, 2), [Rpm] = Bytes(2000, 3),
        };
        if (apk) files[Apk] = Bytes(4000, 4);
        foreach (var (name, content) in files.ToList())
            files[name + ".minisig"] = System.Text.Encoding.ASCII.GetBytes($"signature of {name}");
        foreach (var (name, content) in files)
            await File.WriteAllBytesAsync(Path.Combine(directory.FullName, name), content);
        if (manifest)
        {
            object Entry(string os, string kind, string name) => new
            {
                product = "devicecloud-agent-pc", os, arch = "x64", kind, fileName = name, size = files[name].Length,
                sha256 = Hash(files[name]), signatureFileName = name + ".minisig",
            };
            var entries = new List<object> { Entry("windows", "msi", Msi), Entry("linux", "deb", Deb), Entry("linux", "rpm", Rpm) };
            if (apk)
                entries.Add(new
                {
                    product = "devicecloud-android", os = "android", arch = "universal", kind = "apk", fileName = Apk, size = files[Apk].Length,
                    sha256 = Hash(files[Apk]), signatureFileName = Apk + ".minisig", androidVersionCode = 10100, androidMinSdk = 29,
                    signingCertificateSha256 = apkComplete ? Certificate : null,
                });
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "release-manifest.json"), JsonSerializer.Serialize(new
            {
                version = apk ? "1.1.0" : "1.5.0",
                publishedAt = "2026-11-20T10:00:00Z",
                protocol = new { current = 1, minimum = 1 },
                packages = entries,
            }));
        }
        damage?.Invoke(directory.FullName);

        var database = $"agentrel_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }
        var logs = new LogCapture();
        var host = await OidcTestHost.StartAsync(fixture.ConnectionStringFor(database), harness: true, logProvider: logs,
            settings: new Dictionary<string, string>
            {
                ["Identity:RateLimitPerMinute"] = "1000",
                ["Agent:PackagesPath"] = directory.FullName,
                ["Agent:SigningPublicKey"] = "RWQtest-public-key",
                ["Backup:AgentPackageDownloadsPerMinute"] = downloadsPerMinute.ToString(),
            });
        var lucia = (await SeedUserAsync(host, "lucia", IdentityRole.User)).Value;
        var device = Guid.NewGuid();
        return new World
        {
            Host = host, Logs = logs, Directory = directory, Files = files, Lucia = lucia, Pwa = await LoginAsync(host, "lucia"),
            DeviceId = device, Device = await host.MintAsync("device", userId: lucia, deviceId: device),
        };
    }

    private static async Task AssertCodeAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, (await JsonAsync(response)).GetProperty("code").GetString());
    }

    private static string[] Names(JsonElement catalog) =>
        [.. catalog.GetProperty("packages").EnumerateArray().Select(p => p.GetProperty("fileName").GetString()!)];

    [Fact]
    public async Task The_catalogue_lists_the_packages_with_size_hash_and_urls()
    {
        await using var w = await StartAsync();

        using var response = await w.GetAsync(Catalog, w.Pwa);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal("1.5.0", body.GetProperty("version").GetString());
        Assert.Equal(1, body.GetProperty("protocol").GetProperty("minimum").GetInt32());
        Assert.Equal("RWQtest-public-key", body.GetProperty("signingPublicKey").GetString());
        Assert.Equal([Msi, Deb, Rpm], Names(body));
        var msi = body.GetProperty("packages")[0];
        Assert.Equal(5000, msi.GetProperty("size").GetInt64());
        Assert.Equal(Hash(w.Files[Msi]), msi.GetProperty("sha256").GetString());
        Assert.Equal(Packages + Msi, msi.GetProperty("downloadUrl").GetString());
        Assert.Equal(Packages + Msi + ".minisig", msi.GetProperty("signatureUrl").GetString());
    }

    [Fact]
    public async Task A_Device_resumes_a_download_with_Range_and_downloads_the_signature()
    {
        await using var w = await StartAsync();

        using var partial = await w.GetAsync(Packages + Msi, w.Device, "bytes=0-1023");
        using var full = await w.GetAsync(Packages + Msi, w.Device);
        using var signature = await w.GetAsync(Packages + Msi + ".minisig", w.Device);

        Assert.Equal(HttpStatusCode.PartialContent, partial.StatusCode);
        Assert.Equal(w.Files[Msi][..1024], await partial.Content.ReadAsByteArrayAsync());
        Assert.Equal("application/octet-stream", partial.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", partial.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("nosniff", Assert.Single(partial.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal($"\"{Hash(w.Files[Msi])}\"", partial.Headers.ETag?.Tag);
        Assert.Equal(HttpStatusCode.OK, full.StatusCode);
        Assert.Equal(5000, full.Content.Headers.ContentLength);
        Assert.Equal(w.Files[Msi], await full.Content.ReadAsByteArrayAsync());
        Assert.Equal(w.Files[Msi + ".minisig"], await signature.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task An_altered_package_and_a_missing_file_are_excluded_logged_and_warned_in_the_health_panel()
    {
        await using var w = await StartAsync(damage: directory =>
        {
            var deb = Path.Combine(directory, Deb);
            var content = File.ReadAllBytes(deb);
            content[0] ^= 0xFF;
            File.WriteAllBytes(deb, content);
            File.Delete(Path.Combine(directory, Rpm));
        });

        using var catalog = await w.GetAsync(Catalog, w.Pwa);
        using var download = await w.GetAsync(Packages + Deb, w.Pwa);
        using var signature = await w.GetAsync(Packages + Deb + ".minisig", w.Pwa);
        await SeedUserAsync(w.Host, "root", IdentityRole.Superadmin);
        using var health = await w.GetAsync("/api/admin/health/backup", await LoginAsync(w.Host, "root"));

        Assert.Equal([Msi], Names(await JsonAsync(catalog)));
        await AssertCodeAsync(download, HttpStatusCode.NotFound, "package_not_found");
        await AssertCodeAsync(signature, HttpStatusCode.NotFound, "package_not_found");
        Assert.Contains(w.Logs.Messages, m => m.Contains(Deb, StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        var warnings = (await JsonAsync(health)).GetProperty("agentPackageWarnings").EnumerateArray()
            .Select(x => (x.GetProperty("fileName").GetString(), x.GetProperty("reason").GetString())).ToArray();
        Assert.Equal([(Deb, "mismatch"), (Rpm, "missing")], warnings);
    }

    [Fact]
    public async Task A_name_that_is_not_in_the_catalogue_is_404_package_not_found()
    {
        await using var w = await StartAsync();

        foreach (var name in new[] { "..%2Frelease-manifest.json", "release-manifest.json", "otro.msi", Msi.ToUpperInvariant() })
        {
            using var response = await w.GetAsync(Packages + name, w.Pwa);
            await AssertCodeAsync(response, HttpStatusCode.NotFound, "package_not_found");
        }
    }

    [Fact]
    public async Task An_API_token_is_403_and_an_anonymous_request_401()
    {
        await using var w = await StartAsync();
        var token = await w.Host.MintAsync("oauth_client", userId: w.Lucia);

        foreach (var url in new[] { Catalog, Packages + Msi })
        {
            using var denied = await w.GetAsync(url, token);
            await AssertCodeAsync(denied, HttpStatusCode.Forbidden, "session_kind_not_allowed");
            using var anonymous = await w.GetAsync(url, null);
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        }
    }

    [Fact]
    public async Task Without_a_manifest_the_catalogue_is_empty()
    {
        await using var w = await StartAsync(manifest: false);

        using var response = await w.GetAsync(Catalog, w.Pwa);
        using var download = await w.GetAsync(Packages + Msi, w.Pwa);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("version").ValueKind);
        Assert.Empty(Names(body));
        await AssertCodeAsync(download, HttpStatusCode.NotFound, "package_not_found");
    }

    [Fact]
    public async Task Downloads_over_the_limit_per_minute_are_429_with_Retry_After_and_the_catalogue_is_not_counted()
    {
        await using var w = await StartAsync(downloadsPerMinute: 2);

        for (var i = 0; i < 2; i++)
        {
            using var allowed = await w.GetAsync(Packages + Msi, w.Device);
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }
        using var limited = await w.GetAsync(Packages + Msi, w.Device);
        using var catalog = await w.GetAsync(Catalog, w.Device);
        using var other = await w.GetAsync(Packages + Msi, w.Pwa);

        await AssertCodeAsync(limited, HttpStatusCode.TooManyRequests, "rate_limited");
        Assert.True(limited.Headers.Contains("Retry-After"));
        Assert.Equal(HttpStatusCode.OK, catalog.StatusCode);
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
    }

    [Fact]
    public async Task The_status_of_a_Device_reports_the_update()
    {
        await using var w = await StartAsync();
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/backup/device/jobs");
        request.Headers.Authorization = new("Bearer", w.Device);
        request.Headers.Add("DeviceCloud-Protocol", "1");
        request.Headers.TryAddWithoutValidation("DeviceCloud-Agent", "devicecloud-agent-pc/1.4.2 (windows; x64)");
        using var jobs = await w.Host.SecureClient().SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, jobs.StatusCode);

        using var response = await w.GetAsync($"/api/backup/devices/{w.DeviceId}/status", w.Pwa);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal("1.5.0", body.GetProperty("latestAgentVersion").GetString());
        Assert.True(body.GetProperty("updateAvailable").GetBoolean());
    }

    private static async Task<HttpResponseMessage> JobsAsync(World w, string agent)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/backup/device/jobs");
        request.Headers.Authorization = new("Bearer", w.Device);
        request.Headers.Add("DeviceCloud-Protocol", "1");
        request.Headers.TryAddWithoutValidation("DeviceCloud-Agent", agent);
        return await w.Host.SecureClient().SendAsync(request);
    }

    [Fact]
    public async Task The_catalogue_lists_the_apk_with_its_Android_fields_and_the_PC_packages_without_them()
    {
        await using var w = await StartAsync(apk: true);

        using var response = await w.GetAsync(Catalog, w.Pwa);

        var body = await JsonAsync(response);
        var apk = body.GetProperty("packages").EnumerateArray().Single(p => p.GetProperty("product").GetString() == "devicecloud-android");
        Assert.Equal(("apk", "universal", "android"),
            (apk.GetProperty("kind").GetString(), apk.GetProperty("arch").GetString(), apk.GetProperty("os").GetString()));
        Assert.True(apk.TryGetProperty("androidVersionCode", out var code), "androidVersionCode is missing");
        Assert.Equal(10100, code.GetInt32());
        Assert.Equal(29, apk.GetProperty("androidMinSdk").GetInt32());
        Assert.Equal(Certificate, apk.GetProperty("signingCertificateSha256").GetString());
        Assert.Equal(Hash(w.Files[Apk]), apk.GetProperty("sha256").GetString());
        Assert.Equal(Packages + Apk, apk.GetProperty("downloadUrl").GetString());
        Assert.Equal(Packages + Apk + ".minisig", apk.GetProperty("signatureUrl").GetString());
        Assert.False(body.GetProperty("packages")[0].TryGetProperty("androidVersionCode", out _));
    }

    [Fact]
    public async Task An_apk_without_the_certificate_fingerprint_is_excluded_logged_and_warned_in_the_health_panel()
    {
        await using var w = await StartAsync(apk: true, apkComplete: false);

        using var catalog = await w.GetAsync(Catalog, w.Pwa);
        using var download = await w.GetAsync(Packages + Apk, w.Pwa);
        await SeedUserAsync(w.Host, "root", IdentityRole.Superadmin);
        using var health = await w.GetAsync("/api/admin/health/backup", await LoginAsync(w.Host, "root"));

        Assert.Equal([Msi, Deb, Rpm], Names(await JsonAsync(catalog)));
        await AssertCodeAsync(download, HttpStatusCode.NotFound, "package_not_found");
        Assert.Contains(w.Logs.Messages, m => m.Contains(Apk, StringComparison.Ordinal));
        Assert.Equal([(Apk, "invalid")], (await JsonAsync(health)).GetProperty("agentPackageWarnings").EnumerateArray()
            .Select(x => (x.GetProperty("fileName").GetString()!, x.GetProperty("reason").GetString()!)).ToArray());
    }

    [Fact]
    public async Task An_API_token_cannot_download_the_apk()
    {
        await using var w = await StartAsync(apk: true);

        // Stored directly: issuing through POST /api/tokens needs a real Node, which this world does not have.
        string apiToken;
        await using (var scope = w.Host.Factory.Services.CreateAsyncScope())
        {
            var secret = scope.ServiceProvider.GetRequiredService<ISecretGenerator>().NewToken(TokenKind.ApiKey);
            var now = DateTimeOffset.UtcNow;
            await scope.ServiceProvider.GetRequiredService<ITokenStore>().AddAsync(
                Token.Issue(TokenId.New(), new UserId(w.Lucia), TokenKind.ApiKey, "fixture", secret.Prefix, secret.Hash,
                    TokenScope.Create([Guid.NewGuid()], ["read"]), now, now.AddDays(30), TimeSpan.FromDays(365)), CancellationToken.None);
            apiToken = secret.Secret;
        }
        // It is a token the server accepts, so the 403 below is about its kind.
        using var me = await w.GetAsync("/api/me", apiToken);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);

        using var response = await w.GetAsync(Packages + Apk, apiToken);

        await AssertCodeAsync(response, HttpStatusCode.Forbidden, "session_kind_not_allowed");
    }

    [Fact]
    public async Task The_status_of_an_Android_Device_reports_its_agent_and_the_universal_apk_as_the_update()
    {
        await using var w = await StartAsync(apk: true);
        using var jobs = await JobsAsync(w, "devicecloud-android/1.0.0 (android; arm)");
        Assert.Equal(HttpStatusCode.OK, jobs.StatusCode);

        using var response = await w.GetAsync($"/api/backup/devices/{w.DeviceId}/status", w.Pwa);

        var body = await JsonAsync(response);
        var agent = body.GetProperty("agent");
        Assert.Equal(JsonValueKind.Object, agent.ValueKind);
        Assert.Equal(("devicecloud-android", "1.0.0", "android", "arm"), (agent.GetProperty("product").GetString(),
            agent.GetProperty("version").GetString(), agent.GetProperty("os").GetString(), agent.GetProperty("arch").GetString()));
        Assert.Equal("1.1.0", body.GetProperty("latestAgentVersion").GetString());
        Assert.True(body.GetProperty("updateAvailable").GetBoolean());
    }

    [Fact]
    public async Task An_unknown_architecture_is_served_ignored_and_warned_once()
    {
        await using var w = await StartAsync(apk: true);

        for (var i = 0; i < 2; i++)
        {
            using var jobs = await JobsAsync(w, "devicecloud-android/1.0.0 (android; mips)");
            Assert.Equal(HttpStatusCode.OK, jobs.StatusCode);
        }
        using var response = await w.GetAsync($"/api/backup/devices/{w.DeviceId}/status", w.Pwa);

        Assert.Equal(JsonValueKind.Null, (await JsonAsync(response)).GetProperty("agent").ValueKind);
        Assert.Single(w.Logs.Messages, m => m.Contains("malformed DeviceCloud-Agent", StringComparison.Ordinal));
    }
}
