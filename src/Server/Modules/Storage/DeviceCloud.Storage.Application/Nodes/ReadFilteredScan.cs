using DeviceCloud.Storage.Application.Ports;

namespace DeviceCloud.Storage.Application.Nodes;

/// <summary>The bounded read of a listing whose items are filtered by what the caller can read (storage.md 12.2 and 12.3).</summary>
internal static class ReadFilteredScan
{
    private const int MinBlock = 100; // a small page must not turn a run of hidden candidates into one query per candidate

    /// <summary>
    /// Reads blocks of candidates and keeps the readable ones until the page is full or <paramref name="maxScan"/> candidates have been
    /// examined. The position of the next page is the last candidate examined, so the page can be short, or empty, and still have a cursor.
    /// </summary>
    /// <param name="read">Reads up to <c>take</c> candidates after a position.</param>
    public static async Task<Page<T>> ScanAsync<T>(
        Func<int, string?, CancellationToken, Task<Page<T>>> read,
        Func<T, string> positionOf,
        Func<T, Guid> idOf,
        Func<IReadOnlyCollection<Guid>, CancellationToken, Task<HashSet<Guid>>> readableAsync,
        int size, int maxScan, string? position, CancellationToken ct)
    {
        var visible = new List<T>(size);
        var examined = 0;
        while (true)
        {
            var block = await read(Math.Min(Math.Max(size, MinBlock), maxScan - examined), position, ct);
            if (block.Items.Count == 0)
                return new Page<T>(visible, null);
            var readable = await readableAsync(block.Items.Select(idOf).ToList(), ct);
            for (var i = 0; i < block.Items.Count; i++)
            {
                var item = block.Items[i];
                examined++;
                position = positionOf(item);
                if (readable.Contains(idOf(item)))
                    visible.Add(item);
                if (visible.Count == size || examined == maxScan)
                    return new Page<T>(visible, i < block.Items.Count - 1 || block.NextCursor is not null ? position : null);
            }
            if (block.NextCursor is null)
                return new Page<T>(visible, null);
        }
    }
}
