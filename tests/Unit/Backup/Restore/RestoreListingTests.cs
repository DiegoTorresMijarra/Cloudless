using Xunit;
using DeviceCloud.Audit.Contracts;
using DeviceCloud.Authorization.Contracts;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Restore;
using DeviceCloud.Backup.Application.Settings;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;
using DeviceCloud.Unit.Tests.Backup.Jobs;

namespace DeviceCloud.Unit.Tests.Backup.Restore;

/// <summary>A Device with two active DeviceRoots; the restore reads of Storage record every call.</summary>
internal sealed class RestoreWorld
{
    public JobWorld Jobs { get; } = new();
    public Guid Root { get; } = Guid.NewGuid();
    public Guid SharedRoot { get; } = Guid.NewGuid();
    public Guid SharedSpace { get; } = Guid.NewGuid();
    public Guid SharedOwner { get; } = Guid.NewGuid();
    public Guid Folder { get; } = Guid.NewGuid();
    public Guid File { get; } = Guid.NewGuid();
    public Guid Elsewhere { get; } = Guid.NewGuid();

    public StorageNodeKind FileKind { get; set; } = StorageNodeKind.File;
    public StorageNodeState FileState { get; set; } = StorageNodeState.Active;
    public RestoreResolveResult? Resolve { get; set; }
    public Guid? VersionNode { get; set; }
    public bool KnownVersion { get; set; } = true;
    public VersionReadResult? Opened { get; set; }
    public List<Guid> OpenedVersions { get; } = [];
    public RestoreListingPage Page { get; set; } = new RestoreListingPage.Listed([], null);
    public RestoreVersionsResult? Versions { get; set; }
    public IReadOnlyList<Guid>? Ancestors { get; set; }
    public HashSet<Guid> Missing { get; } = [];

    public List<IReadOnlyList<string>> ResolvedSegments { get; } = [];
    public List<(Guid Node, bool Recursive, DateTimeOffset? At, bool IncludeTrash, string? Cursor, int Limit)> Listed { get; } = [];
    public List<(Guid Node, bool IncludeTrash)> VersionReads { get; } = [];
    public BackupSettingsSnapshot Settings { get; set; } = new();

    public CurrentPrincipal Device => Jobs.DevicePrincipal;

    private IStorageQueries Storage()
    {
        var (storage, s) = Fake<IStorageQueries>.Create();
        s.Members[nameof(IStorageQueries.ListDeviceRootIdsAsync)] = a =>
            (IReadOnlyList<Guid>)((Guid)a[0]! == Jobs.DeviceId ? [Root, SharedRoot] : []);
        s.Members[nameof(IStorageQueries.GetNodeLocationsManyAsync)] = a => (IReadOnlyDictionary<Guid, NodeLocation>)
            ((IReadOnlyCollection<Guid>)a[0]!).ToDictionary(id => id, id => id == SharedRoot
                ? new NodeLocation(SharedSpace, SharedOwner, StorageNodeKind.DeviceRoot, Jobs.DeviceId, StorageNodeState.Active)
                : new NodeLocation(Jobs.Space, Jobs.Owner, StorageNodeKind.DeviceRoot, Jobs.DeviceId, StorageNodeState.Active));
        s.Members[nameof(IStorageQueries.GetNodeNamesAsync)] = a => (IReadOnlyDictionary<Guid, string>)((IReadOnlyCollection<Guid>)a[0]!)
            .ToDictionary(id => id, id => id == Folder ? "Docs" : id == File ? "a.txt" : "Portátil");
        s.Members[nameof(IStorageQueries.GetUserStorageSummaryAsync)] = a => (Guid)a[0]! == SharedOwner
            ? new UserStorageSummary(SharedOwner, 0, null, [new SpaceStorageSummary(SharedSpace, "Familia", "shared", 0, null)])
            : new UserStorageSummary(Jobs.Owner, 0, null, [new SpaceStorageSummary(Jobs.Space, "Lucía", "personal", 0, null)]);
        s.Members[nameof(IStorageQueries.IsInSubtreeAsync)] = a => (Guid)a[0]! == File || (Guid)a[0]! == Folder || (Guid)a[0]! == Root;
        s.Members[nameof(IStorageQueries.GetNodeLocationAsync)] = a => Missing.Contains((Guid)a[0]!) ? null : new NodeLocation(Jobs.Space, Jobs.Owner,
            (Guid)a[0]! == File ? FileKind : StorageNodeKind.Folder, null, (Guid)a[0]! == File ? FileState : StorageNodeState.Active);
        s.Members[nameof(IStorageQueries.GetAncestorIdsAsync)] = a => (IReadOnlyList<Guid>)(Ancestors ?? ((Guid)a[0]! == Elsewhere
            ? [Elsewhere, Jobs.Space]
            : [(Guid)a[0]!, Folder, Root, Jobs.Space]));
        s.Members[nameof(IStorageQueries.GetVersionNodeIdAsync)] = _ => KnownVersion ? (Guid?)(VersionNode ?? File) : null;
        return storage;
    }

