using System.Net;
using System.Text.Json;
using DeviceCloud.Backup.Application.Settings;
using DeviceCloud.Ingest.Application;
using DeviceCloud.Ingest.Application.Ports;
using DeviceCloud.Ingest.Infrastructure.Settings;
using DeviceCloud.Integration.Tests.Identity;
using DeviceCloud.Settings.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;
using GlobalRole = DeviceCloud.Identity.Domain.GlobalRole;

namespace DeviceCloud.Integration.Tests.Settings;

/// <summary>Issue 0138: the business settings of the modules, edited through the settings API.</summary>
public sealed class ModuleSettingsIntegrationTests(IdentityDatabaseFixture fixture) : IClassFixture<IdentityDatabaseFixture>, IAsyncLifetime
{
    private const string Route = "/api/admin/settings";

    private readonly string _database = $"settings_modules_{Guid.NewGuid():N}";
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
            settings: new Dictionary<string, string> { ["Identity:RateLimitPerMinute"] = "1000" });
        _superadminId = (await SeedUserAsync(_host, "sara", GlobalRole.Superadmin)).Value;
        _superadmin = await LoginAsync(_host, "sara");
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
        await using var connection = new NpgsqlConnection(ConnectionString);
        NpgsqlConnection.ClearPool(connection);
    }

    private async Task<HttpResponseMessage> RequestAsync(HttpMethod method, string path, string bearer, string? ifMatch = null, string? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (body is not null) request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        request.Headers.Authorization = new("Bearer", bearer);
        if (ifMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return await _host.SecureClient().SendAsync(request);
    }

    private async Task<List<JsonElement>> SettingsAsync()
    {
        var response = await RequestAsync(HttpMethod.Get, Route, _superadmin);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await JsonAsync(response)).EnumerateArray()];
    }

    private async Task<HttpResponseMessage> EditAsync(string key, string value, string? bearer = null)
    {
        var version = (await SettingsAsync()).Where(s => s.GetProperty("key").GetString() == key)
            .Select(s => s.GetProperty("version").GetInt32()).DefaultIfEmpty(1).Single();
        return await RequestAsync(HttpMethod.Put, $"{Route}/{key}", bearer ?? _superadmin, $"\"{version}\"", $"{{\"value\":{value}}}");
    }

    private async Task<(Guid Id, int TrashDays)> CreateSpaceAsync(string name)
    {
        var response = await SendAsync(_host, HttpMethod.Post, "/api/spaces", new { name, ownerUserId = _superadminId }, _superadmin);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var space = await JsonAsync(response);
        return (space.GetProperty("id").GetGuid(), space.GetProperty("trashDays").GetInt32());
    }

    // Escenario: editar un valor por defecto
    [Fact]
    public async Task An_edited_default_applies_to_new_spaces_only()
    {
        var before = await CreateSpaceAsync("Antes");
        Assert.Equal(30, before.TrashDays);

        var edit = await EditAsync("Storage:DefaultTrashDays", "7");

        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        Assert.Equal(7, (await CreateSpaceAsync("Despues")).TrashDays);
        var listed = await JsonAsync(await RequestAsync(HttpMethod.Get, "/api/spaces", _superadmin));
        var kept = listed.EnumerateArray().Single(s => s.GetProperty("id").GetGuid() == before.Id);
        Assert.Equal(30, kept.GetProperty("trashDays").GetInt32());
    }

    // Escenario: el cambio se ve en el siguiente caso de uso
    [Fact]
    public async Task An_edited_limit_is_seen_by_the_next_use_case()
    {
        var port = _host.Factory.Services.GetRequiredService<IBackupSettings>();
        var started = port.Current;
        Assert.Equal(100, started.MassDeletionMaxFiles);

        var edit = await EditAsync("Backup:MassDeletionMaxFiles", "50");

        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        Assert.Equal(50, port.Current.MassDeletionMaxFiles);
        Assert.Equal(100, started.MassDeletionMaxFiles);
    }

    [Fact]
    public async Task The_tus_endpoint_reads_the_ingest_settings_once_per_request()
    {
        await _host.DisposeAsync();
        var reads = new CountingIngestSettings();
        _host = await OidcTestHost.StartAsync(ConnectionString, harness: true, configureServices: services =>
            services.AddSingleton<IIngestSettings>(sp => reads.Over(ActivatorUtilities.CreateInstance<IngestSettings>(sp))));
        var client = _host.SecureClient();
        var before = reads.Count;

        var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Options, "/uploads"));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(1, reads.Count - before);
    }

    private sealed class CountingIngestSettings : IIngestSettings
    {
        private IIngestSettings _inner = null!;
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public IngestSettingsSnapshot Current
        {
            get
            {
                // Only the reads of the tus endpoint: the maintenance jobs and the construction of the services read on their own.
                if (Environment.StackTrace.Split('\n').SkipWhile(l => !l.Contains("get_Current", StringComparison.Ordinal))
                    .Skip(1).FirstOrDefault()?.Contains("UploadEndpointExtensions.", StringComparison.Ordinal) == true)
                    Interlocked.Increment(ref _count);
                return _inner.Current;
            }
        }

        public IIngestSettings Over(IIngestSettings inner)
        {
            _inner = inner;
            return this;
        }
    }

    // Escenario: regla entre ajustes
    [Fact]
    public async Task A_patch_larger_than_the_maximum_file_is_refused_naming_the_rule()
    {
        Assert.Equal(HttpStatusCode.OK, (await EditAsync("Ingest:MaxFileBytes", (100L * 1024 * 1024).ToString())).StatusCode);

        var refused = await EditAsync("Ingest:MaxPatchBytes", (200L * 1024 * 1024).ToString());

        var problem = await JsonAsync(refused);
        Assert.Equal((HttpStatusCode.BadRequest, "invalid_setting_value"), (refused.StatusCode, problem.GetProperty("code").GetString()));
        Assert.Contains(problem.GetProperty("errors").EnumerateArray(), e => e.GetProperty("rule").GetString() == "MaxPatchBytes ≤ MaxFileBytes");
    }

    // Escenario: los ajustes de infraestructura no aparecen
    [Fact]
    public async Task Infrastructure_settings_are_not_listed()
    {
        var keys = (await SettingsAsync()).Select(s => s.GetProperty("key").GetString()!).ToList();

        Assert.Contains("Storage:DefaultTrashDays", keys);
        Assert.Contains("Ingest:MaxFileBytes", keys);
        Assert.DoesNotContain(keys, k => k.StartsWith("Storage:BlobStore", StringComparison.Ordinal)
            || k.StartsWith("Ingest:Staging", StringComparison.Ordinal)
            || k is "Identity:PublicUrls" or "Identity:LockoutScope");
    }

    // Escenario: solo superadmin edita el bloqueo de acceso
    [Fact]
    public async Task An_admin_cannot_edit_the_lockout()
    {
        await SeedUserAsync(_host, "ana", GlobalRole.Admin);
        var admin = await LoginAsync(_host, "ana");
        var before = _host.Factory.Services.GetRequiredService<ISettingsReader>().Current.Revision;

        var refused = await RequestAsync(HttpMethod.Put, $"{Route}/Identity:LockoutDuration", admin, "\"1\"", "{\"value\":\"PT30M\"}");

        var problem = await JsonAsync(refused);
        Assert.Equal((HttpStatusCode.Forbidden, "superadmin_required"), (refused.StatusCode, problem.GetProperty("code").GetString()));
        Assert.Equal(before, _host.Factory.Services.GetRequiredService<ISettingsReader>().Current.Revision);
    }
}
