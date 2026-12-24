namespace DeviceCloud.Contracts.Backup.V1;

/// <summary>An active DeviceRoot of the calling Device (protocolo-backup.md 8.3).</summary>
public sealed record DeviceRootDto(Guid NodeId, string Name, Guid SpaceId, string SpaceName, string SpaceKind);

/// <summary>The answer of <c>GET /api/backup/device/restore/roots</c>.</summary>
public sealed record RestoreRootsResponse(IReadOnlyList<DeviceRootDto> Roots);

/// <summary>The body of <c>POST /api/backup/device/restore/listing</c>. <paramref name="At"/> is a string so that a bad value is <c>invalid_at</c>.</summary>
public sealed record RestoreListingRequest(Guid RootNodeId, string? Path = null, bool Recursive = false, string? At = null, bool IncludeTrash = false,
    string? Cursor = null, int? Limit = null);

/// <summary>The Node a listing starts from; <paramref name="Path"/> is relative to the DeviceRoot.</summary>
public sealed record RestoreBaseDto(Guid NodeId, string Kind, string Path);

/// <summary>One item of a listing; <paramref name="RelativePath"/> is relative to the listed Node.</summary>
public sealed record RestoreEntryDto(Guid NodeId, string RelativePath, string Kind, long? Size, string? Sha256, DateTimeOffset? SourceMTime,
    Guid? VersionId, int? VersionCount, bool Trashed, DateTimeOffset? TrashedAt);

public sealed record RestoreListingResponse(RestoreBaseDto Base, IReadOnlyList<RestoreEntryDto> Items, string? NextCursor);

public sealed record RestoreVersionDto(Guid VersionId, long Size, string Sha256, DateTimeOffset SourceMTime, DateTimeOffset UploadedAt, bool IsCurrent,
    Guid? DeviceId);

/// <summary>The answer of <c>GET /api/backup/device/restore/files/{nodeId}/versions</c>, newest Version first.</summary>
public sealed record RestoreVersionsResponse(Guid NodeId, string Path, bool Trashed, IReadOnlyList<RestoreVersionDto> Versions);
