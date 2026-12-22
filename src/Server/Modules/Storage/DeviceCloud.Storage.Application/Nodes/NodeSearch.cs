using DeviceCloud.Identity.Contracts;

namespace DeviceCloud.Storage.Application.Nodes;

public sealed record SearchCurrentView(long Size, DateTimeOffset UploadedAt);

/// <summary>A result: <c>Path</c> goes from the searched Node (included) to the parent of the result; <c>ParentId</c> is null if the parent cannot be read.</summary>
public sealed record SearchResultView(Guid Id, string Kind, string Name, Guid? ParentId, IReadOnlyList<PathItem> Path, SearchCurrentView? Current);

public sealed record SearchPage(IReadOnlyList<SearchResultView> Items, string? NextCursor);

/// <summary>What a client needs to know before searching or downloading (storage.md 12.3).</summary>
public sealed record StorageLimits(int SearchMinChars, int ZipMaxFiles, long ZipMaxBytes);

/// <summary>Issue 0140: search by name under a Node.</summary>
public sealed class SearchNodes
{
    public Task<SearchPage> SearchAsync(CurrentPrincipal principal, Guid nodeId, string? q, int? limit, string? cursor, string? sourceAddress, CancellationToken ct) =>
        Task.FromResult(new SearchPage([], null));
}

public sealed class GetStorageLimits
{
    public StorageLimits Get() => new(0, 0, 0);
}
