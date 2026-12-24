using System.Text;
using DeviceCloud.Agent.Pc.Core.Platform;
using DeviceCloud.Agent.Pc.Core.State;
using DeviceCloud.Client;
using DeviceCloud.Contracts.Backup.V1;

namespace DeviceCloud.Agent.Pc.Core.Restore;

/// <param name="Trashed">Null when it is not known, as in a plan read back from the state.</param>
internal sealed record PlannedItem(RestoreItem Item, bool? Trashed)
{
    public bool IsFolder => Item.VersionId == Guid.Empty;
}

internal sealed record RestorePlan(RestoreRejection? Rejection, IReadOnlyList<PlannedItem> Items);

/// <summary>Asks the server what to restore and decides where each item goes.</summary>
internal sealed class RestorePlanner(IRestoreClient client, IFileSystem fileSystem, IReadOnlyList<RestoreSource> sources)
{
    private static readonly HashSet<string> CaseInsensitiveTypes = new(
        ["vfat", "exfat", "msdos", "ntfs", "ntfs3", "fuseblk", "cifs", "smb3"], StringComparer.OrdinalIgnoreCase);

    private readonly PathRules _rules = fileSystem.Rules;

    public async Task<RestorePlan> PlanAsync(RestoreRequest request, CancellationToken ct)
    {
        var path = request.Path.Trim('/');
        var entries = new List<RestoreEntryDto>();
        var listing = new RestoreListingRequest(
            request.RootNodeId, path.Length == 0 ? null : path, true, request.At, request.IncludeTrash, null, null);
        await foreach (var entry in client.ListAsync(listing, ct).ConfigureAwait(false))
            entries.Add(entry);

        if (request.VersionId is { } versionId)
        {
            var file = entries.FirstOrDefault(e => e.RelativePath.Length == 0 && e.Kind == "file");
            if (file is null)
                return new RestorePlan(new RestoreRejection(RestoreReasons.NotAFile, null), []);

            var versions = await client.ListVersionsAsync(file.NodeId, request.IncludeTrash, ct).ConfigureAwait(false);
            if (versions.FirstOrDefault(v => v.VersionId == versionId) is not { } version)
                return new RestorePlan(new RestoreRejection(RestoreReasons.VersionNotFound, null), []);

            entries =
            [
                file with
                {
                    VersionId = version.VersionId,
                    Sha256 = version.Sha256,
                    Size = version.Size,
                    SourceMTime = version.SourceMTime,
                },
            ];
        }

        // The listed folder itself is the destination, not something to create in it.
        // A file without a Version has nothing to download.
        entries.RemoveAll(e => e.Kind == "file" ? e.VersionId is null : e.RelativePath.Length == 0);

        var serverPaths = entries.Select(e => ServerPath(path, e.RelativePath)).ToList();
        var locals = await PlaceAsync(request, entries, serverPaths, path, ct).ConfigureAwait(false);

        var items = entries.Select((e, i) =>
        {
            var folder = e.Kind != "file";
            return new PlannedItem(
                new RestoreItem(
                    request.CommandId, i, serverPaths[i], e.NodeId,
                    folder ? Guid.Empty : e.VersionId!.Value,
                    folder ? "" : e.Sha256 ?? "",
                    folder ? 0 : e.Size ?? 0,
                    e.SourceMTime ?? DateTimeOffset.MinValue,
                    locals[i]?.Value ?? "",
                    RestoreItemState.Pending,
                    null),
                e.Trashed);
        });

        return new RestorePlan(null, [.. items]);
    }

    private static string ServerPath(string requested, string relative) =>
        requested.Length == 0 ? relative : relative.Length == 0 ? requested : requested + "/" + relative;

