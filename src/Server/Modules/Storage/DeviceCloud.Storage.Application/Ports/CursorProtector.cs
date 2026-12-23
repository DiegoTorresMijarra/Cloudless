namespace DeviceCloud.Storage.Application.Ports;

/// <summary>The route a pagination cursor belongs to: a cursor of one route is not valid on another (storage.md §12.2).</summary>
public enum CursorPurpose
{
    Children,
    Search,
    Trash,
    Restore,
}

/// <summary>
/// Opaque pagination cursors (issue 0139): encrypted and authenticated, bound to the route, the user and the query, and with an expiry. The
/// position can hold the name of a Node the caller cannot read, so it never travels in clear.
/// </summary>
public interface ICursorProtector
{
    /// <param name="query">What identifies the query: the Node or Space listed (and, for a search, its term).</param>
    string Protect(CursorPurpose purpose, Guid userId, string query, string position, TimeSpan lifetime);

    /// <summary>Null if the cursor was tampered with, belongs to another route, user or query, or has expired.</summary>
    string? Unprotect(CursorPurpose purpose, Guid userId, string query, string cursor);
}