    private IStorageRestoreReads Reads()
    {
        var (reads, r) = Fake<IStorageRestoreReads>.Create();
        r.Members[nameof(IStorageRestoreReads.ResolvePathAsync)] = a =>
        {
            ResolvedSegments.Add((IReadOnlyList<string>)a[2]!);
            return Resolve ?? new RestoreResolveResult.Found(Folder, StorageNodeKind.Folder, "Docs", false);
        };
        r.Members[nameof(IStorageRestoreReads.ListAsync)] = a =>
        {
            Listed.Add(((Guid)a[1]!, (bool)a[2]!, (DateTimeOffset?)a[3], (bool)a[4]!, (string?)a[5], (int)a[6]!));
            return Page;
        };
        r.Members[nameof(IStorageRestoreReads.ListVersionsAsync)] = a =>
        {
            VersionReads.Add(((Guid)a[1]!, (bool)a[2]!));
            return Versions ?? new RestoreVersionsResult.Found(File, FileState == StorageNodeState.Trashed, []);
        };
        r.Members[nameof(IStorageRestoreReads.OpenVersionAsync)] = a =>
        {
            OpenedVersions.Add((Guid)a[1]!);
            return Opened ?? new VersionReadResult.NotFound();
        };
        return reads;
    }

    private IStorageIngestion Ingestion()
    {
        var (ingestion, g) = Fake<IStorageIngestion>.Create();
        g.Members[nameof(IStorageIngestion.ValidateName)] = a =>
            ((string)a[0]!).Contains('\0') ? new NameValidationResult.Invalid("invalid_name") : new NameValidationResult.Ok((string)a[0]!);
        return ingestion;
    }

    private RestoreAccess Access() => new(Jobs.Support(), Storage());

    public RestoreDownloadGate Gate { get; } = new();

    public OpenRestoreContent Content()
    {
        Jobs.Settings = new FixedRestoreSettings(Settings);
        var support = Jobs.Support();
        return new OpenRestoreContent(new RestoreAccess(support, Storage()), support, Reads(), Storage(), Gate, Jobs.Audit);
    }

    public ListRestoreRoots Roots() => new(Access(), Storage());

    public ListRestoreEntries Entries()
    {
        Jobs.Settings = new FixedRestoreSettings(Settings);
        return new ListRestoreEntries(Access(), Reads(), Ingestion(), Jobs.Settings, Jobs.Clock);
    }

    public ListRestoreVersions FileVersions() => new(Access(), Reads(), Storage());

    private sealed class FixedRestoreSettings(BackupSettingsSnapshot snapshot) : IBackupSettings
    {
        public BackupSettingsSnapshot Current => snapshot;
    }
}

public sealed class RestoreListingTests
{
    private static RestoreListingQuery Query(Guid root, string? path = "", string? at = null, bool includeTrash = false, int? limit = null,
        string? cursor = null) => new(root, path, false, at, includeTrash, cursor, limit);

    // Escenario: DeviceRoots del Dispositivo que llama
    [Fact]
    public async Task The_roots_are_the_active_DeviceRoots_of_the_Device_with_their_Space()
    {
        var w = new RestoreWorld();

        var result = await w.Roots().ExecuteAsync(w.Device, null, default);

        Assert.True(result.IsOk, result.Code);
        Assert.Equal(
            new[]
            {
                new RestoreRootView(w.SharedRoot, "Portátil", w.SharedSpace, "Familia", "shared"),
                new RestoreRootView(w.Root, "Portátil", w.Jobs.Space, "Lucía", "personal"),
            },
            result.Value);
    }

    [Fact]
    public async Task A_principal_that_is_not_a_Device_is_refused()
    {
        var w = new RestoreWorld();

        var result = await w.Roots().ExecuteAsync(w.Jobs.Pwa, null, default);

        Assert.Equal("device_session_required", result.Code);
    }

    [Fact]
    public async Task A_revoked_Device_is_not_active()
    {
        var w = new RestoreWorld();
        w.Jobs.DeviceStatus = IdentityDeviceStatus.Revoked;

        var result = await w.Roots().ExecuteAsync(w.Device, null, default);

        Assert.Equal("device_not_active", result.Code);
    }

