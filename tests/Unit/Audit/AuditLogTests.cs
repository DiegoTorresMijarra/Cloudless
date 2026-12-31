using System.Text.Json;
using DeviceCloud.Audit.Application;
using DeviceCloud.Audit.Application.Ports;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Audit.Domain;
using DeviceCloud.Identity.Contracts;
using Xunit;

namespace DeviceCloud.Unit.Tests.Audit;

/// <summary>Issue 0020, application layer: sanitizing of Details, mapping to AuditEntry and the shape of the port.</summary>
public class AuditLogTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

    private sealed class CapturingStore : IAuditEntryStore
    {
        public List<AuditEntry> Entries { get; } = [];

        public Task AppendAsync(AuditEntry entry, CancellationToken ct)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private static AuditRecord Record(IReadOnlyDictionary<string, string>? details = null, string action = "identity.login.failed") =>
        new(At, AuditPrincipal.Anonymous, action, AuditOutcome.Failed, null, null, details ?? new Dictionary<string, string>(), "203.0.113.7");

    // Escenario: intento de registrar un secreto
    [Theory]
    [InlineData("password")]
    [InlineData("Password")]
    [InlineData("token")]
    [InlineData("code")]
    [InlineData("secret")]
    [InlineData("authorization")]
    [InlineData("refresh_token")]
    [InlineData("newPassword")]
    [InlineData("link-code")]
    [InlineData("client_secret")]
    public async Task Details_with_a_blacklisted_key_throws_and_writes_nothing(string key)
    {
        var store = new CapturingStore();
        var log = new AuditLog(store);

        var error = await Assert.ThrowsAsync<InvalidAuditRecordException>(() =>
            log.RecordAsync(Record(new Dictionary<string, string> { [key] = "hunter2" }), CancellationToken.None));

        Assert.Empty(store.Entries);
        Assert.DoesNotContain("hunter2", error.Message);
    }

    [Theory]
    [InlineData("reason")]
    [InlineData("scope")]
    [InlineData("revoke")]
    [InlineData("client_id")]
    public void Harmless_keys_are_accepted(string key) =>
        AuditDetailsSanitizer.EnsureNoSecrets(new Dictionary<string, string> { [key] = "x" });

    [Fact]
    public async Task Malformed_records_are_programming_errors()
    {
        var log = new AuditLog(new CapturingStore());

        await Assert.ThrowsAsync<InvalidAuditRecordException>(() => log.RecordAsync(Record(action: " "), CancellationToken.None));
        await Assert.ThrowsAsync<InvalidAuditRecordException>(() => log.RecordAsync(Record(action: new string('a', 129)), CancellationToken.None));
    }

    [Fact]
    public async Task Maps_the_record_to_an_entry_with_outcome_target_and_source_in_details()
    {
        var store = new CapturingStore();
        var user = Guid.NewGuid();
        var target = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var record = new AuditRecord(At.ToOffset(TimeSpan.FromHours(2)), AuditPrincipal.Token(user, owner),
            IdentityAuditActions.TokenRevoked, AuditOutcome.Succeeded, null, target,
            new Dictionary<string, string> { ["reason"] = "manual", ["scope"] = "account" }, "198.51.100.4");

        await new AuditLog(store).RecordAsync(record, CancellationToken.None);

        var entry = Assert.Single(store.Entries);
        Assert.NotEqual(Guid.Empty, entry.Id);
        Assert.Equal(At, entry.At);
        Assert.Equal(TimeSpan.Zero, entry.At.Offset);
        Assert.Equal("Token", entry.PrincipalType);
        Assert.Equal(user, entry.PrincipalId);
        Assert.Equal("identity.token.revoked", entry.Action);
        Assert.Null(entry.NodeId);

        using var json = JsonDocument.Parse(entry.DetailsJson);
        var root = json.RootElement;
        Assert.Equal("Succeeded", root.GetProperty("outcome").GetString());
        Assert.Equal(target, root.GetProperty("targetId").GetGuid());
        Assert.Equal("198.51.100.4", root.GetProperty("sourceAddress").GetString());
        Assert.Equal(owner, root.GetProperty("onBehalfOfUserId").GetGuid());
        Assert.Equal("manual", root.GetProperty("data").GetProperty("reason").GetString());
        Assert.Equal("account", root.GetProperty("data").GetProperty("scope").GetString());
    }

    [Fact]
    public async Task Absent_optional_values_are_omitted_and_anonymous_has_no_id()
    {
        var store = new CapturingStore();

        await new AuditLog(store).RecordAsync(
            new AuditRecord(At, AuditPrincipal.Anonymous, "identity.login.failed", AuditOutcome.Failed, null, null,
                new Dictionary<string, string> { ["reason"] = "bad_password" }, null), CancellationToken.None);

        var entry = Assert.Single(store.Entries);
        Assert.Null(entry.PrincipalId);
        using var json = JsonDocument.Parse(entry.DetailsJson);
        Assert.False(json.RootElement.TryGetProperty("targetId", out _));
        Assert.False(json.RootElement.TryGetProperty("sourceAddress", out _));
        Assert.Equal("bad_password", json.RootElement.GetProperty("data").GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Caller_details_cannot_overwrite_reserved_fields()
    {
        var store = new CapturingStore();

        await new AuditLog(store).RecordAsync(Record(new Dictionary<string, string> { ["outcome"] = "Succeeded" }), CancellationToken.None);

        using var json = JsonDocument.Parse(Assert.Single(store.Entries).DetailsJson);
        Assert.Equal("Failed", json.RootElement.GetProperty("outcome").GetString());
        Assert.Equal("Succeeded", json.RootElement.GetProperty("data").GetProperty("outcome").GetString());
    }

    // Escenario: la auditoría es solo de inserción
    [Fact]
    public void The_port_exposes_only_RecordAsync()
    {
        var methods = typeof(IAuditLog).GetMethods();

        var only = Assert.Single(methods);
        Assert.Equal("RecordAsync", only.Name);
        Assert.Empty(typeof(IAuditLog).GetProperties());
        Assert.DoesNotContain(typeof(IAuditEntryStore).GetMethods(), m => m.Name != "AppendAsync");
    }

    [Fact]
    public void Every_catalog_action_follows_the_naming_convention_and_is_unique()
    {
        var actions = typeof(IdentityAuditActions).GetFields()
            .Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToArray();

        Assert.Equal(40, actions.Length); // 15.9 (0308, 0310), identity.md 7.2, rows expanded, plus 12.3 (0151), identity.device.unlinked of 13.2 (0182), 15.6 (0259) and 15.2 (0260)
        Assert.Equal(actions.Length, actions.Distinct().Count());
        Assert.All(actions, a => Assert.Matches("^identity(\\.[a-z_]+)+$", a));
    }
}