    /// <summary>The local path of each entry, or null where there is no place for it.</summary>
    private async Task<LocalPath?[]> PlaceAsync(
        RestoreRequest request, List<RestoreEntryDto> entries, List<string> serverPaths, string requested, CancellationToken ct)
    {
        var inPlace = request.Target is RestoreTarget.InPlace;
        var fileSources = new Dictionary<string, bool>(StringComparer.Ordinal);
        var folders = new Dictionary<string, LocalPath?>(StringComparer.Ordinal);
        var taken = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var insensitive = new Dictionary<string, bool>(StringComparer.Ordinal);
        var result = new LocalPath?[entries.Count];

        // Live entries first: they keep their names and the trashed ones get a number.
        foreach (var i in Enumerable.Range(0, entries.Count).OrderBy(i => entries[i].Trashed))
        {
            var isFolder = entries[i].Kind != "file";
            LocalPath root;
            string[] segments;
            var prefix = "";
            if (inPlace)
            {
                var all = serverPaths[i].Split('/');
                if (sources.FirstOrDefault(s => s.Name == all[0]) is not { } source)
                    continue;

                if (!fileSources.TryGetValue(source.Name, out var isFile))
                    fileSources[source.Name] = isFile = await IsFileSourceAsync(source, entries, serverPaths, ct).ConfigureAwait(false);

                segments = all[1..];
                if (isFile)
                {
                    if (source.ClientPath.Parent is not { } parent
                        || (segments.Length != 0 && (isFolder || segments is not [var only] || only != source.ClientPath.Name)))
                        continue;
                    root = parent;
                }
                else
                {
                    root = source.ClientPath;
                }

                prefix = source.Name + "/";
            }
            else
            {
                root = ((RestoreTarget.Folder)request.Target).Path;
                segments = entries[i].RelativePath.Length == 0
                    ? [requested[(requested.LastIndexOf('/') + 1)..]]
                    : entries[i].RelativePath.Split('/');
            }

            if (!insensitive.TryGetValue(root.Value, out var fold))
                insensitive[root.Value] = fold = await IsCaseInsensitiveAsync(root, ct).ConfigureAwait(false);

            LocalPath parentPath = root;
            for (var s = 0; s < segments.Length; s++)
            {
                var folderKey = prefix + string.Join('/', segments, 0, s + 1);
                var isLast = s == segments.Length - 1;
                if ((!isLast || isFolder) && folders.TryGetValue(folderKey, out var known) && known is not null)
                {
                    parentPath = known;
                    continue;
                }

                if (!taken.TryGetValue(parentPath.Value, out var names))
                    taken[parentPath.Value] = names = new HashSet<string>(StringComparer.Ordinal);

                var name = RestoreNames.Sanitize(segments[s], _rules);
                var candidate = name;
                for (var n = 1; !names.Add(Key(candidate, fold)); n++)
                    candidate = RestoreNames.WithSuffix(name, n, _rules);

                parentPath = parentPath.Append(candidate);
                if (!isLast || isFolder)
                    folders[folderKey] = parentPath;
            }

            result[i] = parentPath;
        }

        return result;
    }

    private static string Key(string name, bool insensitive) =>
        insensitive ? name.Normalize(NormalizationForm.FormC).ToUpperInvariant() : name;

    /// <summary>Whether two names that differ in case or in composition would be the same file.</summary>
    private async Task<bool> IsCaseInsensitiveAsync(LocalPath root, CancellationToken ct)
    {
        if (!_rules.CaseSensitive)
            return true;

        try
        {
            for (var path = root; path is not null; path = path.Parent)
            {
                if (await fileSystem.StatAsync(path, ct).ConfigureAwait(false) is null)
                    continue;

                var volume = await fileSystem.GetVolumeInfoAsync(path, ct).ConfigureAwait(false);
                return CaseInsensitiveTypes.Contains(volume.FileSystemType);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Unknown volume: nothing is ever overwritten without being moved away first.
        }

        return false;
    }

    private async Task<bool> IsFileSourceAsync(
        RestoreSource source, List<RestoreEntryDto> entries, List<string> serverPaths, CancellationToken ct)
    {
        FsEntry? entry = null;
        try
        {
            entry = await fileSystem.StatAsync(source.ClientPath, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Opening it will say what is wrong.
        }

        if (entry is not null)
            return entry.Type == FsEntryType.File;

        // Not there any more: a file source is the one that only holds a file with its own name.
        var only = source.Name + "/" + source.ClientPath.Name;
        var under = Enumerable.Range(0, entries.Count)
            .Where(i => serverPaths[i].StartsWith(source.Name + "/", StringComparison.Ordinal))
            .ToList();
        return under.Count > 0 && under.All(i => entries[i].Kind == "file" && serverPaths[i] == only);
    }
}
