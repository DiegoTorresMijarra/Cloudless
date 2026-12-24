using System.Globalization;
using System.Text.RegularExpressions;
using DeviceCloud.Backup.Application.Jobs;
using DeviceCloud.Backup.Application.Settings;
using DeviceCloud.Backup.Domain;
using DeviceCloud.Identity.Contracts;
using DeviceCloud.Storage.Contracts;

namespace DeviceCloud.Backup.Application.Restore;

/// <summary>Issue 0184: what there is under a path of a DeviceRoot, now or at a past instant.</summary>
public sealed partial class ListRestoreEntries(RestoreAccess access, IStorageRestoreReads reads, IStorageIngestion ingestion, IBackupSettings settings,
    TimeProvider clock)
{
    private const string Operation = "backup.restore.listing";
    private const string InvalidQuery = "invalid_query", InvalidAt = "invalid_at";

    public async Task<JobOutcome<RestoreListingView>> ExecuteAsync(CurrentPrincipal principal, RestoreListingQuery query, string? sourceAddress,
        CancellationToken ct)
    {
        var (roots, code) = await access.RootsAsync(principal, Operation, sourceAddress, ct);
        if (roots is null) return Fail(code!);

        var max = settings.Current.RestoreListingPageMax;
        var limit = query.Limit ?? max;
        if (limit < 1 || limit > max) return Fail(InvalidQuery);

        DateTimeOffset? at = null;
        if (query.At is not null)
        {
            if (!Instant().IsMatch(query.At)
                || !DateTimeOffset.TryParse(query.At, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
                || parsed > clock.GetUtcNow())
                return Fail(InvalidAt);
            at = parsed.ToUniversalTime();
        }

        if (Segments(query.Path) is not { } segments) return Fail(BackupErrorCodes.InvalidPath);

        if (!roots.Contains(query.RootNodeId)) return await HiddenAsync(principal, query.RootNodeId, sourceAddress, ct);
        if (await reads.ResolvePathAsync(principal, query.RootNodeId, segments, query.IncludeTrash, ct) is not RestoreResolveResult.Found found)
            return await HiddenAsync(principal, query.RootNodeId, sourceAddress, ct);

        var page = await reads.ListAsync(principal, found.NodeId, query.Recursive, at, query.IncludeTrash, query.Cursor, limit, ct);
        return page switch
        {
            RestoreListingPage.Listed listed =>
                JobOutcome.Ok(new RestoreListingView(found.NodeId, found.Kind, found.Path, listed.Items, listed.NextCursor)),
            RestoreListingPage.InvalidCursor => Fail(JobErrorCodes.InvalidCursor),
            _ => await HiddenAsync(principal, found.NodeId, sourceAddress, ct),
        };
    }

    /// <summary>The path split into names that Storage accepts; null if any of them is not one. No path is the DeviceRoot itself.</summary>
    private IReadOnlyList<string>? Segments(string? path)
    {
        if (string.IsNullOrEmpty(path)) return [];
        try
        {
            var current = settings.Current;
            var segments = RelativePathKey.Split(path, new PathLimits(current.PathMaxChars, current.PathMaxSegments));
            return segments.All(s => ingestion.ValidateName(s) is NameValidationResult.Ok) ? segments : null;
        }
        catch (BackupDomainException)
        {
            return null;
        }
    }

    private async Task<JobOutcome<RestoreListingView>> HiddenAsync(CurrentPrincipal principal, Guid nodeId, string? sourceAddress, CancellationToken ct) =>
        Fail(await access.NotFoundAsync(principal, Operation, nodeId, sourceAddress, ct));

    private static JobOutcome<RestoreListingView> Fail(string code) => JobOutcome.Fail<RestoreListingView>(code);

    /// <summary>RFC 3339 date-time with offset: a date alone or a local time would be read in the zone of the server.</summary>
    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}[Tt]\d{2}:\d{2}:\d{2}(\.\d+)?([Zz]|[+-]\d{2}:\d{2})$", RegexOptions.CultureInvariant)]
    private static partial Regex Instant();
}
