using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Core.Backup;

/// <summary>
/// The state, configuration, log and binary folders of the agent, which are never backed up (agente-pc.md 4.2). They are
/// recognised by their path and, where the platform gives one, by their identity, so another way in does not get there.
/// </summary>
internal sealed class AgentFolders
{
    private readonly string[] _paths;
    private readonly HashSet<RootIdentity> _identities;
    private readonly PathRules _rules;

    private AgentFolders(string[] paths, HashSet<RootIdentity> identities, PathRules rules)
    {
        _paths = paths;
        _identities = identities;
        _rules = rules;
    }

    public static async Task<AgentFolders> LocateAsync(IFileSystem files, AgentPaths paths, CancellationToken ct)
    {
        LocalPath[] folders = [paths.State, paths.Config, paths.Logs, paths.Binaries];
        var identities = new HashSet<RootIdentity>();
        foreach (var folder in folders)
        {
            if (await IdentityAsync(files, folder, ct) is { } identity)
                identities.Add(identity);
        }

        return new AgentFolders(folders.Select(f => f.Value).ToArray(), identities, files.Rules);
    }

    /// <summary>Whether the path is one of the folders or is inside one.</summary>
    public bool Contains(LocalPath path)
    {
        var comparison = _rules.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return _paths.Any(folder => path.Value.StartsWith(folder, comparison)
            && (path.Value.Length == folder.Length || path.Value[folder.Length] == _rules.Separator));
    }

    public bool Is(RootIdentity identity) => _identities.Contains(identity);

    /// <summary>Whether a source is one of the folders or is inside one, however it is reached.</summary>
    public async Task<bool> ContainsRootAsync(IFileSystem files, LocalPath root, CancellationToken ct)
    {
        for (LocalPath? folder = root; folder is not null; folder = folder.Parent)
        {
            if (Contains(folder) || (await IdentityAsync(files, folder, ct) is { } identity && Is(identity)))
                return true;
        }

        return false;
    }

    private static async Task<RootIdentity?> IdentityAsync(IFileSystem files, LocalPath folder, CancellationToken ct)
    {
        try
        {
            var probe = await files.ProbeSourceRootAsync(folder, ct);
            return probe.Type == FsEntryType.Directory ? probe.Identity : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A folder that cannot be looked at cannot be walked into either.
            return null;
        }
    }
}
