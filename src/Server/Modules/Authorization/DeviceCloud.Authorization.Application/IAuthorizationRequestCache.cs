namespace DeviceCloud.Authorization.Application;

/// <summary>
/// Memory of one request (authorization.md 5.5): decisions and the facts read for them live only as long as the scope that owns it. It is never
/// shared between requests (Q56: no global cache), so a revocation applies on the next request.
/// </summary>
public interface IAuthorizationRequestCache
{
    /// <summary>The value of <paramref name="key"/> under <paramref name="kind"/>; <paramref name="factory"/> runs once per key. A failed factory is not kept.</summary>
    Task<T> GetOrAddAsync<T>(string kind, object key, Func<Task<T>> factory);

    /// <summary>Forgets everything: for a use case that changes ACLs, groups or assignments and then authorizes again in the same request.</summary>
    void Clear();
}

public sealed class AuthorizationRequestCache : IAuthorizationRequestCache
{
    private readonly object gate = new();
    private readonly Dictionary<(string Kind, object Key), Task> entries = [];

    public async Task<T> GetOrAddAsync<T>(string kind, object key, Func<Task<T>> factory)
    {
        Task<T> task;
        lock (gate)
        {
            if (entries.TryGetValue((kind, key), out var existing))
                task = (Task<T>)existing;
            else
                entries[(kind, key)] = task = factory();
        }

        try
        {
            return await task;
        }
        catch
        {
            lock (gate)
            {
                if (entries.TryGetValue((kind, key), out var current) && ReferenceEquals(current, task))
                    entries.Remove((kind, key));
            }

            throw;
        }
    }

    public void Clear()
    {
        lock (gate) entries.Clear();
    }
}
