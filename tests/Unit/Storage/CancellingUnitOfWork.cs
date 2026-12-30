using DeviceCloud.Storage.Application.Ports;

namespace DeviceCloud.Unit.Tests.Storage;

/// <summary>Cancels the token of the caller at a chosen instant: right after the commit, or before anything is committed.</summary>
internal sealed class CancellingUnitOfWork(IStorageUnitOfWork inner, bool beforeCommit = false) : IStorageUnitOfWork
{
    private readonly CancellationTokenSource _source = new();
    private int _depth;
    private int _commits;

    public CancellationToken Token => _source.Token;

    public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        if (beforeCommit)
            await _source.CancelAsync();
        ct.ThrowIfCancellationRequested();
        _depth++;
        T result;
        try
        {
            result = await inner.ExecuteAsync(work, ct);
        }
        finally
        {
            _depth--;
        }
        if (_depth == 0 && ++_commits == 1)
            await _source.CancelAsync();
        return result;
    }

    public Task<T> WithSavepointAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct) => inner.WithSavepointAsync(work, ct);
}
