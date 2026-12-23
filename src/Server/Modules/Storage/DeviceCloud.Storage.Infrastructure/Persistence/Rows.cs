using DeviceCloud.Storage.Domain;

namespace DeviceCloud.Storage.Infrastructure.Persistence;

// Persistence rows: plain classes that EF Core maps one to one to the tables of the schema `storage`. The domain types have
// private constructors and value objects, so the repositories translate between them and these rows (ADR-0006).

internal sealed class SpaceRow
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string NormalizedName { get; set; } = "";
    public SpaceKind Kind { get; set; }
    public Guid OwnerUserId { get; set; }
    public Guid? CreatedByUserId { get; set; }
    public Guid RootNodeId { get; set; }
    public long? QuotaBytes { get; set; }
    public bool VersioningEnabled { get; set; }
    public int? MaxVersions { get; set; }
    public int? MaxAgeDays { get; set; }
    public int TrashDays { get; set; }
    public SpaceState State { get; set; }
    public DateTimeOffset? OwnerInactiveSince { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public static SpaceRow From(Space space) => new SpaceRow { Id = space.Id.Value }.CopyFrom(space);

    /// <summary>Copies every column from the domain object (the row keeps its original <c>xmin</c>).</summary>
    public SpaceRow CopyFrom(Space space)
    {
        Name = space.Name.Value;
        NormalizedName = space.Name.NormalizedName;
        Kind = space.Kind;
        OwnerUserId = space.OwnerUserId.Value;
        CreatedByUserId = space.CreatedByUserId?.Value;
        RootNodeId = space.RootNodeId.Value;
        QuotaBytes = space.QuotaBytes;
        VersioningEnabled = space.Versioning.Enabled;
        MaxVersions = space.Versioning.MaxVersions;
        MaxAgeDays = space.Versioning.MaxAgeDays;
        TrashDays = space.TrashDays;
        State = space.State;
        OwnerInactiveSince = space.OwnerInactiveSince;
        CreatedAt = space.CreatedAt;
        UpdatedAt = space.UpdatedAt;
        return this;
    }

    public Space ToDomain() => Space.Rehydrate(new SpaceId(Id), NodeName.Create(Name), Kind, new UserId(OwnerUserId),
        CreatedByUserId is { } c ? new UserId(c) : null, new NodeId(RootNodeId), QuotaBytes, TrashDays,
        VersioningPolicy.Create(VersioningEnabled, MaxVersions, MaxAgeDays), State, OwnerInactiveSince, CreatedAt, UpdatedAt);
}

internal sealed class NodeRow
{
    public Guid Id { get; set; }
    public Guid SpaceId { get; set; }
    public Guid? ParentId { get; set; }
    public NodeKind Kind { get; set; }
    public string Name { get; set; } = "";
    public string NormalizedName { get; set; } = "";
    public Guid? DeviceId { get; set; }
    public NodeState State { get; set; }
    public DateTimeOffset? TrashedAt { get; set; }
    public PrincipalType? TrashedByType { get; set; }
    public Guid? TrashedById { get; set; }
    public Guid? TrashedByUserId { get; set; }
    public Guid? TrashRootId { get; set; }
    public DateTimeOffset? PurgeStartedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public static NodeRow From(Node node) => new()
    {
        Id = node.Id.Value,
        SpaceId = node.SpaceId.Value,
        ParentId = node.ParentId?.Value,
        Kind = node.Kind,
        Name = node.Name.Value,
        NormalizedName = node.Name.NormalizedName,
        DeviceId = node.DeviceId?.Value,
        State = node.State,
        TrashedAt = node.TrashedAt,
        TrashedByType = node.TrashedBy?.Type,
        TrashedById = node.TrashedBy?.Id,
        TrashedByUserId = node.TrashedBy?.OwnerUserId.Value,
        TrashRootId = node.TrashRootId?.Value,
        PurgeStartedAt = node.PurgeStartedAt,
        CreatedAt = node.CreatedAt,
        UpdatedAt = node.UpdatedAt,
    };

    public Node ToDomain() => Node.Rehydrate(new NodeId(Id), new Domain.SpaceId(SpaceId), ParentId is { } p ? new NodeId(p) : null, Kind,
        NodeName.Create(Name), DeviceId is { } d ? new Domain.DeviceId(d) : null, State, TrashedAt,
        TrashedByType is { } t ? new PrincipalRef(t, TrashedById!.Value, new UserId(TrashedByUserId!.Value)) : null,
        TrashRootId is { } r ? new NodeId(r) : null, PurgeStartedAt, CreatedAt, UpdatedAt);
}

internal sealed class NodeClosureRow
{
    public Guid AncestorId { get; set; }
    public Guid DescendantId { get; set; }
    public int Depth { get; set; }
}

internal sealed class DeletedIdempotencyKeyRow
{
    public string IdempotencyKey { get; set; } = "";
    public Guid VersionId { get; set; }
    public Guid NodeId { get; set; }
    public string FileName { get; set; } = "";
}

