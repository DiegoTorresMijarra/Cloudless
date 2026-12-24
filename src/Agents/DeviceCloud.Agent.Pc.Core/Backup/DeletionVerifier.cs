using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;

namespace DeviceCloud.Agent.Pc.Core.Backup;

/// <summary>
/// Checks, just before a batch of deletions is sent, that each file is still not there (agente-pc.md 4.7). What cannot
/// be established is not gone.
/// </summary>
public sealed class DeletionVerifier(IFileSystem files)
{
    /// <summary>Returns the candidates that are gone. The others stay confirmed.</summary>
    public async Task<IReadOnlyList<IndexEntry>> VerifyAsync(
        LocalPath root, SourceState state, IReadOnlyList<IndexEntry> candidates, CancellationToken ct)
    {
        if (state is not { Baseline: BaselineState.Established, RootIdentity: { } identity } || candidates.Count == 0)
            return [];

        var listings = new Dictionary<LocalPath, Dictionary<string, List<FsEntry>>?>();
        if (await ListAsync(root, listings, ct) is not { Count: > 0 })
            return [];

        var gone = new List<IndexEntry>();
        foreach (var candidate in candidates)
        {
            ct.ThrowIfCancellationRequested();
            if (await IsGoneAsync(root, candidate.RelativePath, listings, ct))
                gone.Add(candidate);
        }

        // After the checks, so that a volume that leaves while they run takes them all back.
        var probe = await RootCheck.TryProbeAsync(files, root, ct);
        return RootCheck.Classify(probe) == SourceProbeState.Ok
            && probe!.Type == FsEntryType.Directory
            && RootCheck.IsSameRoot(identity, probe)
                ? gone
                : [];
    }

    private async Task<bool> IsGoneAsync(
        LocalPath root,
        string relative,
        Dictionary<LocalPath, Dictionary<string, List<FsEntry>>?> listings,
        CancellationToken ct)
    {
        var segments = relative.Split('/');
        try
        {
            var path = segments.Aggregate(root, (folder, name) => folder.Append(name));
            if (await files.StatAsync(path, ct) is not null)
                return false;
        }
        catch (Exception e) when (e is ArgumentException || RootCheck.IsIoFailure(e, ct))
        {
            return false;
        }

        // lstat alone does not tell "not there" from "cannot be reached": an ancestor has to be read and lack the name,
        // as the server compares names: a file under another case or form is the same Node, so it is not gone.
        IReadOnlyList<LocalPath> folders = [root];
        for (var i = 0; i < segments.Length; i++)
        {
            var key = ServerName.KeyOf(segments[i]);
            var matches = new List<FsEntry>();
            foreach (var folder in folders)
            {
                if (await ListAsync(folder, listings, ct) is not { } entries)
                    return false;
                if (entries.TryGetValue(key, out var found))
                    matches.AddRange(found);
            }

            if (matches.Count == 0)
                return true;
            if (i == segments.Length - 1)
                return false;
            folders = [.. matches.Where(e => e.Type == FsEntryType.Directory).Select(e => e.Path)];
            if (folders.Count == 0)
                return false;
        }

        return false;
    }

    /// <summary>The entries of a folder by server key, or null if it cannot be read whole.</summary>
    private async Task<Dictionary<string, List<FsEntry>>?> ListAsync(
        LocalPath folder, Dictionary<LocalPath, Dictionary<string, List<FsEntry>>?> listings, CancellationToken ct)
    {
        if (listings.TryGetValue(folder, out var known))
            return known;

        Dictionary<string, List<FsEntry>>? entries = new(StringComparer.Ordinal);
        try
        {
            await foreach (var entry in files.EnumerateAsync(folder, ct))
            {
                var key = ServerName.KeyOf(entry.Name);
                if (!entries.TryGetValue(key, out var same))
                    entries[key] = same = [];
                same.Add(entry);
            }
        }
        catch (Exception e) when (RootCheck.IsIoFailure(e, ct))
        {
            entries = null;
        }

        listings[folder] = entries;
        return entries;
    }
}
