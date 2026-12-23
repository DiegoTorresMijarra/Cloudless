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
        var scan = await _engine.ScanAsync(
            new ScanRequest(request.JobId, request.SourceName, root!, request.Filters, request.Limits, index, probe),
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

        return Scanned(request, kept, probe!, scan, moved, changed, hasBaseline);
    }

    private SourceScanResult Scanned(
        SourceScanRequest request,
        SourceState kept,
        SourceRootProbe probe,
        ScanResult scan,
        bool moved,
        bool changed,
        bool hadBaseline)
    {
        var identity = probe.Identity is { } id && !string.IsNullOrEmpty(id.VolumeId) ? id : null;
        var establishes = scan.IsComplete && identity is not null;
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
        var seenByName = new HashSet<string>(scan.SeenPaths, files.Rules.NameComparer);
        var deletions = new List<IndexEntry>();
        var mayDelete = request.DeleteMode == DeleteMode.Propagate && hadBaseline && !changed && scan.IsComplete;
        foreach (var entry in moved || changed ? [] : request.Index)
        {
            var path = entry.RelativePath;
            if (seen.Contains(path) || forgotten.Contains(path))
                continue;

            // The same file under another case, where the case does not tell files apart.
            if (seenByName.Contains(path))
                forgotten.Add(path);
            else if (!hadBaseline && establishes)
                forgotten.Add(path);
            else if (mayDelete && entry.State == IndexEntryState.Confirmed)
                deletions.Add(entry);
        }

        IReadOnlyList<ScanIssue> issues = changed
            ? [new ScanIssue(ClientIssueCodes.SourceChanged, ""), .. scan.Issues]
            : scan.Issues;
        return new SourceScanResult(
            state,
            scan.Candidates,
            scan.SeenPaths,
            [.. forgotten.Order(StringComparer.Ordinal)],
            deletions,
            issues,
            null);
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
            code == ClientIssueCodes.SourceSuspiciousEmpty ? SuspiciousEmptyNote(request) : null);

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