internal sealed class FileVersionRow
{
    public Guid Id { get; set; }
    public Guid NodeId { get; set; }
    public string BlobHash { get; set; } = "";
    public long Size { get; set; }
    public DateTimeOffset SourceMTime { get; set; }
    public DateTimeOffset UploadedAt { get; set; }
    public PrincipalType UploadedByType { get; set; }
    public Guid UploadedById { get; set; }
    public Guid UploadedByUserId { get; set; }
    public Guid? DeviceId { get; set; }
    public bool IsCurrent { get; set; }
    public DateTimeOffset? SupersededAt { get; set; }
    public Guid? RestoredFromVersionId { get; set; }
    public string? IdempotencyKey { get; set; }

    public static FileVersionRow From(FileVersion v) => new FileVersionRow { Id = v.Id.Value }.CopyFrom(v);

    public FileVersionRow CopyFrom(FileVersion v)
    {
        NodeId = v.NodeId.Value;
        BlobHash = v.BlobHash.Value;
        Size = v.Size;
        SourceMTime = v.SourceMTime;
        UploadedAt = v.UploadedAt;
        UploadedByType = v.UploadedBy.Type;
        UploadedById = v.UploadedBy.Id;
        UploadedByUserId = v.UploadedBy.OwnerUserId.Value;
        DeviceId = v.DeviceId?.Value;
        IsCurrent = v.IsCurrent;
        SupersededAt = v.SupersededAt;
        RestoredFromVersionId = v.RestoredFromVersionId?.Value;
        IdempotencyKey = v.IdempotencyKey;
        return this;
    }

    public FileVersion ToDomain() => new(new FileVersionId(Id), new Domain.NodeId(NodeId), new Domain.BlobHash(BlobHash), Size, SourceMTime,
        UploadedAt, new PrincipalRef(UploadedByType, UploadedById, new UserId(UploadedByUserId)),
        DeviceId is { } d ? new Domain.DeviceId(d) : null, IsCurrent, SupersededAt,
        RestoredFromVersionId is { } r ? new FileVersionId(r) : null, IdempotencyKey);
}

internal sealed class BlobRow
{
    public string Hash { get; set; } = "";
    public long Size { get; set; }
    public DateTimeOffset ReservedAt { get; set; }
    public DateTimeOffset? StoredAt { get; set; }
    public long RefCount { get; set; }
    public BlobState State { get; set; }
    public DateTimeOffset? OrphanedAt { get; set; }
    public DateTimeOffset? DeletingSince { get; set; }

    /// <summary>Reserved for the encryption of ADR-0014: always null in E2.</summary>
    public byte[]? EncryptionInfo { get; set; }
}

internal sealed class NodeVersioningOverrideRow
{
    public Guid NodeId { get; set; }
    public bool VersioningEnabled { get; set; }
    public int? MaxVersions { get; set; }
    public int? MaxAgeDays { get; set; }
    public DateTimeOffset SetAt { get; set; }
    public PrincipalType SetByType { get; set; }
    public Guid SetById { get; set; }
    public Guid SetByUserId { get; set; }
}

internal sealed class UserQuotaRow
{
    public Guid UserId { get; set; }
    public long? QuotaBytes { get; set; }
}

internal sealed class UsageCounterRow
{
    public QuotaScope ScopeType { get; set; }
    public Guid ScopeId { get; set; }
    public long UsedBytes { get; set; }
    public int? WarnedThreshold { get; set; }
    public long ReservedBytes { get; set; }
}

/// <summary>Row of <c>quota_reservations</c> (storage.md 2.1): bytes held for a backup run until it consumes or releases them.</summary>
internal sealed class QuotaReservationRow
{
    public Guid Id { get; set; }
    public ReservationHolderKind HolderKind { get; set; }
    public Guid HolderId { get; set; }
    public Guid SpaceId { get; set; }
    public Guid UserId { get; set; }
    public long ReservedBytes { get; set; }
    public long RemainingBytes { get; set; }
    public ReservationState State { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? ReleasedAt { get; set; }
    public ReservationReleaseReason? ReleaseReason { get; set; }
}

/// <summary>Row of <c>stray_objects</c>: an object of the engine without a row in <c>blobs</c>, noted the first time the garbage collector saw it (storage.md 6.9).</summary>
internal sealed class StrayObjectRow
{
    public string Hash { get; set; } = "";
    public DateTimeOffset FirstSeenAt { get; set; }
}

/// <summary>Row of <c>maintenance_runs</c> (storage.md 2.1): <c>Stats</c> is a JSON object of counters.</summary>
internal sealed class MaintenanceRunRow
{
    public Guid Id { get; set; }
    public Application.Maintenance.MaintenanceKind Kind { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public Application.Maintenance.MaintenanceStatus Status { get; set; }
    public string Stats { get; set; } = "{}";
    public string? ErrorCode { get; set; }
}
