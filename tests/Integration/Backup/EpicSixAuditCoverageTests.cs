using System.Net;
using System.Text;
using System.Text.Json;
using DeviceCloud.Audit.Application.Ports;
using DeviceCloud.Audit.Domain;
using DeviceCloud.Integration.Tests.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using IdentityRole = DeviceCloud.Identity.Domain.GlobalRole;
using static DeviceCloud.Integration.Tests.Identity.IdentityHttp;

namespace DeviceCloud.Integration.Tests.Backup;

/// <summary>
/// Issue 0216 (backup.md 15.6, identity.md 13.2): every action of E6 (plus the refusal of 0217) leaves its audit entry with its principal and
/// without sensitive data, read through the role-scoped query of 0090.
/// </summary>
public sealed partial class RestoreEndpointsTests
{
    private sealed record Walk(string Name, string Action, string PrincipalType, Guid? PrincipalId, Guid? UserId);

    private static async Task<HttpResponseMessage> SettingsAsync(World w, Guid device, string bearer, long? limit, string ifMatch)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"/api/backup/devices/{device}/settings")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new { uploadBandwidthLimitBytesPerSecond = limit }),
        };
        request.Headers.Authorization = new("Bearer", bearer);
        request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return await w.Host.SecureClient().SendAsync(request);
    }

    /// <summary>A second Admin that manages lucia and a third one unrelated to her.</summary>
    private static async Task<(string Manager, string Unrelated)> AdminsAsync(World w)
    {
        var manager = await SeedUserAsync(w.Host, "gestor", IdentityRole.Admin);
        await SeedUserAsync(w.Host, "ajena", IdentityRole.Admin);
        await AssignAsync(w.Host, manager, new DeviceCloud.Identity.Domain.UserId(w.Lucia));
        return (await LoginAsync(w.Host, "gestor"), await LoginAsync(w.Host, "ajena"));
    }

    private static async Task<List<JsonElement>> AuditAsync(World w, string bearer)
    {
        var response = await SendAsync(w.Host, HttpMethod.Get, "/api/admin/audit?limit=500", null, bearer);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("items").EnumerateArray().ToList();
    }

    private static string Data(JsonElement entry, string key) => entry.GetProperty("details").GetProperty("data").GetProperty(key).GetString()!;

    private static List<JsonElement> Of(List<JsonElement> entries, string action) =>
        entries.Where(e => e.GetProperty("action").GetString() == action).ToList();

    private static (string?, Guid?, string?) Who(JsonElement entry)
    {
        var principal = entry.GetProperty("principal");
        var id = principal.GetProperty("id");
        return (principal.GetProperty("type").GetString(), id.ValueKind == JsonValueKind.Null ? null : id.GetGuid(), entry.GetProperty("outcome").GetString());
    }

    // Escenarios: cada accion de E6 deja su entrada, sin datos sensibles, y quien no tiene relacion no las ve
    [Fact]
    public async Task Every_action_of_E6_is_audited_with_its_principal_and_nothing_sensitive()
    {
        await using var w = await StartAsync();
        var (manager, unrelated) = await AdminsAsync(w);
        var root = await SharedRootAsync(w, "Familia");
        var contents = new List<byte[]>();
        var versions = new List<Guid>();
        for (var i = 0; i < 20; i++)
        {
            contents.Add(Bytes(100 + i, 40 + i));
            versions.Add((await CommitAsync(w, root, $"foto{i:00}.jpg", contents[i])).VersionId);
        }

        var foreignContent = "ajeno"u8.ToArray();
        var foreign = await InScopeAsync(w.Host, async sp =>
        {
            var marta = (await sp.GetRequiredService<DeviceCloud.Storage.Contracts.IStorageQueries>().GetNodeLocationAsync(w.Ajeno.Root, Ct))!.OwnerUserId;
            var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(foreignContent));
            var ingestion = sp.GetRequiredService<DeviceCloud.Storage.Contracts.IStorageIngestion>();
            await ingestion.StoreBlobAsync(hash, new MemoryStream(foreignContent), foreignContent.Length, Ct);
            return Assert.IsType<DeviceCloud.Storage.Contracts.CommitVersionResult.Created>(await ingestion.CommitVersionAsync(AsUser(marta),
                new DeviceCloud.Storage.Contracts.CommitVersionRequest(w.Ajeno.Root, "x.txt", hash, foreignContent.Length, Source, null), Ct));
        });

        // The walk: limit changed, settings refused, 20 downloads, a foreign Version, the closed Node API and the unlink.
        Assert.Equal(HttpStatusCode.NoContent, (await SettingsAsync(w, w.Portatil.Id, w.Pwa, 1_048_576, "\"0\"")).StatusCode);
        await AssertCodeAsync(await SettingsAsync(w, w.Portatil.Id, w.Admin, 2_097_152, "\"1\""), HttpStatusCode.Forbidden, "device_settings_not_manageable");
        foreach (var version in versions)
            Assert.Equal(HttpStatusCode.OK, (await ContentAsync(w, w.Portatil.Bearer, version)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ContentAsync(w, w.Portatil.Bearer, foreign.VersionId)).StatusCode);
        await AssertCodeAsync(await SendAsync(w.Host, HttpMethod.Get, $"/api/nodes/{root}", null, w.Portatil.Bearer),
            HttpStatusCode.Forbidden, "session_kind_not_allowed");
        Assert.Equal(HttpStatusCode.NoContent,
            (await SendAsync(w.Host, HttpMethod.Post, "/api/devices/me/unlink", new { revoke = false }, w.Portatil.Bearer)).StatusCode);

        var all = await AuditAsync(w, w.Admin);
        var managed = await AuditAsync(w, manager);
        foreach (var entries in new[] { all, managed })
        {
            var settings = Assert.Single(Of(entries, "backup.device_settings.updated"));
            Assert.Equal(("User", (Guid?)w.Lucia, "Succeeded"), Who(settings));
            Assert.Equal((w.Portatil.Id, "null", "1048576"), (settings.GetProperty("targetId").GetGuid(), Data(settings, "old"), Data(settings, "new")));

            var read = Assert.Single(Of(entries, "backup.restore.content_read"));
            Assert.Equal(("Device", (Guid?)w.Portatil.Id, "Succeeded"), Who(read));
            Assert.Equal((root, "20", contents.Sum(c => c.Length).ToString()),
                (read.GetProperty("nodeId").GetGuid(), Data(read, "count"), Data(read, "bytes")));

            var restoreDenial = Assert.Single(Of(entries, "backup.access.denied"), e => Data(e, "operation") == "backup.restore.content");
            Assert.Equal(("Device", (Guid?)w.Portatil.Id, "Denied"), Who(restoreDenial));

            var unlinked = Assert.Single(Of(entries, "identity.device.unlinked"));
            Assert.Equal(("Device", (Guid?)w.Portatil.Id, "Succeeded"), Who(unlinked));
            Assert.Equal("false", Data(unlinked, "revoke"));

            var closed = Assert.Single(Of(entries, "storage.access.denied"), e => Data(e, "reason") == "session_kind_not_allowed");
            Assert.Equal(("Device", (Guid?)w.Portatil.Id, "Denied"), Who(closed));
        }

        // The refused settings change is of the superadmin: it is not an entry about a user the manager manages as principal.
        var settingsDenial = Assert.Single(Of(all, "backup.access.denied"), e => Data(e, "operation") == "backup.devices.settings.update");
        Assert.Equal((w.Portatil.Id, "Denied"), (settingsDenial.GetProperty("targetId").GetGuid(), settingsDenial.GetProperty("outcome").GetString()));

        // No sensitive data in the entries of E6 (the entries of the seeding, of earlier epics, are not the subject of this issue).
        string[] actions = ["backup.device_settings.updated", "backup.restore.content_read", "backup.access.denied", "identity.device.unlinked", "storage.access.denied"];
        var text = string.Join('\n', all.Where(e => actions.Contains(e.GetProperty("action").GetString())).Select(e => e.GetRawText()));
        var sensitive = new List<string>
        {
            "/home/lucia", w.Portatil.Bearer, w.Portatil.RefreshToken, w.Portatil.LinkCode, w.Portatil.LinkCode.Replace("-", ""), w.Pwa, "foto00.jpg",
        };
        sensitive.AddRange(contents.Append(foreignContent).Select(c => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(c))));
        Assert.All(sensitive, secret => Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase));

        // Escenario: permiso denegado en la consulta.
        var others = await AuditAsync(w, unrelated);
        Assert.DoesNotContain(others, e => e.GetRawText().Contains(w.Portatil.Id.ToString(), StringComparison.OrdinalIgnoreCase));
        await AssertCodeAsync(await SendAsync(w.Host, HttpMethod.Get, "/api/admin/audit", null, await LoginAsync(w.Host, "marta")),
            HttpStatusCode.Forbidden, "insufficient_role");
    }

    private sealed class SwitchableAuditStore : IAuditEntryStore
    {
        public volatile bool Failing;

        public Task AppendAsync(AuditEntry entry, CancellationToken ct) =>
            Failing ? throw new InvalidOperationException("audit store down") : Task.CompletedTask;
    }

    // Escenario: error, auditoria no disponible
    [Fact]
    public async Task The_limit_change_stays_when_the_audit_cannot_be_written_and_the_loss_is_logged()
    {
        var store = new SwitchableAuditStore();
        var logs = new Identity.CapturingLoggerProvider();
        await using var w = await StartAsync(extra: s =>
        {
            s.AddSingleton<IAuditEntryStore>(store);
            s.AddSingleton<ILoggerProvider>(logs);
        });
        store.Failing = true;

        Assert.Equal(HttpStatusCode.NoContent, (await SettingsAsync(w, w.Portatil.Id, w.Pwa, 1_048_576, "\"0\"")).StatusCode);

        var read = await SendAsync(w.Host, HttpMethod.Get, $"/api/backup/devices/{w.Portatil.Id}/settings", null, w.Pwa);
        Assert.Equal(1_048_576, (await JsonAsync(read)).GetProperty("uploadBandwidthLimitBytesPerSecond").GetInt64());
        Assert.Contains(logs.Messages, m => m.StartsWith("Audit entry lost: backup.device_settings.updated", StringComparison.Ordinal));
    }
}
