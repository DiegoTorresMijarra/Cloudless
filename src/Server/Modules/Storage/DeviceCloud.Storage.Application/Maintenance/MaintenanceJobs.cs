using DeviceCloud.Storage.Application.Ports;

namespace DeviceCloud.Storage.Application.Maintenance;

/// <summary>What a job reports. <see cref="ErrorCode"/> set means the pass did not complete (<c>partial_failure</c>): the run is stored as failed with these <see cref="Stats"/>.</summary>
public sealed record MaintenanceJobResult(IReadOnlyDictionary<string, long> Stats, string? ErrorCode = null, IReadOnlyList<Exception>? Errors = null);

/// <summary>One kind of maintenance behind the scheduler and <c>RunMaintenanceNow</c>: a thin adapter over the use case.</summary>
public interface IMaintenanceJob
{
    MaintenanceKind Kind { get; }
    Task<MaintenanceJobResult> RunAsync(CancellationToken ct);
}

/// <summary>A run that was started and whose lock is held. Whoever has it must give it to <see cref="MaintenanceJobs.ExecuteAsync"/>, which releases the lock.</summary>
public sealed record MaintenanceTicket(MaintenanceKind Kind, Guid RunId, IAsyncDisposable Lock);

public sealed record MaintenanceOutcome(MaintenanceRun Run, IReadOnlyList<Exception> Errors);

/// <summary>
/// Frame of every maintenance pass (storage.md 6.13): one pass of a kind at a time (<see cref="IMaintenanceLock"/>), a <see cref="MaintenanceRun"/>
/// row with its stats and a stable error code, and the lock released whatever happens.
/// </summary>
public sealed class MaintenanceJobs(IMaintenanceLock maintenanceLock, IMaintenanceRunRepository runs, IEnumerable<IMaintenanceJob> jobs, TimeProvider time)
{
    private readonly Dictionary<MaintenanceKind, IMaintenanceJob> _jobs = jobs.ToDictionary(j => j.Kind);

    public bool IsSupported(MaintenanceKind kind) => _jobs.ContainsKey(kind);

    /// <summary>Takes the lock of the kind and starts its row; null if the kind is already running (here or in another process).</summary>
    public async Task<MaintenanceTicket?> TryBeginAsync(MaintenanceKind kind, CancellationToken ct)
    {
        if (!IsSupported(kind))
            throw new InvalidOperationException($"There is no job for {kind}.");
        var held = await maintenanceLock.TryAcquireAsync(kind, ct);
        if (held is null)
            return null;
        try
        {
            // Holding the lock nobody else runs this kind: a row still Running belongs to a process that died.
            await runs.FailInterruptedAsync(kind, time.GetUtcNow(), ct);
            var run = await runs.StartAsync(kind, time.GetUtcNow(), ct);
            return new MaintenanceTicket(kind, run.Id, held);
        }
        catch
        {
            await held.DisposeAsync();
            throw;
        }
    }

    /// <summary>Runs the job of the ticket, stores its result and releases the lock. Failures of the job are in the outcome; only cancellation is rethrown.</summary>
    public async Task<MaintenanceOutcome> ExecuteAsync(MaintenanceTicket ticket, CancellationToken ct)
    {
        try
        {
            MaintenanceStatus status;
            IReadOnlyDictionary<string, long> stats;
            string? errorCode;
            IReadOnlyList<Exception> errors = [];
            try
            {
                var result = await _jobs[ticket.Kind].RunAsync(ct);
                stats = result.Stats;
                errorCode = result.ErrorCode;
                errors = result.Errors ?? [];
                status = errorCode is null ? MaintenanceStatus.Succeeded : MaintenanceStatus.Failed;
            }
            catch (OperationCanceledException)
            {
                await runs.CompleteAsync(ticket.RunId, MaintenanceStatus.Failed, new Dictionary<string, long>(), "cancelled", time.GetUtcNow(), CancellationToken.None);
                throw;
            }
            catch (Exception e)
            {
                status = MaintenanceStatus.Failed;
                stats = new Dictionary<string, long>();
                errorCode = "unexpected_error";
                errors = [e];
            }

            await runs.CompleteAsync(ticket.RunId, status, stats, errorCode, time.GetUtcNow(), CancellationToken.None);
            var run = await runs.GetAsync(ticket.RunId, CancellationToken.None)
                      ?? new MaintenanceRun(ticket.RunId, ticket.Kind, time.GetUtcNow(), time.GetUtcNow(), status, stats, errorCode);
            return new MaintenanceOutcome(run, errors);
        }
        finally
        {
            await ticket.Lock.DisposeAsync();
        }
    }

    /// <summary>What the periodic services call: begin and execute; null if the kind was already running.</summary>
    public async Task<MaintenanceOutcome?> RunScheduledAsync(MaintenanceKind kind, CancellationToken ct)
    {
        var ticket = await TryBeginAsync(kind, ct);
        return ticket is null ? null : await ExecuteAsync(ticket, ct);
    }
}
