using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeviceCloud.Audit.Infrastructure.Persistence;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Settings.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Integration.Tests.Settings;

/// <summary>Issue 0137: the settings API against PostgreSQL, with real Sessions.</summary>
public sealed class SettingsApiTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>, IAsyncLifetime
{
    private const string Route = "/api/admin/settings";

    private readonly string _database = $"settings_api_{Guid.NewGuid():N}";
    private readonly ChangedRecorder _changes = new();
    private OidcTestHost _host = null!;
    private Guid _superadminId;
    private string _superadmin = null!;

    private string ConnectionString => fixture.ConnectionStringFor(_database);

    public async Task InitializeAsync()
    {
        await using (var admin = new NpgsqlConnection(fixture.ConnectionStringFor("postgres")))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {_database}", admin);
            await create.ExecuteNonQueryAsync();
        }

        _host = await OidcTestHost.StartAsync(ConnectionString, harness: true,
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000", ["Test:Limit"] = "20" },
            configureServices: services =>
            {
                services.AddSingleton<ISettingCatalogContribution, TestSettings>();
                services.AddSingleton<ISettingRuleContribution, TestPatchNotAboveFile>();
                services.AddSingleton<ISettingsEventHandler<SettingChanged>>(sp =>
                {
                    _changes.Reader = sp.GetRequiredService<ISettingsReader>();
                    return _changes;
                });
            });
        _superadminId = (await SeedUserAsync(_host, "sara", GlobalRole.Superadmin)).Value;
        _superadmin = await LoginAsync(_host, "sara");
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
        await using var connection = new NpgsqlConnection(ConnectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    private async Task<HttpResponseMessage> RequestAsync(HttpMethod method, string path, string? bearer, string? ifMatch = null, string? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (body is not null) request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        if (bearer is not null) request.Headers.Authorization = new("Bearer", bearer);
        if (ifMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return await _host.SecureClient().SendAsync(request);
    }

    private Task<HttpResponseMessage> PutAsync(string key, string value, string? ifMatch, string? bearer = null) =>
        RequestAsync(HttpMethod.Put, $"{Route}/{key}", bearer ?? _superadmin, ifMatch, $"{{\"value\":{value}}}");

    private async Task<JsonElement> SettingAsync(string key)
    {
        var response = await RequestAsync(HttpMethod.Get, Route, _superadmin);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonAsync(response)).EnumerateArray().Single(s => s.GetProperty("key").GetString() == key);
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var problem = await JsonAsync(response);
        Assert.Equal((status, code), (response.StatusCode, problem.GetProperty("code").GetString()));
        return problem;
    }

    private string Read(string key) => _host.Factory.Services.GetRequiredService<ISettingsReader>().Current.GetJson(key);

    private async Task<List<(string Action, JsonElement Details)>> AuditAsync()
    {
        await using var scope = _host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuditDbContext>();
        var entries = await db.Entries.AsNoTracking().Where(e => e.Action.StartsWith("settings.")).OrderBy(e => e.At).ToListAsync();
        return [.. entries.Select(e => (e.Action, JsonDocument.Parse(e.DetailsJson).RootElement.Clone()))];
    }

    [Fact]
    public async Task A_superadmin_lists_edits_and_resets_with_optimistic_concurrency_and_hot_propagation()
    {
        var listed = await SettingAsync("Test:Limit");
        Assert.Equal(20, listed.GetProperty("value").GetInt32());
        Assert.Equal(10, listed.GetProperty("defaultValue").GetInt32());
        Assert.Equal("Environment", listed.GetProperty("source").GetString());
        Assert.Equal(20, listed.GetProperty("configuredValue").GetInt32());
        Assert.False(listed.GetProperty("envDiffers").GetBoolean());
        Assert.False(listed.GetProperty("invalid").GetBoolean());
        Assert.Equal("Integer", listed.GetProperty("kind").GetString());
        Assert.Equal("Test", listed.GetProperty("module").GetString());
        Assert.Equal(1, listed.GetProperty("version").GetInt32());
        Assert.Equal(JsonValueKind.Null, listed.GetProperty("updatedBy").ValueKind);
        Assert.Equal((1, 100), (listed.GetProperty("schema").GetProperty("min").GetInt32(), listed.GetProperty("schema").GetProperty("max").GetInt32()));

        await ProblemAsync(await PutAsync("Test:Limit", "40", ifMatch: null), HttpStatusCode.PreconditionRequired, "setting_version_required");
        var invalid = await ProblemAsync(await PutAsync("Test:Limit", "0", "\"1\""), HttpStatusCode.BadRequest, "invalid_setting_value");
        var error = Assert.Single(invalid.GetProperty("errors").EnumerateArray());
        Assert.Equal("range", error.GetProperty("rule").GetString());
        Assert.NotEmpty(error.GetProperty("message").GetString()!);
        foreach (var body in new[] { "not json", "{}", "[1]" })
            await ProblemAsync(await RequestAsync(HttpMethod.Put, $"{Route}/Test:Limit", _superadmin, "\"1\"", body),
                HttpStatusCode.BadRequest, "invalid_setting_value");
        Assert.Equal("20", Read("Test:Limit"));

        var saved = await PutAsync("Test%3ALimit", "40", "\"1\"");
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(2, (await JsonAsync(saved)).GetProperty("version").GetInt32());
        Assert.Equal("\"2\"", saved.Headers.ETag!.Tag);
        Assert.Equal("40", Read("Test:Limit"));
        var change = Assert.Single(_changes.Seen);
        Assert.Equal(("Test:Limit", "40", (Guid?)_superadminId), (change.Key, change.ValueSeen, change.UserId));
        var edited = await SettingAsync("Test:Limit");
        Assert.Equal("Edited", edited.GetProperty("source").GetString());
        Assert.True(edited.GetProperty("envDiffers").GetBoolean());
        Assert.Equal(_superadminId, edited.GetProperty("updatedBy").GetProperty("id").GetGuid());
        Assert.Equal("sara", edited.GetProperty("updatedBy").GetProperty("userName").GetString());

        var stale = await ProblemAsync(await PutAsync("Test:Limit", "60", "\"1\""), HttpStatusCode.PreconditionFailed, "setting_version_mismatch");
        Assert.Equal(40, stale.GetProperty("current").GetInt32());

        await ProblemAsync(await RequestAsync(HttpMethod.Post, $"{Route}/Test:Limit/reset", _superadmin),
            HttpStatusCode.PreconditionRequired, "setting_version_required");
        var reset = await RequestAsync(HttpMethod.Post, $"{Route}/Test:Limit/reset", _superadmin, "\"2\"");
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        var restored = await JsonAsync(reset);
        Assert.Equal((3, 20, "Environment"),
            (restored.GetProperty("version").GetInt32(), restored.GetProperty("value").GetInt32(), restored.GetProperty("source").GetString()));
        Assert.Equal("20", Read("Test:Limit"));

        var audit = await AuditAsync();
        Assert.Equal(["settings.changed", "settings.reset"], audit.Select(a => a.Action));
        var details = audit[0].Details.GetProperty("data");
        Assert.Equal(("Test:Limit", "20", "40", "Environment", "Succeeded"),
            (details.GetProperty("key").GetString(), details.GetProperty("oldValue").GetString(), details.GetProperty("newValue").GetString(),
                details.GetProperty("oldSource").GetString(), audit[0].Details.GetProperty("outcome").GetString()));
    }

    [Fact]
    public async Task A_key_outside_the_catalog_answers_setting_not_found()
    {
        await ProblemAsync(await PutAsync("ConnectionStrings:Default", "1", "\"1\""), HttpStatusCode.NotFound, "setting_not_found");
        await ProblemAsync(await RequestAsync(HttpMethod.Post, $"{Route}/ConnectionStrings:Default/reset", _superadmin, "\"1\""),
            HttpStatusCode.NotFound, "setting_not_found");
    }

    [Fact]
    public async Task Others_than_a_superadmin_in_a_pwa_session_are_refused_and_audited()
    {
        await SeedUserAsync(_host, "ana", GlobalRole.Admin);
        var admin = await LoginAsync(_host, "ana");
        var token = await _host.MintAsync("oauth_client", userId: _superadminId, role: "superadmin");

        await ProblemAsync(await RequestAsync(HttpMethod.Get, Route, admin), HttpStatusCode.Forbidden, "superadmin_required");
        await ProblemAsync(await PutAsync("Test:Limit", "40", "\"1\"", admin), HttpStatusCode.Forbidden, "superadmin_required");
        await ProblemAsync(await PutAsync("Test:Limit", "40", "\"1\"", token), HttpStatusCode.Forbidden, "interactive_session_required");
        await ProblemAsync(await RequestAsync(HttpMethod.Post, $"{Route}/Test:Limit/reset", token, "\"1\""),
            HttpStatusCode.Forbidden, "interactive_session_required");
        Assert.Equal(HttpStatusCode.Unauthorized, (await RequestAsync(HttpMethod.Get, Route, null)).StatusCode);

        Assert.Equal("20", Read("Test:Limit"));
        Assert.Equal(1, (await SettingAsync("Test:Limit")).GetProperty("version").GetInt32());
        var audit = await AuditAsync();
        Assert.NotEmpty(audit);
        Assert.All(audit, a => Assert.Equal(("settings.access.denied", "Denied"), (a.Action, a.Details.GetProperty("outcome").GetString())));
        Assert.Contains(audit, a => a.Details.GetProperty("data").GetProperty("reason").GetString() == "superadmin_required");
        Assert.Contains(audit, a => a.Details.GetProperty("data").GetProperty("reason").GetString() == "interactive_session_required");
    }

    [Fact]
    public async Task Two_concurrent_edits_of_related_settings_apply_only_one()
    {
        // Patch 10, File 100, rule Patch <= File. Both requests queue behind the edit lock that the test holds.
        await using var holder = new NpgsqlConnection(ConnectionString);
        await holder.OpenAsync();
        await using var transaction = await holder.BeginTransactionAsync();
        await using (var take = new NpgsqlCommand("SELECT pg_advisory_xact_lock(1397030913, 0)", holder, transaction))
            await take.ExecuteNonQueryAsync();

        var patch = PutAsync("Test:Patch", "90", "\"1\"");
        var file = PutAsync("Test:File", "50", "\"1\"");
        await WaitForWaitersAsync(2);
        await transaction.CommitAsync();

        var responses = new[] { await patch, await file };
        var refused = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.BadRequest);
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        var problem = await ProblemAsync(refused, HttpStatusCode.BadRequest, "invalid_setting_value");
        Assert.Equal("Test:PatchNotAboveFile", Assert.Single(problem.GetProperty("errors").EnumerateArray()).GetProperty("rule").GetString());
        Assert.True(long.Parse(Read("Test:Patch")) <= long.Parse(Read("Test:File")));
        Assert.Single(await AuditAsync(), a => a.Action == "settings.changed");
    }

    private async Task WaitForWaitersAsync(int expected)
    {
        await using var observer = new NpgsqlConnection(ConnectionString);
        await observer.OpenAsync();
        await using var count = new NpgsqlCommand(
            "SELECT count(*) FROM pg_locks l JOIN pg_database d ON d.oid = l.database " +
            "WHERE d.datname = current_database() AND l.locktype = 'advisory' AND l.classid = 1397030913 AND NOT l.granted", observer);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var poll = new PeriodicTimer(TimeSpan.FromMilliseconds(25));
        while ((long)(await count.ExecuteScalarAsync(timeout.Token))! < expected)
            await poll.WaitForNextTickAsync(timeout.Token);
    }

    private sealed class ChangedRecorder : ISettingsEventHandler<SettingChanged>
    {
        public ISettingsReader Reader { get; set; } = null!;

        public ConcurrentQueue<(string Key, string ValueSeen, Guid? UserId)> Seen { get; } = new();

        public Task HandleAsync(SettingChanged @event, CancellationToken ct)
        {
            Seen.Enqueue((@event.Key, Reader.Current.GetJson(@event.Key), @event.ChangedByUserId));
            return Task.CompletedTask;
        }
    }
}
