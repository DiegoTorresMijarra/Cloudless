using DeviceCloud.Audit.Application;
using DeviceCloud.Audit.Application.Ports;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Audit.Domain;
using DeviceCloud.Storage.Contracts;
using Xunit;

namespace DeviceCloud.Unit.Tests.Audit;

/// <summary>Issue 0089, application layer: aggregation key and window, resolution of SpaceId and PrincipalUserId, settings.</summary>
public class AuditAggregationTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 8, 12, 0, 45, TimeSpan.Zero);
    private static readonly Guid UserId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid NodeId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid SpaceId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly AuditAggregationSettings Settings = AuditAggregationSettings.Default;

    private sealed class CapturingStore : IAuditEntryStore
    {
        public List<AuditEntry> Entries { get; } = [];

        public Task AppendAsync(AuditEntry entry, CancellationToken ct)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSpaces(Guid? space, bool fail = false) : IAuditSpaceResolver
    {
        public int Calls { get; private set; }

        public Task<Guid?> ResolveSpaceAsync(Guid nodeId, CancellationToken ct)
        {
            Calls++;
            if (fail) throw new InvalidOperationException("boom");
            return Task.FromResult(space);
        }
    }

    private sealed class FakeQueries(NodeLocation? location) : IStorageQueries
    {
        public Task<IReadOnlyList<ActiveQuotaReservationDetail>> ListActiveQuotaReservationsByScopeAsync(Guid? spaceId, Guid? userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid?> GetVersionNodeIdAsync(Guid versionId, CancellationToken ct) => throw new NotSupportedException();

        public Task<NodeLocation?> GetNodeLocationAsync(Guid nodeId, CancellationToken ct) => Task.FromResult(location);
        public Task<IReadOnlyList<Guid>> GetAncestorIdsAsync(Guid nodeId, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> IsInSubtreeAsync(Guid nodeId, IReadOnlyCollection<Guid> roots, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<Guid>> ListDeviceRootIdsAsync(Guid deviceId, CancellationToken ct) => throw new NotSupportedException();
        public Task<UserStorageSummary> GetUserStorageSummaryAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<Guid>> ListSpaceIdsOwnedByAsync(IReadOnlyCollection<Guid> ownerUserIds, CancellationToken ct) => throw new NotSupportedException();
        public Task<StorageSpaceSummary?> GetSpaceSummaryAsync(Guid spaceId, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<Guid>> ListSubtreeNodeIdsAsync(Guid rootId, Guid? cursor, int limit, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, string>> GetNodeNamesAsync(IReadOnlyCollection<Guid> nodeIds, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>> GetAncestorIdsManyAsync(IReadOnlyCollection<Guid> nodeIds, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<Guid, NodeLocation>> GetNodeLocationsManyAsync(IReadOnlyCollection<Guid> nodeIds, CancellationToken ct) => throw new NotSupportedException();

    }

    private static AuditRecord Record(
        string action, DateTimeOffset? at = null, AuditPrincipal? principal = null, Guid? nodeId = null, string? source = "203.0.113.7",
        Dictionary<string, string>? details = null, Guid? target = null) =>
        new(at ?? At, principal ?? AuditPrincipal.User(UserId), action, AuditOutcome.Denied, nodeId ?? NodeId, target, details ?? [], source);

    // identity.md 15.10: an expired proof must not be counted as one presented by another Session.
    [Fact]
    public void Rejected_proofs_with_different_reasons_do_not_share_an_entry()
    {
        AggregationSlot Slot(string reason) => AuditAggregation.TryCompute(
            Record("identity.reauthentication.proof_rejected", details: new() { ["reason"] = reason }), Settings)!;

        Assert.NotEqual(Slot("expired").Key, Slot("other_session").Key);
        Assert.Equal(Slot("expired").Key, Slot("expired").Key);
    }

    // mcp.md 9: one entry per credential and limit.
    [Fact]
    public void Rate_limits_of_different_kinds_do_not_share_an_entry()
    {
        AggregationSlot Slot(string limit) => AuditAggregation.TryCompute(
            Record("mcp.rate_limited", details: new() { ["limit"] = limit }), Settings)!;

        Assert.NotEqual(Slot("requests_per_minute").Key, Slot("write_bytes_per_hour").Key);
    }

    // mcp.md 9, issue 0283: one entry per credential, tool and reason.
    [Fact]
    public void Rejected_confirmations_of_different_tools_or_reasons_do_not_share_an_entry()
    {
        AggregationSlot Slot(string tool, string reason) => AuditAggregation.TryCompute(
            Record("mcp.confirmation.rejected", details: new() { ["tool"] = tool, ["reason"] = reason }), Settings)!;

        Assert.NotEqual(Slot("delete_files", "expired").Key, Slot("delete_files", "bad_signature").Key);
        Assert.NotEqual(Slot("delete_files", "expired").Key, Slot("move_file", "expired").Key);
        Assert.Equal(Slot("delete_files", "expired").Key, Slot("delete_files", "expired").Key);
    }

    // Escenario: tres denegaciones en la misma ventana
    [Theory]
    [InlineData("identity.oauth_client.authentication_failed")]
    [InlineData("identity.access.denied")]
    [InlineData("identity.reauthentication.proof_rejected")]
    [InlineData("storage.access.denied")]
    [InlineData("authorization.access.denied")]
    [InlineData("backup.access.denied")]
    [InlineData("settings.access.denied")]
    [InlineData("ingest.access.denied")]
    [InlineData("ingest.upload.hash_mismatch")]
    [InlineData("ingest.upload.metadata_mismatch")]
    [InlineData("storage.superadmin.access")]
    [InlineData("authorization.superadmin.access")]
    [InlineData("authorization.admin.access")]
    [InlineData("backup.restore.content_read")]
    [InlineData("mcp.rate_limited")]
    [InlineData("mcp.confirmation.rejected")]
    public void Listed_actions_get_a_key_and_the_same_key_for_identical_records(string action)
    {
        var first = AuditAggregation.TryCompute(Record(action), Settings);
        var second = AuditAggregation.TryCompute(Record(action, At.AddSeconds(2)), Settings);

        Assert.NotNull(first);
        Assert.Equal(first!.Key, second!.Key);
        Assert.Matches("^[0-9a-f]{64}$", first.Key);
    }

    // Escenarios: login fallido, mutaciones y Versiones no se agregan (Q43)
    [Theory]
    [InlineData("identity.login.failed")]
    [InlineData("storage.node.created")]
    [InlineData("storage.version.created")]
    [InlineData("authorization.grant.created")]
    [InlineData("ingest.upload.failed")]
    [InlineData("backup.run.finished")]
    public void Actions_outside_the_closed_list_are_never_aggregated(string action) =>
        Assert.Null(AuditAggregation.TryCompute(Record(action), Settings));

    // Escenarios: Nodos distintos, direcciones distintas
    [Fact]
    public void Key_changes_with_node_source_target_principal_and_action()
    {
        var baseKey = AuditAggregation.TryCompute(Record("storage.access.denied"), Settings)!.Key;

        var others = new[]
        {
            Record("storage.access.denied", nodeId: Guid.NewGuid()),
            Record("storage.access.denied", source: "198.51.100.9"),
            Record("storage.access.denied", source: null),
            Record("storage.access.denied", target: Guid.NewGuid()),
            Record("storage.access.denied", principal: AuditPrincipal.User(Guid.NewGuid())),
            Record("storage.access.denied", principal: AuditPrincipal.Token(UserId)),
            Record("identity.access.denied"),
        };

        foreach (var other in others)
            Assert.NotEqual(baseKey, AuditAggregation.TryCompute(other, Settings)!.Key);
    }

    // Q53: via forma parte de la clave; viaUserId no
    [Fact]
    public void Via_is_part_of_the_key_of_admin_access_and_viaUserId_is_not()
    {
        string KeyOf(string? via, string? viaUser, string action = "authorization.admin.access")
        {
            var details = new Dictionary<string, string>();
            if (via is not null) details["via"] = via;
            if (viaUser is not null) details["viaUserId"] = viaUser;
            return AuditAggregation.TryCompute(Record(action, details: details), Settings)!.Key;
        }

        Assert.NotEqual(KeyOf("space", null), KeyOf("owner", null));
        Assert.Equal(KeyOf("space", "a"), KeyOf("space", "b"));
        Assert.Equal(KeyOf("space", null, "storage.superadmin.access"), KeyOf("owner", null, "storage.superadmin.access"));
    }

    [Fact]
    public void Window_start_is_the_floor_of_the_instant_to_the_window_of_its_kind()
    {
        var denial = AuditAggregation.TryCompute(Record("storage.access.denied"), Settings)!;
        var privileged = AuditAggregation.TryCompute(Record("storage.superadmin.access", At.AddMinutes(14)), Settings)!;

        Assert.Equal(new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero), denial.WindowStart);
        Assert.Equal(new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero), privileged.WindowStart);
        Assert.Equal(new DateTimeOffset(2026, 12, 8, 12, 15, 0, TimeSpan.Zero),
            AuditAggregation.TryCompute(Record("storage.superadmin.access", At.AddMinutes(15)), Settings)!.WindowStart);
    }

    [Fact]
    public void Window_start_follows_the_configured_window()
    {
        var settings = new AuditAggregationSettings(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(1));

        Assert.Equal(new DateTimeOffset(2026, 12, 8, 12, 0, 40, TimeSpan.Zero),
            AuditAggregation.TryCompute(Record("storage.access.denied"), settings)!.WindowStart);
        Assert.Equal(new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero),
            AuditAggregation.TryCompute(Record("storage.superadmin.access"), settings)!.WindowStart);
    }

    [Fact]
    public void Window_start_is_expressed_in_utc_whatever_the_offset_of_the_record()
    {
        var local = Record("storage.access.denied", new DateTimeOffset(2026, 12, 8, 14, 0, 45, TimeSpan.FromHours(2)));
        var slot = AuditAggregation.TryCompute(local, Settings)!;

        Assert.Equal(TimeSpan.Zero, slot.WindowStart.Offset);
        Assert.Equal(new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero), slot.WindowStart);
    }

    [Fact]
    public async Task Aggregated_entry_carries_key_window_and_a_repeat_count_of_one()
    {
        var store = new CapturingStore();
        await new AuditLog(store, Settings).RecordAsync(Record("storage.access.denied"), CancellationToken.None);

        var entry = Assert.Single(store.Entries);
        Assert.NotNull(entry.AggregationKey);
        Assert.Equal(new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero), entry.WindowStart);
        Assert.Equal(1, entry.RepeatCount);
        Assert.Equal(At, entry.LastAt);
    }

    [Fact]
    public async Task Not_aggregated_entry_has_no_key_and_no_window()
    {
        var store = new CapturingStore();
        await new AuditLog(store, Settings).RecordAsync(Record("identity.login.failed"), CancellationToken.None);

        var entry = Assert.Single(store.Entries);
        Assert.Null(entry.AggregationKey);
        Assert.Null(entry.WindowStart);
        Assert.Equal(1, entry.RepeatCount);
    }

    // Columnas: Outcome, TargetId, SourceAddress
    [Fact]
    public async Task Entry_exposes_outcome_target_and_source_address_as_columns()
    {
        var store = new CapturingStore();
        var target = Guid.NewGuid();
        await new AuditLog(store).RecordAsync(Record("storage.node.created", target: target), CancellationToken.None);

        var entry = Assert.Single(store.Entries);
        Assert.Equal("Denied", entry.Outcome);
        Assert.Equal(target, entry.TargetId);
        Assert.Equal("203.0.113.7", entry.SourceAddress);
    }

    [Fact]
    public async Task PrincipalUserId_is_the_owner_user_of_the_principal()
    {
        var owner = Guid.NewGuid();
        var cases = new (AuditPrincipal Principal, Guid? Expected)[]
        {
            (AuditPrincipal.User(UserId), UserId),
            (AuditPrincipal.Token(Guid.NewGuid(), owner), owner),
            (AuditPrincipal.Device(Guid.NewGuid(), owner), owner),
            (AuditPrincipal.Token(Guid.NewGuid()), null),
            (AuditPrincipal.System, null),
            (AuditPrincipal.Anonymous, null),
        };

        foreach (var (principal, expected) in cases)
        {
            var store = new CapturingStore();
            await new AuditLog(store).RecordAsync(Record("storage.node.created", principal: principal), CancellationToken.None);
            Assert.Equal(expected, Assert.Single(store.Entries).PrincipalUserId);
        }
    }

    // SpaceId
    [Fact]
    public async Task SpaceId_is_resolved_from_the_node_when_missing()
    {
        var store = new CapturingStore();
        var spaces = new FakeSpaces(SpaceId);
        await new AuditLog(store, Settings, spaces).RecordAsync(Record("storage.node.created"), CancellationToken.None);

        Assert.Equal(SpaceId, Assert.Single(store.Entries).SpaceId);
        Assert.Equal(1, spaces.Calls);
    }

    [Fact]
    public async Task Explicit_SpaceId_wins_and_is_not_resolved()
    {
        var store = new CapturingStore();
        var spaces = new FakeSpaces(Guid.NewGuid());
        var explicitSpace = Guid.NewGuid();
        await new AuditLog(store, Settings, spaces).RecordAsync(Record("storage.node.created") with { SpaceId = explicitSpace }, CancellationToken.None);

        Assert.Equal(explicitSpace, Assert.Single(store.Entries).SpaceId);
        Assert.Equal(0, spaces.Calls);
    }

    [Fact]
    public async Task Without_node_there_is_no_resolution_and_no_space()
    {
        var store = new CapturingStore();
        var spaces = new FakeSpaces(SpaceId);
        var record = Record("identity.login.failed") with { NodeId = null };
        await new AuditLog(store, Settings, spaces).RecordAsync(record, CancellationToken.None);

        Assert.Null(Assert.Single(store.Entries).SpaceId);
        Assert.Equal(0, spaces.Calls);
    }

    [Fact]
    public async Task A_failing_resolver_does_not_prevent_the_entry()
    {
        var store = new CapturingStore();
        await new AuditLog(store, Settings, new FakeSpaces(null, fail: true)).RecordAsync(Record("storage.node.created"), CancellationToken.None);

        Assert.Null(Assert.Single(store.Entries).SpaceId);
    }

    [Fact]
    public async Task Storage_resolver_returns_the_space_of_the_node_and_null_when_it_does_not_exist()
    {
        var found = new StorageQueriesSpaceResolver(new FakeQueries(new NodeLocation(SpaceId, UserId, StorageNodeKind.File, null, StorageNodeState.Active)));
        var missing = new StorageQueriesSpaceResolver(new FakeQueries(null));

        Assert.Equal(SpaceId, await found.ResolveSpaceAsync(NodeId, CancellationToken.None));
        Assert.Null(await missing.ResolveSpaceAsync(NodeId, CancellationToken.None));
    }

    // Escenario: ajuste no válido
    [Fact]
    public void Default_settings_are_valid_and_match_the_documented_defaults()
    {
        Assert.Empty(Settings.Validate());
        Assert.Equal(TimeSpan.FromSeconds(60), Settings.DenialWindow);
        Assert.Equal(TimeSpan.FromMinutes(15), Settings.PrivilegedAccessWindow);
    }

    [Theory]
    [InlineData(1, 900, "Audit:DenialAggregationWindow")]
    [InlineData(9, 900, "Audit:DenialAggregationWindow")]
    [InlineData(3601, 900, "Audit:DenialAggregationWindow")]
    [InlineData(60, 59, "Audit:PrivilegedAccessAggregationWindow")]
    [InlineData(60, 86401, "Audit:PrivilegedAccessAggregationWindow")]
    public void Out_of_range_windows_are_reported_with_the_name_of_the_setting(int denialSeconds, int privilegedSeconds, string name)
    {
        var errors = new AuditAggregationSettings(TimeSpan.FromSeconds(denialSeconds), TimeSpan.FromSeconds(privilegedSeconds)).Validate();

        Assert.Contains(errors, e => e.StartsWith(name, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(10, 60)]
    [InlineData(3600, 86400)]
    public void Range_limits_are_inclusive(int denialSeconds, int privilegedSeconds) =>
        Assert.Empty(new AuditAggregationSettings(TimeSpan.FromSeconds(denialSeconds), TimeSpan.FromSeconds(privilegedSeconds)).Validate());

    // Escenario: IAuditLog sin modificar ni borrar
    [Fact]
    public void IAuditLog_exposes_only_RecordAsync()
    {
        var methods = typeof(IAuditLog).GetMethods().Select(m => m.Name).ToArray();

        Assert.Equal(["RecordAsync"], methods);
    }
}
