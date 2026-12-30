namespace DeviceCloud.Mcp.Tools;

/// <summary>Answers of the navigation tools (mcp.md 4.1). Every name and path that a user wrote is marked.</summary>
public sealed record RootsResult(IReadOnlyList<RootItem> Items);

public sealed record RootItem(
    Guid Id, string Kind, [property: UntrustedText] string Name, [property: UntrustedText] string SpaceName, [property: UntrustedText] string Path);

public sealed record ChildrenResult(IReadOnlyList<ChildItem> Items, string? NextCursor);

public sealed record ChildItem(Guid Id, string Kind, [property: UntrustedText] string Name, Guid? DeviceId, DateTimeOffset UpdatedAt, CurrentVersionItem? Current);

public sealed record CurrentVersionItem(Guid VersionId, long Size, DateTimeOffset SourceMTime, DateTimeOffset UploadedAt);

public sealed record NodeResult(
    Guid Id, Guid SpaceId, Guid? ParentId, string Kind, [property: UntrustedText] string Name, Guid? DeviceId, string State,
    [property: UntrustedText] string Path, CurrentVersionItem? Current, VersioningItem Versioning, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record VersioningItem(bool Enabled, int? MaxVersions, int? MaxAgeDays);

public sealed record SearchFilesResult(IReadOnlyList<SearchItem> Items, string? NextCursor);

/// <summary><c>Path</c> goes from the searched Node to the folder of the result.</summary>
public sealed record SearchItem(
    Guid Id, string Kind, [property: UntrustedText] string Name, Guid? ParentId, [property: UntrustedText] string Path, long? Size, DateTimeOffset? UploadedAt);

public sealed record VersionsResult(IReadOnlyList<VersionItem> Items);

public sealed record VersionItem(
    Guid Id, long Size, DateTimeOffset SourceMTime, DateTimeOffset UploadedAt, Guid? DeviceId, bool IsCurrent, Guid? RestoredFromVersionId);

/// <summary>Only the numbers of the user: no Space is listed (issue 0275).</summary>
public sealed record StorageUsageResult(long UsedBytes, long ReservedBytes, long? QuotaBytes);
