using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Backup;

/// <summary>
/// Probes the root of a source, scans it and decides what can be taken as deleted (agente-pc.md 4.7). Every doubt is
/// resolved against deleting.
/// </summary>
public sealed class SafeSourceScanner(
    IFileSystem files, IProcessEnvironment environment, TimeProvider time, ScanOptions? options = null)
{
    private readonly ScanEngine _engine = new(files, environment, options);

    public static string NoteKey(Guid jobId, string sourceName) => $"source_suspicious_empty:{jobId:D}:{sourceName}";

    public async Task<SourceScanResult> ScanAsync(SourceScanRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var previous = request.Previous;
        var moved = previous is not null && !IsSamePath(previous.ClientPath, request.ClientPath);
        var hasBaseline = previous is { Baseline: BaselineState.Established }
            && previous.IndexGeneration == request.IndexGeneration && !moved;

        LocalPath? root = null;
        SourceRootProbe? probe = null;
        SourceProbeState found;
        if (request.ClientPath.StartsWith(@"\\", StringComparison.Ordinal))
        {
            found = SourceProbeState.Unsupported;
        }
        else if (TryParse(request.ClientPath) is not { } parsed)
        {
            found = SourceProbeState.NotFound;
        }
        else
        {
            root = parsed;
            probe = await RootCheck.TryProbeAsync(files, parsed, ct);
            found = RootCheck.Classify(probe);
        }

        // The state as it stays when the root cannot be used: what was known is kept.
        var kept = new SourceState(
            request.JobId,
            request.SourcePosition,
            request.SourceName,
            request.ClientPath,
            request.DeviceRootNodeId,
            moved ? null : previous?.RootIdentity,
            hasBaseline ? BaselineState.Established : BaselineState.None,
            previous?.LastScanAt,
            previous?.LastScanComplete ?? false,
            previous?.LastFullVerifyAt,
            previous?.FullVerifyRequired ?? false,
            found,
            request.IndexGeneration);
        if (found != SourceProbeState.Ok)
            return NotScanned(request, kept, moved, IssueOf(found, probe));

        var changed = hasBaseline && !RootCheck.IsSameRoot(previous!.RootIdentity, probe!);

        // What was indexed for another root says nothing about this one.
        var index = moved || changed ? [] : request.Index;
        // The partial scan is only good for the very tree the watcher was on (agente-pc.md 4.11).
        var partial = request.Partial is { } p && hasBaseline && !changed && IsWatchable(probe!)
            && probe!.Identity == p.Root && probe.Device == p.Device ? p : null;
        var scan = await _engine.ScanAsync(
            new ScanRequest(
                request.JobId, request.SourceName, root!, request.Filters, request.Limits, index, probe, partial?.Scope),
            ct);

        var after = await RootCheck.TryProbeAsync(files, root!, ct);
        var then = RootCheck.Classify(after);
        if (then == SourceProbeState.Ok && !IsUnchanged(probe!, after!))
            then = SourceProbeState.Changed;
        if (then != SourceProbeState.Ok)
        {
            return NotScanned(
                request, kept with { LastProbe = then, LastScanComplete = false }, moved, IssueOf(then, after));
        }

        if (scan.IsComplete && scan.EntriesFound == 0 && hasBaseline
            && request.Index.Any(e => e.State != IndexEntryState.DeletionReported))
        {
            var state = kept with { LastProbe = SourceProbeState.SuspiciousEmpty };
            return NotScanned(request, state, moved, ClientIssueCodes.SourceSuspiciousEmpty);
        }

        var result = Scanned(request, kept, probe!, scan, moved, changed, hasBaseline, partial is not null);
        return result with
        {
            Coverage = new ScanCoverage(
                partial is not null, scan.IsComplete, IsWatchable(probe!) ? probe!.Identity : null, probe!.Device),
        };
    }

    private SourceScanResult Scanned(
        SourceScanRequest request,
        SourceState kept,
        SourceRootProbe probe,
        ScanResult scan,
        bool moved,
        bool changed,
        bool hadBaseline,
        bool partial)
    {
        var identity = probe.Identity is { } id && !string.IsNullOrEmpty(id.VolumeId) ? id : null;
        // A partial scan has not seen the tree: it never sets the baseline.
        var establishes = !partial && scan.IsComplete && identity is not null;
        var state = kept with
        {
            LastProbe = changed ? SourceProbeState.Changed : SourceProbeState.Ok,
            LastScanAt = time.GetUtcNow(),
            LastScanComplete = scan.IsComplete,
        };
        if (establishes)
            state = state with { Baseline = BaselineState.Established, RootIdentity = identity };
        else if (changed || !hadBaseline)
            state = state with { Baseline = BaselineState.None, RootIdentity = null };

        var forgotten = new HashSet<string>(scan.ForgottenPaths, StringComparer.Ordinal);
        if (moved || changed)
            forgotten.UnionWith(request.Index.Select(e => e.RelativePath));

        var seen = new HashSet<string>(scan.SeenPaths, StringComparer.Ordinal);
        var seenKeys = scan.SeenPaths.Select(ServerName.KeyOf).ToHashSet(StringComparer.Ordinal);
        var shadowed = Shadowed(request.Index, scan.SeenPaths);
        var deletions = new List<IndexEntry>();
        var mayDelete = request.DeleteMode == DeleteMode.Propagate && hadBaseline && !changed && scan.IsComplete;
        foreach (var entry in moved || changed ? [] : request.Index)
        {
            var path = entry.RelativePath;
            if (seen.Contains(path) || forgotten.Contains(path))
                continue;

            // What is now seen under a name the server takes for this one: deleting this one would delete that Node.
            if (seenKeys.Contains(ServerName.KeyOf(path)))
                forgotten.Add(path);
            else if (!hadBaseline && establishes)
                forgotten.Add(path);
            else if (mayDelete && entry.State == IndexEntryState.Confirmed)
                deletions.Add(entry);
        }

        IReadOnlyList<ScanIssue> issues =
        [
            .. changed ? [new ScanIssue(ClientIssueCodes.SourceChanged, "")] : Array.Empty<ScanIssue>(),
            .. scan.Issues,
            .. shadowed.Order(StringComparer.Ordinal).Select(p => new ScanIssue(ManifestEntryErrorCodes.NameConflict, p)),
        ];
        return new SourceScanResult(
            state,
            [.. scan.Candidates.Where(c => !shadowed.Contains(c.RelativePath))],
            [.. scan.SeenPaths.Where(p => !shadowed.Contains(p))],
            [.. forgotten.Order(StringComparer.Ordinal)],
            deletions,
            issues,
            null);
    }

    /// <summary>
    /// The paths that are not copied because another one holds their name on the server. The one that keeps it is the
    /// confirmed one, else one that was not refused for its name, else the first in ordinal order.
    /// </summary>
    private static HashSet<string> Shadowed(IReadOnlyList<IndexEntry> index, IReadOnlyList<string> seen)
    {
        var shadowed = new HashSet<string>(StringComparer.Ordinal);
        var groups = seen.GroupBy(ServerName.KeyOf, StringComparer.Ordinal).Where(g => g.Skip(1).Any()).ToList();
        if (groups.Count == 0)
            return shadowed;

        var known = index.ToDictionary(e => e.RelativePath, StringComparer.Ordinal);
        foreach (var group in groups)
        {
            var winner = group
                .OrderBy(p => !known.TryGetValue(p, out var e) ? 2
                    : e.State == IndexEntryState.Confirmed ? 0
                    : e.LastResult != ManifestEntryErrorCodes.NameConflict ? 1 : 2)
                .ThenBy(p => p, StringComparer.Ordinal)
                .First();
            shadowed.UnionWith(group.Where(p => p != winner));
        }

        return shadowed;
    }

    /// <summary>A source of which nothing is used: no files, no deletions, nothing forgotten unless it moved.</summary>
    private SourceScanResult NotScanned(SourceScanRequest request, SourceState state, bool moved, string code) =>
        new(
            state,
            [],
            [],
            moved ? [.. request.Index.Select(e => e.RelativePath).Order(StringComparer.Ordinal)] : [],
            [],
            [new ScanIssue(code, "")],
            code == ClientIssueCodes.SourceSuspiciousEmpty ? SuspiciousEmptyNote(request) : null)
        {
            // Nothing was seen: it vouches for nothing.
            Coverage = new ScanCoverage(false, false, null, null),
        };

    private static string IssueOf(SourceProbeState state, SourceRootProbe? probe) => state switch
    {
        SourceProbeState.NotFound => ClientIssueCodes.SourceNotFound,
        SourceProbeState.Unsupported => ClientIssueCodes.SourceUnsupported,
        SourceProbeState.Changed => ClientIssueCodes.SourceChanged,
        SourceProbeState.SuspiciousEmpty => ClientIssueCodes.SourceSuspiciousEmpty,
        _ => probe is null ? ClientIssueCodes.Unreadable : ClientIssueCodes.SymlinkSkipped,
    };

    private static bool IsUnchanged(SourceRootProbe before, SourceRootProbe after) =>
        before.Type == after.Type
        && string.Equals(before.Volume?.VolumeId, after.Volume?.VolumeId, StringComparison.Ordinal)
        && (before.Volume?.FileIdentityStable != true || before.Identity?.FileId == after.Identity?.FileId);

    /// <summary>Network and user space file systems change without the system knowing.</summary>
    private static bool IsWatchable(SourceRootProbe probe) =>
        probe is { Type: FsEntryType.Directory, Volume: { IsNetwork: false } volume }
        && (volume.FileSystemType == "fuseblk" || !volume.FileSystemType.StartsWith("fuse", StringComparison.OrdinalIgnoreCase))
        && volume.FileSystemType is not ("9p" or "virtiofs" or "drvfs" or "vboxsf");

    private static LocalPath? TryParse(string path)
    {
        try
        {
            return new LocalPath(path);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private bool IsSamePath(string stored, string current) =>
        files.Rules.NameComparer.Equals(TryParse(stored)?.Value ?? stored, TryParse(current)?.Value ?? current);

    private StatusNote SuspiciousEmptyNote(SourceScanRequest request)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(
            buffer, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            json.WriteStartObject();
            json.WriteString("code", ClientIssueCodes.SourceSuspiciousEmpty);
            json.WriteString("jobId", request.JobId);
            json.WriteString("source", request.SourceName);
            json.WriteString(
                "message",
                $"La carpeta de origen «{request.SourceName}» está vacía y antes tenía archivos, así que no se ha "
                + "borrado nada. Si la vaciaste a propósito, envía los archivos a la papelera desde la PWA.");
            json.WriteEndObject();
        }

        return new StatusNote(
            NoteKey(request.JobId, request.SourceName),
            StatusSeverity.Warning,
            Encoding.UTF8.GetString(buffer.ToArray()),
            time.GetUtcNow());
    }
}