    // Escenario: la comprobación de DeviceRoot va antes de autorizar en Storage
    [Fact]
    public async Task A_root_that_is_not_an_active_DeviceRoot_of_the_Device_never_reaches_Storage_and_is_audited()
    {
        var w = new RestoreWorld();

        var result = await w.Entries().ExecuteAsync(w.Device, Query(w.Elsewhere), "10.0.0.9", default);

        Assert.Equal("node_not_found", result.Code);
        Assert.Empty(w.ResolvedSegments);
        Assert.Empty(w.Listed);
        var entry = Assert.Single(w.Jobs.Audit.Records);
        Assert.Equal(("backup.access.denied", AuditOutcome.Denied), (entry.Action, entry.Outcome));
        Assert.Equal((w.Elsewhere, w.Jobs.DeviceId), (entry.NodeId!.Value, entry.TargetId!.Value));
        Assert.Equal("10.0.0.9", entry.SourceAddress);
    }

    [Fact]
    public async Task A_listing_resolves_the_path_under_the_root_and_lists_with_the_default_page()
    {
        var w = new RestoreWorld();
        var entry = new RestoreEntry(w.File, "a.txt", StorageNodeKind.File, Guid.NewGuid(), 3, "ab", JobWorld.Now, 3, false, null);
        w.Page = new RestoreListingPage.Listed([entry], "next");

        var result = await w.Entries().ExecuteAsync(w.Device,
            Query(w.Root, "Docs/Sub", "2026-12-01T10:00:00+01:00", includeTrash: true, cursor: "c"), null, default);

        Assert.True(result.IsOk, result.Code);
        Assert.Equal(new[] { "Docs", "Sub" }, Assert.Single(w.ResolvedSegments));
        Assert.Equal((w.Folder, false, (DateTimeOffset?)new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero), true, (string?)"c", 1000),
            Assert.Single(w.Listed));
        Assert.Equal((w.Folder, "Docs", "next"), (result.Value!.BaseNodeId, result.Value.BasePath, result.Value.NextCursor));
        Assert.Equal(entry, Assert.Single(result.Value.Items));
        Assert.Empty(w.Jobs.Audit.Records);
    }

    [Theory]
    [InlineData("Docs/../Otro")]
    [InlineData("./Docs")]
    [InlineData("Docs//a")]
    [InlineData("/Docs")]
    [InlineData("Docs/")]
    [InlineData("Docs/a\0b")]
    public async Task A_path_with_a_segment_that_is_not_a_name_is_invalid_path(string path)
    {
        var w = new RestoreWorld();

        var result = await w.Entries().ExecuteAsync(w.Device, Query(w.Root, path), null, default);

        Assert.Equal("invalid_path", result.Code);
        Assert.Empty(w.ResolvedSegments);
    }

    [Theory]
    [InlineData("2027-01-01T00:00:00Z")]
    [InlineData("2026-12-10T09:00:01Z")]
    [InlineData("2026-12-01")]
    [InlineData("2026-12-01T10:00:00")]
    [InlineData("2026-13-01T10:00:00Z")]
    [InlineData("ayer")]
    [InlineData("")]
    public async Task An_at_that_is_not_a_past_RFC_3339_instant_is_invalid_at(string at)
    {
        var w = new RestoreWorld();

        var result = await w.Entries().ExecuteAsync(w.Device, Query(w.Root, at: at), null, default);

        Assert.Equal("invalid_at", result.Code);
        Assert.Empty(w.Listed);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(-1, null)]
    [InlineData(201, null)]
    [InlineData(200, 200)]
    [InlineData(null, 200)]
    public async Task The_limit_is_bounded_by_RestoreListingPageMax(int? asked, int? used)
    {
        var w = new RestoreWorld { Settings = new BackupSettingsSnapshot { RestoreListingPageMax = 200 } };
        if (asked is null) used = 200;

        var result = await w.Entries().ExecuteAsync(w.Device, Query(w.Root, limit: asked), null, default);

        if (used is null)
            Assert.Equal("invalid_query", result.Code);
        else
            Assert.Equal(used, Assert.Single(w.Listed).Limit);
    }

    [Fact]
    public async Task What_Storage_does_not_show_is_node_not_found_and_audited()
    {
        var w = new RestoreWorld { Resolve = new RestoreResolveResult.NotFound() };

        var result = await w.Entries().ExecuteAsync(w.Device, Query(w.Root, "nada"), null, default);

        Assert.Equal("node_not_found", result.Code);
        Assert.Equal("backup.access.denied", Assert.Single(w.Jobs.Audit.Records).Action);
    }

    [Fact]
    public async Task A_cursor_Storage_refuses_is_invalid_cursor()
    {
        var w = new RestoreWorld { Page = new RestoreListingPage.InvalidCursor() };

        var result = await w.Entries().ExecuteAsync(w.Device, Query(w.Root, cursor: "x"), null, default);

        Assert.Equal("invalid_cursor", result.Code);
    }

    // Escenario: Versiones de un File
    [Fact]
    public async Task The_Versions_of_a_File_under_a_root_come_with_its_path_from_the_DeviceRoot()
    {
        var w = new RestoreWorld();
        var version = new RestoreVersion(Guid.NewGuid(), 3, "ab", JobWorld.Now, JobWorld.Now, true, w.Jobs.DeviceId);
        w.Versions = new RestoreVersionsResult.Found(w.File, false, [version]);

        var result = await w.FileVersions().ExecuteAsync(w.Device, w.File, false, null, default);

        Assert.True(result.IsOk, result.Code);
        Assert.Equal((w.File, "Docs/a.txt", false), (result.Value!.NodeId, result.Value.Path, result.Value.Trashed));
        Assert.Equal(version, Assert.Single(result.Value.Versions));
    }

    // Escenario: un File fuera de los DeviceRoot del Dispositivo, aunque Authorization lo permitiera
    [Fact]
    public async Task A_File_outside_the_roots_is_node_not_found_before_asking_Storage()
    {
        var w = new RestoreWorld();

        var result = await w.FileVersions().ExecuteAsync(w.Device, w.Elsewhere, true, null, default);

        Assert.Equal("node_not_found", result.Code);
        Assert.Empty(w.VersionReads);
        var entry = Assert.Single(w.Jobs.Audit.Records);
        Assert.Equal(("backup.access.denied", AuditOutcome.Denied), (entry.Action, entry.Outcome));
        Assert.Equal(w.Elsewhere, entry.NodeId);
    }

    [Fact]
    public async Task The_Versions_of_a_folder_are_not_a_file()
    {
        var w = new RestoreWorld();

        var result = await w.FileVersions().ExecuteAsync(w.Device, w.Folder, false, null, default);

        Assert.Equal("not_a_file", result.Code);
    }

    // Escenario: la papelera solo con includeTrash
    [Fact]
    public async Task A_trashed_File_needs_includeTrash()
    {
        var w = new RestoreWorld { FileState = StorageNodeState.Trashed };

        var without = await w.FileVersions().ExecuteAsync(w.Device, w.File, false, null, default);
        var with = await w.FileVersions().ExecuteAsync(w.Device, w.File, true, null, default);

        Assert.Equal("node_not_found", without.Code);
        Assert.True(with.IsOk, with.Code);
        Assert.True(with.Value!.Trashed);
        Assert.Equal((w.File, true), Assert.Single(w.VersionReads));
        Assert.Equal("backup.access.denied", Assert.Single(w.Jobs.Audit.Records).Action);
    }

    private static AuthorizationDecision ReadRefused(string action, Guid node, Guid refused) => action == NodeActions.Read && node == refused
        ? new AuthorizationDecision.Denied(DenialReason.NotPermitted)
        : new AuthorizationDecision.Allowed(false);

    // Review of 0184: a DeviceRoot whose read was withdrawn does not tell the name of its Space.
    [Fact]
    public async Task A_root_without_read_is_not_listed()
    {
        var w = new RestoreWorld();
        w.Jobs.Rule = (_, action, node) => ReadRefused(action, node, w.SharedRoot);

        var result = await w.Roots().ExecuteAsync(w.Device, null, default);

        Assert.Equal([w.Root], result.Value!.Select(r => r.NodeId));
    }

    [Fact]
    public async Task A_folder_without_read_is_node_not_found_rather_than_not_a_file()
    {
        var w = new RestoreWorld();
        w.Jobs.Rule = (_, action, node) => ReadRefused(action, node, w.Folder);

        var result = await w.FileVersions().ExecuteAsync(w.Device, w.Folder, false, null, default);

        Assert.Equal("node_not_found", result.Code);
        Assert.Equal("backup.access.denied", Assert.Single(w.Jobs.Audit.Records).Action);
    }

    [Fact]
    public async Task A_File_that_left_the_roots_while_it_was_read_is_node_not_found()
    {
        var w = new RestoreWorld();
        w.Ancestors = [w.File, w.Jobs.Space];

        var result = await w.FileVersions().ExecuteAsync(w.Device, w.File, false, null, default);

        Assert.Equal("node_not_found", result.Code);
    }

    // Review of 0184: a made-up id must not make its own audit row (authorization.md 8.3 aggregates by Node).
    [Fact]
    public async Task A_denial_names_the_Node_only_if_it_exists()
    {
        var w = new RestoreWorld();
        var unknown = Guid.NewGuid();
        w.Missing.Add(unknown);

        await w.Entries().ExecuteAsync(w.Device, Query(unknown), null, default);
        await w.FileVersions().ExecuteAsync(w.Device, unknown, false, null, default);

        Assert.Equal(new Guid?[] { null, null }, w.Jobs.Audit.Records.Select(r => r.NodeId));
    }
}
