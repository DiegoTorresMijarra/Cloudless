using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Backup.Application.Restore;

/// <summary>An active DeviceRoot of the Device, with the Space it lives in.</summary>
public sealed record RestoreRootView(Guid NodeId, string Name, Guid SpaceId, string SpaceName, string SpaceKind);

/// <summary>What the agent asks to list. <paramref name="Path"/> is relative to the DeviceRoot; empty or null is the DeviceRoot itself.</summary>
public sealed record RestoreListingQuery(Guid RootNodeId, string? Path, bool Recursive, string? At, bool IncludeTrash, string? Cursor, int? Limit);

public sealed record RestoreListingView(Guid BaseNodeId, StorageNodeKind BaseKind, string BasePath, IReadOnlyList<RestoreEntry> Items,
    string? NextCursor);

public sealed record RestoreFileVersionsView(Guid NodeId, string Path, bool Trashed, IReadOnlyList<RestoreVersion> Versions);
