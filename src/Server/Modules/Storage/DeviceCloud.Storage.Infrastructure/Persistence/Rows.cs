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
