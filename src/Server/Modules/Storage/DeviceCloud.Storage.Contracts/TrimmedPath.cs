namespace DeviceCloud.Storage.Contracts;

/// <summary>
/// The one way to write the path of a Node for whoever looks at it (storage.md 12.2): root first, a leading <c>/</c> and one <c>…</c> for each run of
/// folders they cannot read.
/// </summary>
public static class TrimmedPath
{
    public const string Hidden = "…";

    /// <param name="names">Root first, ready to show; <c>null</c> or <see cref="Hidden"/> for a folder the reader cannot see.</param>
    public static string Of(IEnumerable<string?> names)
    {
        var parts = new List<string>();
        foreach (var name in names)
        {
            var part = name ?? Hidden;
            if (part != Hidden || parts is [] || parts[^1] != Hidden)
                parts.Add(part);
        }

        return "/" + string.Join('/', parts);
    }

    /// <summary>The path of <paramref name="nodeId"/>, asking <paramref name="canRead"/> for each folder down to it.</summary>
    public static async Task<string> OfNodeAsync(IStorageQueries storage, Guid nodeId, Func<Guid, CancellationToken, Task<bool>> canRead,
        Func<string, string> show, CancellationToken ct)
    {
        var chain = (await storage.GetAncestorIdsAsync(nodeId, ct)).Reverse().ToList();
        if (chain.Count == 0)
            chain.Add(nodeId);
        var names = await storage.GetNodeNamesAsync(chain, ct);
        var parts = new List<string?>();
        foreach (var id in chain)
            parts.Add(await canRead(id, ct) && names.TryGetValue(id, out var name) ? show(name) : null);
        return Of(parts);
    }
}
